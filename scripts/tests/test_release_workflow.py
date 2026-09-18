import importlib.util
from contextlib import redirect_stderr
import io
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("workflow", ROOT / "scripts/release-workflow.py")
workflow = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(workflow)


class EnvironmentProtectionTests(unittest.TestCase):
    def setUp(self):
        self.environment = {
            "GITHUB_REPOSITORY": workflow.REPOSITORY,
            "GITHUB_EVENT_NAME": "workflow_dispatch",
            "GITHUB_REF": "refs/heads/main",
            "GITHUB_TOKEN": "fixture",
        }

    @staticmethod
    def rule(kind="User"):
        return {"type": "required_reviewers", "prevent_self_review": True,
                "reviewers": [{"type": kind, "reviewer": {"id": 123}}]}

    def test_real_user_or_team_reviewers_with_self_review_protection_are_accepted(self):
        for kind in ("User", "Team"):
            with self.subTest(kind=kind), patch.dict(os.environ, self.environment, clear=True), \
                    patch.object(workflow.urllib.request, "urlopen", return_value=io.BytesIO(json.dumps({"protection_rules": [self.rule(kind)]}).encode())) as get:
                workflow.check_environment()
                request = get.call_args.args[0]
                self.assertEqual(request.full_url, "https://api.github.com/repos/pipelogiq/pipelogiq-sdk-net/environments/nuget")
                self.assertEqual(get.call_args.kwargs["timeout"], 30)

    def test_missing_malformed_or_unprotected_review_rules_are_rejected(self):
        invalid = [
            {}, [], {"protection_rules": None}, {"protection_rules": "invalid"},
            {"protection_rules": []}, {"protection_rules": [None]},
            {"protection_rules": [{**self.rule(), "prevent_self_review": False}]},
            {"protection_rules": [{**self.rule(), "prevent_self_review": "true"}]},
            {"protection_rules": [{**self.rule(), "reviewers": []}]},
            {"protection_rules": [{**self.rule(), "reviewers": [{}]}]},
            {"protection_rules": [{**self.rule(), "reviewers": [{"type": "User", "reviewer": {"id": 0}}]}]},
        ]
        for response in invalid:
            with self.subTest(response=response), patch.dict(os.environ, self.environment, clear=True), \
                    patch.object(workflow.urllib.request, "urlopen", return_value=io.BytesIO(json.dumps(response).encode())):
                with self.assertRaisesRegex(ValueError, "must require reviewers and prevent self-review"):
                    workflow.check_environment()

    def test_missing_or_inaccessible_environment_and_network_failure_fail_closed(self):
        for error in (workflow.urllib.error.HTTPError("https://api.github.com", 404, "missing", {}, None),
                      workflow.urllib.error.HTTPError("https://api.github.com", 403, "denied", {}, None),
                      workflow.urllib.error.URLError("network unavailable")):
            with self.subTest(error=type(error).__name__), patch.dict(os.environ, self.environment, clear=True), \
                    patch.object(workflow.urllib.request, "urlopen", side_effect=error):
                with self.assertRaisesRegex(ValueError, "Cannot verify.*publication is blocked"):
                    workflow.check_environment()

    def test_invalid_or_oversized_environment_response_fails_closed(self):
        for response in (b"not JSON", b"x" * (1024 * 1024 + 1)):
            with self.subTest(length=len(response)), patch.dict(os.environ, self.environment, clear=True), \
                    patch.object(workflow.urllib.request, "urlopen", return_value=io.BytesIO(response)):
                with self.assertRaisesRegex(ValueError, "Cannot verify.*publication is blocked"):
                    workflow.check_environment()

    def test_wrong_repository_non_manual_event_or_non_main_ref_cannot_publish(self):
        for override in ({"GITHUB_REPOSITORY": "someone/pipelogiq-sdk-net"},
                         {"GITHUB_EVENT_NAME": "push"},
                         {"GITHUB_REF": "refs/tags/v0.5.0"},
                         {"GITHUB_REF": "refs/heads/feature"}):
            with self.subTest(override=override), patch.dict(os.environ, {**self.environment, **override}, clear=True), \
                    patch.object(workflow.urllib.request, "urlopen") as get:
                with self.assertRaises(ValueError):
                    workflow.check_environment()
                get.assert_not_called()

    def test_missing_github_token_cannot_skip_environment_verification(self):
        with patch.dict(os.environ, {**self.environment, "GITHUB_TOKEN": ""}, clear=True), \
                patch.object(workflow.urllib.request, "urlopen") as get:
            with self.assertRaisesRegex(ValueError, "GITHUB_TOKEN is required"):
                workflow.check_environment()
            get.assert_not_called()

    def test_publish_command_cannot_bypass_environment_guard(self):
        with patch.object(workflow, "check_environment", side_effect=ValueError("environment rejected")) as check, \
                patch.object(workflow, "push") as push, \
                patch.object(workflow.sys, "argv", ["release-workflow.py", "publish", "--tag", "v0.5.0"]), \
                redirect_stderr(io.StringIO()):
            self.assertEqual(workflow.main(), 1)
            check.assert_called_once()
            push.assert_not_called()


class ReleaseWorkflowTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.directory = Path(temporary.name)
        self.version = workflow.CHECKS.check_source(ROOT)
        self.tag = f"v{self.version}"
        self.commit = "a" * 40
        for name in workflow.CHECKS.PACKAGE_IDS:
            for extension in ("nupkg", "snupkg"):
                package = ET.Element("package")
                metadata = ET.SubElement(package, "metadata")
                for key, value in {
                    "id": name, "version": self.version, "readme": "README.md",
                    "releaseNotes": f"https://github.com/pipelogiq/pipelogiq-sdk-net/blob/{self.tag}/docs/releases/RELEASE_NOTES_{self.tag}.md",
                }.items():
                    ET.SubElement(metadata, key).text = value
                with zipfile.ZipFile(self.directory / f"{name}.{self.version}.{extension}", "w") as archive:
                    archive.writestr(f"{name}.nuspec", ET.tostring(package))
                    archive.writestr("README.md", "Installation")
                    archive.writestr("lib/net8.0/example.dll", "verified-library")

    def fake_git(self, root, *args):
        if args[0] == "status":
            return ""
        if args[0] == "merge-base":
            return ""
        return self.commit

    def test_clean_main_ancestor_tag_is_accepted(self):
        with patch.object(workflow, "git", side_effect=self.fake_git):
            self.assertEqual(workflow.check_git(ROOT, self.tag), (self.version, self.commit))

    def test_dirty_source_is_rejected(self):
        with patch.object(workflow, "git", return_value=" M source.cs"):
            with self.assertRaisesRegex(ValueError, "clean checkout"):
                workflow.check_git(ROOT, self.tag)

    def test_wrong_tag_commit_is_rejected(self):
        with patch.object(workflow, "git", side_effect=["", self.commit, "b" * 40]):
            with self.assertRaisesRegex(ValueError, "checked-out commit"):
                workflow.check_git(ROOT, self.tag)

    def test_non_main_ancestor_is_rejected(self):
        with patch.object(workflow, "git", side_effect=["", self.commit, self.commit, ValueError("not an ancestor")]):
            with self.assertRaisesRegex(ValueError, "ancestor"):
                workflow.check_git(ROOT, self.tag)

    def test_manual_workflow_from_other_branch_is_rejected(self):
        errors = io.StringIO()
        with patch.object(workflow, "check_git", return_value=(self.version, self.commit)), \
                patch.dict(os.environ, {"GITHUB_EVENT_NAME": "workflow_dispatch", "GITHUB_REF": "refs/heads/feature"}), \
                patch.object(workflow.sys, "argv", ["release-workflow.py", "preflight", "--tag", self.tag]), \
                redirect_stderr(errors):
            self.assertEqual(workflow.main(), 1)
        self.assertIn("Manual releases must run the workflow from main", errors.getvalue())

    def test_manifest_checks_package_bytes_and_commit(self):
        with patch.object(workflow, "check_git", return_value=(self.version, self.commit)):
            workflow.prepare(ROOT, self.directory, self.tag)
            workflow.verify(ROOT, self.directory, self.tag)
            package = next(self.directory.glob("*.nupkg"))
            with zipfile.ZipFile(package, "a") as archive:
                archive.writestr("unexpected.txt", "changed after CI")
            with self.assertRaisesRegex(ValueError, "package bytes"):
                workflow.verify(ROOT, self.directory, self.tag)

    def test_manifest_from_another_commit_is_rejected(self):
        with patch.object(workflow, "check_git", return_value=(self.version, self.commit)):
            workflow.prepare(ROOT, self.directory, self.tag)
        with patch.object(workflow, "check_git", return_value=(self.version, "b" * 40)):
            with self.assertRaisesRegex(ValueError, "manifest"):
                workflow.verify(ROOT, self.directory, self.tag)

    def bootstrap_feed(self, url, allow_missing=False):
        return json.dumps({"versions": ["0.4.0"]}).encode() if "/pipelogiqsdk/" in url else None

    def test_first_six_ids_require_explicit_bootstrap(self):
        with patch.object(workflow, "read_feed", side_effect=self.bootstrap_feed):
            with self.assertRaisesRegex(ValueError, "bootstrapped explicitly"):
                workflow.check_registry(self.directory, self.version, False)
            self.assertEqual(workflow.check_registry(self.directory, self.version, True), set())

    def test_bootstrap_never_creates_the_original_package_id(self):
        with patch.object(workflow, "read_feed", return_value=None):
            with self.assertRaisesRegex(ValueError, "Package ID PipelogiqSDK does not exist"):
                workflow.check_registry(self.directory, self.version, True)

    def test_malformed_registry_metadata_blocks_publication(self):
        with patch.object(workflow, "read_feed", return_value=b"[]"):
            with self.assertRaisesRegex(ValueError, "Invalid NuGet version index"):
                workflow.check_registry(self.directory, self.version, True)

    def published_feed(self, url, allow_missing=False):
        if url.endswith("index.json"):
            return json.dumps({"versions": [self.version]}).encode()
        name = next(name for name in workflow.CHECKS.PACKAGE_IDS if f"/{name.lower()}/" in url)
        return (self.directory / f"{name}.{self.version}.nupkg").read_bytes()

    def test_existing_exact_package_is_recognized_for_safe_retry(self):
        with patch.object(workflow, "read_feed", side_effect=self.published_feed):
            self.assertEqual(workflow.check_registry(self.directory, self.version, False), set(workflow.CHECKS.PACKAGE_IDS))

    def test_existing_different_package_blocks_publication(self):
        def feed(url, allow_missing=False):
            data = self.published_feed(url, allow_missing)
            if url.endswith("index.json"):
                return data
            buffer = io.BytesIO(data)
            with zipfile.ZipFile(buffer, "a") as archive:
                archive.writestr("unexpected.txt", "different published payload")
            return buffer.getvalue()
        with patch.object(workflow, "read_feed", side_effect=feed):
            with self.assertRaisesRegex(ValueError, "different package contents"):
                workflow.check_registry(self.directory, self.version, False)

    def test_repository_signature_does_not_change_payload_comparison(self):
        local = next(self.directory.glob("*.nupkg")).read_bytes()
        buffer = io.BytesIO(local)
        with zipfile.ZipFile(buffer, "a") as archive:
            archive.writestr(".signature.p7s", "repository signature")
        self.assertEqual(workflow.archive_contents(local), workflow.archive_contents(buffer.getvalue()))

    def test_push_failure_does_not_put_credential_in_exception(self):
        with patch.dict(os.environ, {"NUGET_API_KEY": "short-lived-test-credential"}), patch.object(workflow.subprocess, "run") as run:
            run.return_value.returncode = 42
            with self.assertRaisesRegex(ValueError, "exit 42") as caught:
                workflow.push(self.directory, self.version, set())
            self.assertNotIn("short-lived-test-credential", str(caught.exception))


if __name__ == "__main__":
    unittest.main()
