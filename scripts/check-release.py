#!/usr/bin/env python3
"""Validate the release source and packed artifacts before any NuGet push."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET
import zipfile


PACKAGE_IDS = (
    "PipelogiqSDK.Core", "PipelogiqSDK", "PipelogiqSDK.Http",
    "PipelogiqSDK.Agent", "PipelogiqSDK.Redis", "PipelogiqSDK.Postgres",
    "PipelogiqSDK.Testing",
)


def check_source(root: Path, tag: str | None = None) -> str:
    sdk = json.loads((root / "global.json").read_text()).get("sdk", {})
    if not re.fullmatch(r"8\.0\.\d+", str(sdk.get("version", ""))) or sdk.get("allowPrerelease") is not False:
        raise ValueError("global.json must select the stable .NET 8 SDK")
    props = ET.parse(root / "Directory.Build.props").getroot()
    versions = props.findall("PropertyGroup/VersionPrefix")
    version = versions[0].text if len(versions) == 1 else ""
    if not version or not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise ValueError("Directory.Build.props must define one stable VersionPrefix (X.Y.Z)")
    if any(item.text for item in props.findall("PropertyGroup/VersionSuffix")):
        raise ValueError("Stable release must not define VersionSuffix")
    if tag is not None and tag != f"v{version}":
        raise ValueError(f"Release tag {tag!r} does not match v{version}")
    notes = root / f"docs/releases/RELEASE_NOTES_v{version}.md"
    if not notes.is_file() or not notes.read_text().startswith(f"# Pipelogiq .NET SDK {version}\n"):
        raise ValueError(f"Missing or mismatched release notes: {notes}")
    if not re.search(rf"^## \[{re.escape(version)}\] - \d{{4}}-\d{{2}}-\d{{2}}$", (root / "CHANGELOG.md").read_text(), re.M):
        raise ValueError(f"Missing dated CHANGELOG entry for {version}")
    package_ids = []
    for project in (root / "src").glob("*/*.csproj"):
        xml = ET.parse(project).getroot()
        if xml.findtext("PropertyGroup/TargetFramework") != "net8.0":
            raise ValueError(f"{project} must target net8.0")
        package_ids.extend(item.text for item in xml.findall("PropertyGroup/PackageId"))
        for key in ("Version", "VersionPrefix", "VersionSuffix", "PackageVersion"):
            if xml.findall(f"PropertyGroup/{key}"):
                raise ValueError(f"{project} overrides shared {key}")
    if sorted(package_ids) != sorted(PACKAGE_IDS):
        raise ValueError(f"Incorrect source package set: {package_ids}")
    return version


def check_packages(directory: Path, version: str) -> None:
    expected = {f"{name}.{version}.{ext}" for name in PACKAGE_IDS for ext in ("nupkg", "snupkg")}
    actual = {p.name for p in directory.iterdir() if p.suffix in (".nupkg", ".snupkg")}
    if actual != expected:
        raise ValueError(f"Incorrect package set; missing={sorted(expected - actual)}, unexpected={sorted(actual - expected)}")
    notes_url = f"https://github.com/pipelogiq/pipelogiq-sdk-net/blob/v{version}/docs/releases/RELEASE_NOTES_v{version}.md"
    for filename in sorted(actual):
        package = directory / filename
        with zipfile.ZipFile(package) as archive:
            specs = [name for name in archive.namelist() if name.endswith(".nuspec")]
            if len(specs) != 1:
                raise ValueError(f"Expected one nuspec in {filename}")
            metadata = ET.fromstring(archive.read(specs[0])).find("{*}metadata")
            if metadata is None:
                raise ValueError(f"Missing metadata in {filename}")
            package_id = metadata.findtext("{*}id")
            if package_id not in PACKAGE_IDS or filename != f"{package_id}.{version}.{package.suffix[1:]}":
                raise ValueError(f"Package ID does not match filename: {filename}")
            if metadata.findtext("{*}version") != version:
                raise ValueError(f"Incorrect nuspec version in {filename}")
            if metadata.findtext("{*}releaseNotes") != notes_url:
                raise ValueError(f"Incorrect release notes link in {filename}")
            if package.suffix == ".nupkg" and (metadata.findtext("{*}readme") != "README.md" or "README.md" not in archive.namelist()):
                raise ValueError(f"Missing packaged README in {filename}")
            for dependency in metadata.findall(".//{*}dependency"):
                if dependency.get("id", "").startswith("PipelogiqSDK"):
                    if dependency.get("id") not in PACKAGE_IDS or dependency.get("version") not in (version, f"[{version}]"):
                        raise ValueError(f"Incorrect SDK dependency in {filename}: {dependency.attrib}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument("--packages", type=Path)
    parser.add_argument("--tag", default=os.environ.get("GITHUB_REF_NAME") if os.environ.get("GITHUB_REF_TYPE") == "tag" else None)
    parser.add_argument("--print-version", action="store_true")
    args = parser.parse_args()
    try:
        version = check_source(args.root, args.tag)
        if args.packages is not None:
            check_packages(args.packages, version)
    except (ValueError, OSError, ET.ParseError, zipfile.BadZipFile) as error:
        print(f"Release validation failed: {error}", file=sys.stderr)
        return 1
    print(version if args.print_version else f"Verified release {version}" + (" and all seven NuGet/symbol packages" if args.packages else ""))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
