# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
"""Tests of Tools/harness-round/round.py: python3 -m unittest discover -s Tools/harness-round/tests"""
import importlib.util
import json
import os
import subprocess
import sys
import tempfile
import unittest

sys.dont_write_bytecode = True
_spec = importlib.util.spec_from_file_location(
    "round", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "round.py"))
rnd = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(rnd)

NOISE = {"HOST-LOOP-SLOW"}


def report_md(*codes):
    lines = ["# A harness report", "", "## Findings (each kind once, most serious first)", ""]
    for i, code in enumerate(codes, 1):
        lines.append(f"{i}. **Bug** `{code}` ×1: {code} seen")
    if not codes:
        lines.append("None.")
    return "\n".join(lines + ["", "## Runs", "", "details"]) + "\n"


class Artifacts:
    """A run's downloaded artifacts and its needs, in a temporary folder."""

    def __init__(self, root):
        self.root = os.path.join(root, "artifacts")
        os.makedirs(self.root)
        self.needs = {}
        self.needs_path = os.path.join(root, "needs.json")

    def add(self, side, harness, codes, job=""):
        name = f"{side}-{harness}-scenarios-report" + (f"-{job}" if job else "")
        os.makedirs(os.path.join(self.root, name))
        with open(os.path.join(self.root, name, f"{harness}-scenarios-report.md"), "w", encoding="utf-8") as f:
            f.write(report_md(*codes))

    def result(self, job_id, result="success"):
        self.needs[job_id] = {"result": result, "outputs": {}}

    def write_needs(self):
        with open(self.needs_path, "w", encoding="utf-8") as f:
            json.dump(self.needs, f)
        return self.needs_path


class CompareTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.a = Artifacts(self.tmp.name)
        self.out = os.path.join(self.tmp.name, "out")

    def tearDown(self):
        self.tmp.cleanup()

    def both_sides(self, harness, fix, base, job=""):
        self.a.add("fix", harness, fix, job)
        self.a.add("base", harness, base, job)
        self.a.result(f"fix-{harness}")
        self.a.result(f"base-{harness}")

    def compare(self):
        return rnd.compare(self.a.root, self.a.write_needs(), self.out, NOISE)

    def test_new_gone_both_and_listed_noise(self):
        self.both_sides("field", ["A", "NEW", "HOST-LOOP-SLOW"], ["A", "OLD"])
        state, matrix = self.compare()
        self.assertTrue(state["complete"])
        (u,) = state["jobs"]
        self.assertEqual([c["code"] for c in u["candidates"]], ["NEW"])
        self.assertEqual(u["listed_noise"], ["HOST-LOOP-SLOW"])
        self.assertEqual(u["gone"], ["OLD"])
        self.assertEqual(u["both"], ["A"])
        self.assertEqual([e["side"] for e in matrix["field"]], ["fix-1", "fix-2", "base-1", "base-2"])
        self.assertEqual({e["only"] for e in matrix["field"]}, {""})  # one job: all of it

    def test_a_code_with_its_subject_is_noise_by_its_first_word(self):
        self.both_sides("field", ["HOST-LOOP-SLOW tick 3"], [])
        state, matrix = self.compare()
        self.assertEqual(state["jobs"][0]["listed_noise"], ["HOST-LOOP-SLOW tick 3"])
        self.assertEqual(matrix, {})

    def test_nothing_new_runs_nothing_again(self):
        self.both_sides("field", ["A"], ["A"])
        _, matrix = self.compare()
        self.assertEqual(matrix, {})

    def test_only_the_jobs_with_a_candidate_run_again(self):
        self.both_sides("job", ["X"], [], job="rig")
        self.both_sides("job", [], [], job="turn")
        _, matrix = self.compare()
        self.assertEqual({e["only"] for e in matrix["job"]}, {"rig"})

    def test_a_failed_side_is_incomplete_not_clean(self):
        self.both_sides("field", ["A"], ["A"])
        self.a.result("base-field", "failure")
        state, matrix = self.compare()
        self.assertFalse(state["complete"])
        self.assertIn("field: the base side did not finish (failure)", state["problems"])
        self.assertEqual(matrix, {})

    def test_a_missing_fix_report_is_incomplete(self):
        self.both_sides("job", [], [], job="rig")
        self.a.add("base", "job", [], job="turn")
        state, _ = self.compare()
        self.assertIn("job/turn: no report on the fix side", state["problems"])

    def test_a_harness_with_no_report_at_all_is_incomplete(self):
        self.a.result("fix-isobus")
        self.a.result("base-isobus")
        state, _ = self.compare()
        self.assertIn("isobus: no report on the fix side", state["problems"])

    def test_a_job_new_with_the_pr_has_no_base_reruns(self):
        self.both_sides("vehicle-tool", [], [], job="careful")
        self.a.add("fix", "vehicle-tool", ["NEWJOB"], job="sweep-new")
        state, matrix = self.compare()
        self.assertTrue(state["complete"])
        new = [u for u in state["jobs"] if u["job"] == "sweep-new"][0]
        self.assertTrue(new["new_job"])
        self.assertEqual([e["side"] for e in matrix["vehicle-tool"]], ["fix-1", "fix-2"])
        self.assertEqual(matrix["vehicle-tool"][0]["only"], "sweep-new")

    def test_an_unreadable_entry_stops_the_round(self):
        self.both_sides("field", [], [])
        path = os.path.join(self.a.root, "fix-field-scenarios-report", "field-scenarios-report.md")
        with open(path, "w", encoding="utf-8") as f:
            f.write("## Findings\n\n1. **Bug** no code here\n")
        state, _ = self.compare()
        self.assertFalse(state["complete"])
        self.assertTrue(any("cannot read" in p for p in state["problems"]))

    def test_other_artifacts_are_not_reports(self):
        self.both_sides("field", [], [])
        os.makedirs(os.path.join(self.a.root, "fix-field-scenarios-evidence"))
        os.makedirs(os.path.join(self.a.root, "fix-job-scenarios-combined"))
        state, _ = self.compare()
        self.assertEqual(len(state["jobs"]), 1)


