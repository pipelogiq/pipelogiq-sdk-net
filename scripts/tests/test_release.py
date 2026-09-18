import importlib.util
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET
import zipfile


ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("release", ROOT / "scripts/check-release.py")
release = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release)


class ReleaseGuardTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.directory = Path(self.temporary.name)
        self.version = release.check_source(ROOT)

    def source_fixture(self):
        source = self.directory / "source"
        paths = ["global.json", "Directory.Build.props", "CHANGELOG.md",
                 f"docs/releases/RELEASE_NOTES_v{self.version}.md"]
        paths.extend(str(path.relative_to(ROOT)) for path in (ROOT / "src").glob("*/*.csproj"))
        for path in paths:
            target = source / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes((ROOT / path).read_bytes())
        return source

    def test_sdk_must_remain_stable_net8(self):
        source = self.source_fixture()
        for sdk in ({"version": "10.0.100", "allowPrerelease": False},
                    {"version": "8.0.100-preview.1", "allowPrerelease": False},
                    {"version": "8.0.100", "allowPrerelease": True}):
            with self.subTest(sdk=sdk):
                (source / "global.json").write_text(json.dumps({"sdk": sdk}))
                with self.assertRaisesRegex(ValueError, "stable .NET 8"):
                    release.check_source(source)

    def test_package_cannot_silently_change_target_framework(self):
        source = self.source_fixture()
        project = next((source / "src").glob("*/*.csproj"))
        project.write_text(project.read_text().replace("<TargetFramework>net8.0</TargetFramework>",
                                                       "<TargetFramework>net9.0</TargetFramework>"))
        with self.assertRaisesRegex(ValueError, "must target net8.0"):
            release.check_source(source)

    def packages(self, modified=None):
        for name in release.PACKAGE_IDS:
            for ext in ("nupkg", "snupkg"):
                package = ET.Element("package")
                metadata = ET.SubElement(package, "metadata")
                for key, value in {
                    "id": name, "version": self.version, "readme": "README.md",
                    "releaseNotes": f"https://github.com/pipelogiq/pipelogiq-sdk-net/blob/v{self.version}/docs/releases/RELEASE_NOTES_v{self.version}.md",
                }.items():
                    ET.SubElement(metadata, key).text = value
                dependencies = ET.SubElement(metadata, "dependencies")
                ET.SubElement(dependencies, "dependency", id="PipelogiqSDK.Core", version=self.version)
                if modified:
                    modified(metadata)
                with zipfile.ZipFile(self.directory / f"{name}.{self.version}.{ext}", "w") as archive:
                    archive.writestr(f"{name}.nuspec", ET.tostring(package))
                    archive.writestr("README.md", "SDK installation")

    def test_valid_artifact_set(self):
        self.packages()
        release.check_packages(self.directory, self.version)

    def test_tag_must_match_source_version(self):
        with self.assertRaisesRegex(ValueError, "Release tag"):
            release.check_source(ROOT, "v99.0.0")
        self.assertEqual(release.check_source(ROOT, f"v{self.version}"), self.version)

    def test_renamed_prerelease_package_is_rejected(self):
        self.packages(lambda metadata: setattr(metadata.find("version"), "text", self.version + "-preview.1"))
        with self.assertRaisesRegex(ValueError, "nuspec version"):
            release.check_packages(self.directory, self.version)

    def test_wrong_internal_dependency_is_rejected(self):
        self.packages(lambda metadata: metadata.find("dependencies/dependency").set("version", "0.4.0"))
        with self.assertRaisesRegex(ValueError, "SDK dependency"):
            release.check_packages(self.directory, self.version)

    def test_missing_symbol_package_is_rejected(self):
        self.packages()
        next(self.directory.glob("*.snupkg")).unlink()
        with self.assertRaisesRegex(ValueError, "Incorrect package set"):
            release.check_packages(self.directory, self.version)

    def test_stale_package_is_rejected(self):
        self.packages()
        (self.directory / "PipelogiqSDK.0.4.0.nupkg").touch()
        with self.assertRaisesRegex(ValueError, "unexpected"):
            release.check_packages(self.directory, self.version)

    def test_old_release_notes_are_rejected(self):
        self.packages(lambda metadata: setattr(metadata.find("releaseNotes"), "text", "old-release"))
        with self.assertRaisesRegex(ValueError, "release notes"):
            release.check_packages(self.directory, self.version)

    def test_pack_script_refuses_existing_packages_before_dotnet(self):
        (self.directory / "stale.nupkg").touch()
        marker = self.directory / "invoked"
        fake_dotnet = self.directory / "dotnet"
        fake_dotnet.write_text(f"#!/bin/sh\ntouch '{marker}'\nexit 99\n")
        fake_dotnet.chmod(0o755)
        env = dict(os.environ, PUSH_PACKAGES="false", OUTPUT_DIR=str(self.directory), DOTNET=str(fake_dotnet))
        result = subprocess.run(["bash", str(ROOT / "scripts/publish-nuget.sh")], env=env, text=True, capture_output=True)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("already contains packages", result.stderr)
        self.assertFalse(marker.exists())


if __name__ == "__main__":
    unittest.main()
