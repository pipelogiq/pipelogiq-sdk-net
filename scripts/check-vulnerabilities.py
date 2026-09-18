"""Fail CI when NuGet reports vulnerable direct or transitive dependencies."""
import json
import sys

with open(sys.argv[1], encoding="utf-8") as stream:
    report = json.load(stream)
if (report.get("version") != 1 or not report.get("projects") or not report.get("sources")
        or "--vulnerable" not in report.get("parameters", "")
        or "--include-transitive" not in report.get("parameters", "")):
    sys.exit("Incomplete NuGet vulnerability report; cannot verify dependencies.")
# Frameworks are absent in valid zero-findings NuGet reports; their absence alone
# must not be treated as a failed audit.
found = []
for project in report.get("projects", []):
    for framework in project.get("frameworks", []):
        for kind in ("topLevelPackages", "transitivePackages"):
            for package in framework.get(kind, []):
                for vulnerability in package.get("vulnerabilities", []):
                    found.append((project["path"], package["id"], vulnerability))
for project, package, vulnerability in found:
    print(f"{project}: {package}: {vulnerability}")
for log in report.get("logs", []):
    print(log)
if any(log.get("level", "").lower() in ("error", "warning") for log in report.get("logs", [])):
    sys.exit(2)
print(f"NuGet vulnerabilities: {len(found)}")
sys.exit(1 if found else 0)
