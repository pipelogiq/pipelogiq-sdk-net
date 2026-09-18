"""Require all three suites and verify that an integration run did not silently skip."""
import argparse
from pathlib import Path
import xml.etree.ElementTree as ET

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("directory", type=Path)
parser.add_argument("--allow-skipped", action="append", default=[])
args = parser.parse_args()
expected = {"Pipelogiq.Sdk.Tests", "Pipelogiq.Sdk.Runtime.Tests", "Pipelogiq.Sdk.Integration.Tests"}
observed = set()
total = 0
ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
for file in args.directory.rglob("*.trx"):
    root = ET.parse(file).getroot()
    suites = {Path(item.attrib["codeBase"]).stem for item in root.findall(".//t:TestMethod", ns)}
    if len(suites) != 1:
        raise SystemExit(f"Unexpected test assembly metadata in {file}: {suites}")
    suite = suites.pop()
    if suite in observed:
        raise SystemExit(f"Duplicate results for {suite}")
    observed.add(suite)
    counters = root.find(".//t:Counters", ns)
    if counters is None or int(counters.get("total", "0")) == 0:
        raise SystemExit(f"Missing test counters in {file}")
    count, passed = (int(counters.get(key, "0")) for key in ("total", "passed"))
    outcomes = [item.get("outcome") for item in root.findall(".//t:UnitTestResult", ns)]
    # VSTest/xUnit can leave Counters.notExecuted at zero for explicitly skipped tests.
    # Count the recorded outcomes, and still reject missing results or any failed outcome.
    skipped = outcomes.count("NotExecuted")
    if (len(outcomes) != count or outcomes.count("Passed") != passed
            or passed + skipped != count or (skipped and suite not in args.allow_skipped)):
        raise SystemExit(f"Incomplete/failed suite {suite}: {counters.attrib}")
    total += passed
if observed != expected:
    raise SystemExit(f"Expected {expected}, observed {observed}")
print(f"Verified all three suites: {total} passed; skipped allowed only in {args.allow_skipped}")
