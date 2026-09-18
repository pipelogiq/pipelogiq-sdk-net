#!/usr/bin/env python3
"""Validate a tagged release, preserve package provenance, and publish verified bytes."""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import urllib.error
import urllib.request
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location("release_checks", ROOT / "scripts/check-release.py")
CHECKS = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(CHECKS)
NEW_PACKAGE_IDS = frozenset(name for name in CHECKS.PACKAGE_IDS if name != "PipelogiqSDK")
FEED = "https://api.nuget.org/v3-flatcontainer"
MANIFEST = "release-manifest.json"
REPOSITORY = "pipelogiq/pipelogiq-sdk-net"
ENVIRONMENT = "nuget"


def check_environment() -> None:
    if os.environ.get("GITHUB_REPOSITORY") != REPOSITORY:
        raise ValueError("NuGet publication requires the canonical SDK repository")
    if os.environ.get("GITHUB_EVENT_NAME") != "workflow_dispatch" or os.environ.get("GITHUB_REF") != "refs/heads/main":
        raise ValueError("NuGet publication requires a manual workflow from main")
    token = os.environ.get("GITHUB_TOKEN")
    if not token:
        raise ValueError("GITHUB_TOKEN is required to verify the protected nuget environment")
    request = urllib.request.Request(
        f"https://api.github.com/repos/{REPOSITORY}/environments/{ENVIRONMENT}",
        headers={"Accept": "application/vnd.github+json", "Authorization": "Bearer " + token,
                 "X-GitHub-Api-Version": "2026-03-10"},
    )
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            data = response.read(1024 * 1024 + 1)
            if len(data) > 1024 * 1024:
                raise ValueError("Environment response exceeds verification limit")
            environment = json.loads(data)
    except (OSError, ValueError):
        # Never include request headers, tokens or remote response contents.
        raise ValueError("Cannot verify the protected nuget environment; publication is blocked") from None
    rules = environment.get("protection_rules") if isinstance(environment, dict) else None
    if isinstance(rules, list):
        for rule in rules:
            if not isinstance(rule, dict) or rule.get("type") != "required_reviewers" or rule.get("prevent_self_review") is not True:
                continue
            reviewers = rule.get("reviewers")
            if isinstance(reviewers, list) and any(
                isinstance(reviewer, dict) and reviewer.get("type") in ("User", "Team")
                and isinstance(reviewer.get("reviewer"), dict)
                and type(reviewer["reviewer"].get("id")) is int and reviewer["reviewer"]["id"] > 0
                for reviewer in reviewers
            ):
                return
    raise ValueError("The nuget environment must require reviewers and prevent self-review before publication")


def git(root: Path, *args: str) -> str:
    result = subprocess.run(["git", "-C", str(root), *args], text=True, capture_output=True)
    if result.returncode:
        raise ValueError("Git release check failed: " + " ".join(args))
    return result.stdout.strip()


def check_git(root: Path, tag: str) -> tuple[str, str]:
    version = CHECKS.check_source(root, tag)
    if git(root, "status", "--porcelain", "--untracked-files=all"):
        raise ValueError("Release requires a clean checkout")
    commit = git(root, "rev-parse", "HEAD")
    if git(root, "rev-parse", "--verify", f"refs/tags/{tag}^{{commit}}") != commit:
        raise ValueError("Release tag does not identify the checked-out commit")
    git(root, "merge-base", "--is-ancestor", commit, "refs/remotes/origin/main")
    return version, commit


def package_hashes(directory: Path) -> dict[str, str]:
    return {p.name: hashlib.sha256(p.read_bytes()).hexdigest()
            for p in sorted(directory.iterdir()) if p.suffix in (".nupkg", ".snupkg")}


def prepare(root: Path, directory: Path, tag: str) -> dict:
    version, commit = check_git(root, tag)
    CHECKS.check_packages(directory, version)
    manifest = {"schema": 1, "version": version, "tag": tag, "commit": commit,
                "sha256": package_hashes(directory)}
    (directory / MANIFEST).write_text(json.dumps(manifest, indent=2) + "\n")
    return manifest


def verify(root: Path, directory: Path, tag: str) -> dict:
    version, commit = check_git(root, tag)
    CHECKS.check_packages(directory, version)
    manifest = json.loads((directory / MANIFEST).read_text())
    expected = {"schema": 1, "version": version, "tag": tag, "commit": commit,
                "sha256": package_hashes(directory)}
    if manifest != expected:
        raise ValueError("Release artifact manifest does not match the tag, commit or package bytes")
    return manifest


