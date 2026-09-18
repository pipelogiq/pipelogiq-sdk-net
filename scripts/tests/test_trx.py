"""Exercise the CI result gate with the TRX skip format produced by VSTest/xUnit."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[2]
SUITES = ("Pipelogiq.Sdk.Tests", "Pipelogiq.Sdk.Runtime.Tests", "Pipelogiq.Sdk.Integration.Tests")
NS = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"


class TrxGateTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.directory = Path(temporary.name)
        for suite in SUITES:
            self.write_suite(suite, ["Passed"])

    def write_suite(self, suite, outcomes, *, total=None, passed=None, summary_skipped=0):
        root = ET.Element("TestRun", xmlns=NS)
        definitions = ET.SubElement(root, "TestDefinitions")
        test = ET.SubElement(definitions, "UnitTest")
        ET.SubElement(test, "TestMethod", codeBase=f"/tests/{suite}.dll")
        results = ET.SubElement(root, "Results")
        for outcome in outcomes:
            ET.SubElement(results, "UnitTestResult", outcome=outcome)
        summary = ET.SubElement(root, "ResultSummary")
        ET.SubElement(summary, "Counters", total=str(len(outcomes) if total is None else total),
                      passed=str(outcomes.count("Passed") if passed is None else passed),
                      notExecuted=str(summary_skipped))
        ET.ElementTree(root).write(self.directory / f"{suite}.trx")

    def check(self, allow_server_skips=False):
        command = [sys.executable, str(ROOT / "scripts/check-trx.py"), str(self.directory)]
        if allow_server_skips:
            command += ["--allow-skipped", SUITES[2]]
        return subprocess.run(command, text=True, capture_output=True)

    def test_all_three_passing_suites_are_accepted(self):
        result = self.check()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("3 passed", result.stdout)

    def test_explicit_allowed_skips_work_with_zero_or_correct_summary_counter(self):
        for summary_skipped in (0, 2):
            with self.subTest(summary_skipped=summary_skipped):
                self.write_suite(SUITES[2], ["NotExecuted", "NotExecuted"], summary_skipped=summary_skipped)
                result = self.check(allow_server_skips=True)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertIn("2 passed", result.stdout)

    def test_unallowed_server_skips_still_fail(self):
        self.write_suite(SUITES[2], ["NotExecuted"])
        self.assertNotEqual(self.check().returncode, 0)

    def test_server_allowance_never_permits_unit_or_transport_skips(self):
        for suite in SUITES[:2]:
            with self.subTest(suite=suite):
                self.write_suite(suite, ["Passed", "NotExecuted"])
                self.assertNotEqual(self.check(allow_server_skips=True).returncode, 0)
                self.write_suite(suite, ["Passed"])

    def test_allow_skipped_does_not_hide_failures_or_unknown_outcomes(self):
        for outcome in ("Failed", "Timeout", "Aborted", "Inconclusive", "unexpected"):
            with self.subTest(outcome=outcome):
                self.write_suite(SUITES[2], [outcome])
                self.assertNotEqual(self.check(allow_server_skips=True).returncode, 0)

    def test_missing_individual_results_are_not_treated_as_skips(self):
        self.write_suite(SUITES[2], ["Passed"], total=2, summary_skipped=1)
        self.assertNotEqual(self.check(allow_server_skips=True).returncode, 0)

    def test_passed_summary_must_match_individual_results(self):
        self.write_suite(SUITES[2], ["Passed", "NotExecuted"], passed=2)
        self.assertNotEqual(self.check(allow_server_skips=True).returncode, 0)

    def test_missing_or_duplicate_suite_reports_are_rejected(self):
        path = self.directory / f"{SUITES[2]}.trx"
        data = path.read_bytes()
        path.unlink()
        self.assertNotEqual(self.check().returncode, 0)
        path.write_bytes(data)
        (self.directory / "duplicate.trx").write_bytes(data)
        self.assertNotEqual(self.check().returncode, 0)


if __name__ == "__main__":
    unittest.main()