class GitRepo:
    """A small repository: develop, a PR branch and the tooling files."""

    def __init__(self, root):
        self.dir = os.path.join(root, "repo")
        os.makedirs(self.dir)
        self.git("init", "-q", "-b", "develop")
        self.git("config", "user.email", "t@example.invalid")
        self.git("config", "user.name", "t")
        self.git("config", "commit.gpgsign", "false")

    def git(self, *args):
        return subprocess.run(["git", "-C", self.dir, *args], check=True, capture_output=True, text=True).stdout.strip()

    def write(self, path, text):
        full = os.path.join(self.dir, path)
        os.makedirs(os.path.dirname(full), exist_ok=True)
        with open(full, "w", encoding="utf-8") as f:
            f.write(text)
        self.git("add", path)

    def commit(self, msg):
        self.git("commit", "-q", "-m", msg)
        return self.git("rev-parse", "HEAD")


class ReportAndVerifyTests(unittest.TestCase):
    SIGNED = "2026-12-22T10:00:00Z"
    NOW = "2026-12-22T12:00:00Z"

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        r = self.r = GitRepo(self.tmp.name)
        r.write("Tools/harness-round/round.py", "tool v1\n")
        r.write(".github/workflows/field-scenarios.yml", "harness v1\n")
        r.write("Shared/app.cs", "app v1\n")
        self.base = r.commit("develop")
        r.git("checkout", "-q", "-b", "pr")
        r.write("Shared/feature.cs", "feature\n")
        self.head = r.commit("the PR")
        r.git("checkout", "-q", "develop")

    def tearDown(self):
        self.tmp.cleanup()

    def fix_tree(self, base=None, head=None):
        return self.r.git("merge-tree", "--write-tree", base or self.base, head or self.head).split("\n")[0]

    def round_report(self, verdict="clean", confirmed=(), base=None, head=None, tooling_rev=None):
        base, head = base or self.base, head or self.head
        tree = self.fix_tree(base, head)
        return {
            "schema": 1, "head": head, "base": base, "fix": "f" * 40, "fix_tree": tree,
            "repository": "someone/AgOpenWeb", "run": "https://example.invalid/run/1",
            "tooling": rnd.tooling(self.r.dir, tooling_rev or tree),
            "harnesses": [{"harness": "field", "job": "", "confirmed": list(confirmed), "noise": [],
                           "listed_noise": [], "gone": [], "both": []}],
            "problems": [], "verdict": verdict,
        }

    def package(self, report, head=None, extra=None):
        """The PR's last commit: the report of HEAD, as the round pushes it."""
        head = head or self.head
        self.r.git("checkout", "-q", "pr")
        self.r.write(f"HarnessReports/{head}/harness-report.json", json.dumps(report))
        self.r.write(f"HarnessReports/{head}/harness-report.sigstore.json", "{}")
        if extra:
            self.r.write(extra, "more\n")
        sha = self.r.commit("Harness round: clean")
        self.r.git("checkout", "-q", "develop")
        return sha

    def verify(self, pr_head, signed=SIGNED):
        return rnd.verify(self.r.dir, pr_head, "develop", signed, self.NOW)

    def test_a_clean_report_holds(self):
        reasons, notes = self.verify(self.package(self.round_report()))
        self.assertEqual(reasons, [])
        self.assertEqual(notes, [])

    def test_no_report(self):
        self.r.git("checkout", "-q", "pr")
        self.r.write("Shared/more.cs", "x\n")
        sha = self.r.commit("more")
        reasons, _ = self.verify(sha)
        self.assertEqual(reasons, ["no report: the last commit is not a report commit"])

    def test_a_merge_as_the_last_commit_is_no_report(self):
        self.r.write("Shared/app.cs", "app v2\n")
        self.r.commit("develop moves")
        self.r.git("checkout", "-q", "pr")
        self.r.git("merge", "-q", "--no-edit", "develop")
        sha = self.r.git("rev-parse", "HEAD")
        self.r.git("checkout", "-q", "develop")
        reasons, _ = self.verify(sha)
        self.assertEqual(reasons, ["no report: the last commit is a merge, not a report commit"])

    def test_a_report_commit_that_changes_more(self):
        reasons, _ = self.verify(self.package(self.round_report(), extra="Shared/sneaky.cs"))
        self.assertIn("changes more than the report", reasons[0])

    def test_a_report_for_another_commit(self):
        self.r.git("checkout", "-q", "pr")
        self.r.write("Shared/later.cs", "x\n")
        later = self.r.commit("after the round")
        self.r.git("checkout", "-q", "develop")
        # The round's report of the earlier head, committed on top of a later commit.
        report = self.round_report()
        self.r.git("checkout", "-q", "pr")
        self.r.write(f"HarnessReports/{self.head}/harness-report.json", json.dumps(report))
        self.r.write(f"HarnessReports/{self.head}/harness-report.sigstore.json", "{}")
        sha = self.r.commit("stale report")
        self.r.git("checkout", "-q", "develop")
        reasons, _ = self.verify(sha)
        self.assertIn("names another commit", reasons[0])

    def test_an_edited_report_does_not_test_this_merge(self):
        report = self.round_report()
        report["fix_tree"] = "0" * 40
        reasons, _ = self.verify(self.package(report))
        self.assertTrue(any("did not test this merge" in x for x in reasons), reasons)

    def test_a_base_that_is_not_develop(self):
        self.r.git("checkout", "-q", "-b", "elsewhere", self.base)
        self.r.write("Shared/other.cs", "x\n")
        other = self.r.commit("not develop")
        self.r.git("checkout", "-q", "develop")
        reasons, _ = self.verify(self.package(self.round_report(base=other)))
        self.assertIn("the round's base is not a commit of develop", reasons)

    def test_a_round_older_than_two_days(self):
        reasons, _ = self.verify(self.package(self.round_report()), signed="2026-12-19T11:00:00Z")
        self.assertTrue(any(x.startswith("round older than 2 days") for x in reasons), reasons)

    def test_a_signature_that_does_not_hold(self):
        reasons, _ = self.verify(self.package(self.round_report()), signed="-")
        self.assertEqual(len(reasons), 1)
        self.assertTrue(reasons[0].startswith("signature does not hold"), reasons)

    def test_no_report_is_named_before_the_signature(self):
        self.r.git("checkout", "-q", "pr")
        self.r.write("Shared/more.cs", "x\n")
        sha = self.r.commit("more")
        reasons, _ = self.verify(sha, signed="-")
        self.assertEqual(reasons, ["no report: the last commit is not a report commit"])

    def test_develop_moved_on_but_not_its_tooling(self):
        sha = self.package(self.round_report())
        self.r.write("Shared/app.cs", "app v2\n")
        self.r.commit("develop moves")
        reasons, _ = self.verify(sha)
        self.assertEqual(reasons, [])

    def test_tooling_changed_on_develop_since_the_round(self):
        sha = self.package(self.round_report())
        self.r.write("Tools/harness-round/round.py", "tool v2\n")
        self.r.commit("tooling moves")
        reasons, _ = self.verify(sha)
        self.assertEqual(reasons, ["tooling changed on develop since your round: run it again (Tools/harness-round/round.py)"])

    def test_tooling_changed_in_this_pr(self):
        self.r.git("checkout", "-q", "pr")
        self.r.write(".github/workflows/field-scenarios.yml", "harness, judged softer\n")
        head = self.r.commit("soften the judge")
        self.r.git("checkout", "-q", "develop")
        reasons, _ = self.verify(self.package(self.round_report(head=head), head=head))
        self.assertEqual(reasons, ["tooling changed in this PR: maintainer review (.github/workflows/field-scenarios.yml)"])

    def test_a_report_that_lies_about_its_tooling(self):
        report = self.round_report()
        report["tooling"]["Tools/harness-round/round.py"] = "0" * 40
        reasons, _ = self.verify(self.package(report))
        self.assertIn("the report's tooling is not the tooling of the code it tested", reasons)

    def test_confirmed_findings_fail(self):
        found = {"code": "SECTION-LATE", "severity": "Bug", "text": "t", "fix": [1, 1, 1], "base": [0, 0, 0], "evidence": "e"}
        reasons, _ = self.verify(self.package(self.round_report(verdict="findings", confirmed=[found])))
        self.assertEqual(reasons, ["1 new finding: SECTION-LATE"])

    def test_an_incomplete_round_fails(self):
        reasons, _ = self.verify(self.package(self.round_report(verdict="incomplete")))
        self.assertEqual(reasons, ["the round is incomplete, not clean"])

    def test_a_report_that_does_not_read(self):
        report = self.round_report()
        del report["fix_tree"]
        reasons, _ = self.verify(self.package(report))
        self.assertTrue(reasons[0].startswith("the report does not read"), reasons)

    def test_scenario_changes_are_noted_not_failed(self):
        self.r.git("checkout", "-q", "pr")
        self.r.write("Tests/AgOpenWeb.FieldScenarios.Tests/NewScenario.cs", "x\n")
        head = self.r.commit("a new scenario")
        self.r.git("checkout", "-q", "develop")
        reasons, notes = self.verify(self.package(self.round_report(head=head), head=head))
        self.assertEqual(reasons, [])
        self.assertIn("Tests/AgOpenWeb.FieldScenarios.Tests/NewScenario.cs", notes[0])

    def test_report_confirms_only_fix_two_of_two_and_base_none(self):
        a = Artifacts(self.tmp.name)
        for side in ("fix", "base"):
            a.result(f"{side}-field")
        a.result("confirm-field")
        a.add("fix", "field", ["REAL", "FLAKY", "BASEALSO"])
        a.add("base", "field", [])
        a.add("fix-1", "field", ["REAL", "FLAKY", "BASEALSO"])
        a.add("fix-2", "field", ["REAL", "BASEALSO"])
        a.add("base-1", "field", [])
        a.add("base-2", "field", ["BASEALSO"])
        out = os.path.join(self.tmp.name, "out")
        rnd.compare(a.root, a.write_needs(), out, NOISE)
        meta = os.path.join(self.tmp.name, "meta.json")
        with open(meta, "w") as f:
            json.dump({"head": self.head, "base": self.base, "fix": "f" * 40, "fix_tree": self.fix_tree(),
                       "repository": "someone/AgOpenWeb", "run": "r"}, f)
        report_path = os.path.join(self.tmp.name, "harness-report.json")
        r = rnd.report(a.root, a.needs_path, os.path.join(out, "candidates.json"), meta, self.r.dir, report_path)
        (e,) = r["harnesses"]
        self.assertEqual([c["code"] for c in e["confirmed"]], ["REAL"])
        self.assertEqual(e["confirmed"][0]["fix"], [1, 1, 1])
        self.assertEqual({n["code"]: (n["fix"], n["base"]) for n in e["noise"]},
                         {"FLAKY": ([1, 1, 0], [0, 0, 0]), "BASEALSO": ([1, 1, 1], [0, 0, 1])})
        self.assertEqual(r["verdict"], "findings")
        self.assertIn("Tools/harness-round/round.py", r["tooling"])
        self.assertTrue(os.path.exists(os.path.join(self.tmp.name, "harness-report.md")))

    def test_report_with_a_missing_rerun_is_incomplete(self):
        a = Artifacts(self.tmp.name)
        for side in ("fix", "base"):
            a.result(f"{side}-field")
        a.result("confirm-field", "failure")
        a.add("fix", "field", ["REAL"])
        a.add("base", "field", [])
        a.add("fix-1", "field", ["REAL"])
        out = os.path.join(self.tmp.name, "out")
        rnd.compare(a.root, a.write_needs(), out, NOISE)
        meta = os.path.join(self.tmp.name, "meta.json")
        with open(meta, "w") as f:
            json.dump({"head": self.head, "base": self.base, "fix": "f" * 40, "fix_tree": self.fix_tree(),
                       "repository": "r", "run": "r"}, f)
        r = rnd.report(a.root, a.needs_path, os.path.join(out, "candidates.json"), meta, self.r.dir,
                       os.path.join(self.tmp.name, "harness-report.json"))
        self.assertEqual(r["verdict"], "incomplete")
        self.assertIn("field: no report from fix-2", r["problems"])
        self.assertIn("field: the runs again did not finish (failure)", r["problems"])


class ToolingTests(unittest.TestCase):
    def test_the_tooling_list(self):
        for p in ["Tools/harness-round/noise-codes.txt", ".github/workflows/job-scenarios.yml",
                  "Tests/ScenarioShared/Evidence.cs", ".github/scripts/nightly-fresh.sh"]:
            self.assertTrue(rnd.is_tooling(p), p)

    def test_what_is_not_tooling(self):
        for p in ["Shared/app.cs", ".github/workflows/build-and-release.yml",
                  "Tests/AgOpenWeb.FieldScenarios.Tests/X.cs", "Tools/harness-runner/run-round.sh",
                  ".github/workflows/sub/x-scenarios.yml"]:
            self.assertFalse(rnd.is_tooling(p), p)

    def test_the_noise_list_reads(self):
        self.assertIn("HOST-LOOP-SLOW", rnd.noise_codes())


if __name__ == "__main__":
    unittest.main()