def read_feed(url: str, allow_missing: bool = False) -> bytes | None:
    try:
        with urllib.request.urlopen(url, timeout=30) as response:
            data = response.read(50 * 1024 * 1024 + 1)
            if len(data) > 50 * 1024 * 1024:
                raise ValueError("NuGet response exceeds the release verification limit")
            return data
    except urllib.error.HTTPError as error:
        if allow_missing and error.code == 404:
            return None
        raise ValueError(f"NuGet metadata request failed (HTTP {error.code})") from None
    except urllib.error.URLError:
        raise ValueError("NuGet metadata request failed; publication is blocked") from None


def archive_contents(data: bytes) -> dict[str, str]:
    # Repository signing adds this entry after upload; package payloads must match.
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        names = [x.filename for x in archive.infolist() if not x.is_dir() and x.filename != ".signature.p7s"]
        if len(names) != len(set(names)):
            raise ValueError("Package archive contains duplicate paths")
        return {name: hashlib.sha256(archive.read(name)).hexdigest() for name in names}


def check_registry(directory: Path, version: str, allow_new: bool) -> set[str]:
    existing_versions = set()
    for name in CHECKS.PACKAGE_IDS:
        base = f"{FEED}/{name.lower()}"
        data = read_feed(f"{base}/index.json", allow_missing=True)
        if data is None:
            if not allow_new or name not in NEW_PACKAGE_IDS:
                raise ValueError(f"Package ID {name} does not exist; only the six documented new SDK IDs may be bootstrapped explicitly")
            continue
        index = json.loads(data)
        versions = index.get("versions") if isinstance(index, dict) else None
        if not isinstance(versions, list) or not all(isinstance(item, str) for item in versions):
            raise ValueError(f"Invalid NuGet version index for {name}")
        if version not in versions:
            continue
        published = read_feed(f"{base}/{version}/{name.lower()}.{version}.nupkg")
        local = (directory / f"{name}.{version}.nupkg").read_bytes()
        if archive_contents(published) != archive_contents(local):
            raise ValueError(f"NuGet already has different package contents for {name} {version}; published versions are immutable")
        existing_versions.add(name)
    return existing_versions


def push(directory: Path, version: str, existing_versions: set[str]) -> None:
    key = os.environ.get("NUGET_API_KEY")
    if not key:
        raise ValueError("NUGET_API_KEY must come from the preceding NuGet OIDC login")
    dotnet = os.environ.get("DOTNET", "dotnet")
    for extension in ("nupkg", "snupkg"):
        for name in CHECKS.PACKAGE_IDS:
            if extension == "nupkg" and name in existing_versions:
                print(f"Existing {name} {version} package contents verified; skipping duplicate upload")
                continue
            path = directory / f"{name}.{version}.{extension}"
            command = [dotnet, "nuget", "push", str(path), "--api-key", key,
                       "--source", "https://api.nuget.org/v3/index.json"]
            command += ["--no-symbols"] if extension == "nupkg" else ["--skip-duplicate"]
            result = subprocess.run(command, check=False)
            if result.returncode:
                # Never include the command: it contains the short-lived credential.
                raise ValueError(f"NuGet push failed for {path.name} (exit {result.returncode})")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("command", choices=("preflight", "environment", "prepare", "verify", "registry", "publish"))
    parser.add_argument("--root", type=Path, default=ROOT)
    parser.add_argument("--tag", required=True)
    parser.add_argument("--packages", type=Path)
    parser.add_argument("--github-output", type=Path)
    parser.add_argument("--allow-new-package-ids", action="store_true")
    args = parser.parse_args()
    try:
        if args.command in ("environment", "publish"):
            check_environment()
        if args.command in ("preflight", "environment"):
            version, commit = check_git(args.root, args.tag)
            if os.environ.get("GITHUB_EVENT_NAME") == "workflow_dispatch" and os.environ.get("GITHUB_REF") != "refs/heads/main":
                raise ValueError("Manual releases must run the workflow from main")
            if args.github_output:
                with args.github_output.open("a") as output:
                    output.write(f"version={version}\ncommit={commit}\ntag={args.tag}\n")
        else:
            if args.packages is None:
                raise ValueError("--packages is required")
            manifest = (prepare if args.command == "prepare" else verify)(args.root, args.packages, args.tag)
            if args.command in ("registry", "publish"):
                existing = check_registry(args.packages, manifest["version"], args.allow_new_package_ids)
                if args.command == "publish":
                    push(args.packages, manifest["version"], existing)
        print(f"Release {args.command} passed for {args.tag}")
        return 0
    except (ValueError, OSError, ET.ParseError, zipfile.BadZipFile, json.JSONDecodeError) as error:
        print(f"Release blocked: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
