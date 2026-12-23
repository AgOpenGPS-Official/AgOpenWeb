#!/usr/bin/env python3
# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
"""A harness round: compare the two sides, write the report, verify a PR's report.

    round.py compare ARTIFACTS NEEDS.json OUT_DIR
    round.py report  ARTIFACTS NEEDS.json CANDIDATES.json META.json GIT_DIR OUT.json
    round.py verify  GIT_DIR PR_HEAD DEVELOP SIGNED_AT [NOW]
    round.py tooling GIT_DIR REV

The round (.github/workflows/pr-harness.yml) runs every harness on two sides: the base, develop's
tip when the round starts, and the fix, the PR's branch merged into it. Then it runs again, twice
on each side, only the jobs where the fix had a finding the base did not. A finding is the PR's
(confirmed) when it came back on both reruns of the fix and on neither rerun of the base; anything
else is noise and is listed, not counted. Plans/PR_HARNESS_BUILD_PLAN.md has the design.

ARTIFACTS is the run's artifacts, each in a folder of its own name (actions/download-artifact with
no name): "<side>-<harness>-scenarios-report[-<job>]" holding one report, the side one of fix, base,
fix-1, fix-2, base-1, base-2. NEEDS.json is the workflow's `toJSON(needs)`: the jobs that call the
harness workflows are named fix-<h>, base-<h> and confirm-<h>, <h> the workflow's name without
-scenarios.yml.

compare  writes OUT_DIR/candidates.json (the round's state and the new findings by job) and
         OUT_DIR/confirm.json ({<h>: [{side, only}, ...]} for the harnesses to run again, the
         matrix of each confirm-<h> job), and OUT_DIR/compare.md for the run's summary.
report   writes the round's report, harness-report.json, and OUT.json's .md beside it.
         META.json holds head, base, fix, fix_tree, repository and run; the tooling is read from
         GIT_DIR at the fix tree (the round need not have the fix commit).
verify   is the upstream check (harness-report.yml): the PR's last commit is a clean report of
         a round that tested this PR merged into develop, with develop's tooling, signed (by
         Sigstore's log, SIGNED_AT, checked by the workflow; "-" when the signature
         did not hold) in the last 2 days. Exit 1 with the
         reasons when it is not.
tooling  prints the tooling files at REV and their blob ids.

A side that did not finish (a job failed, a report missing) makes the round incomplete, never
clean: a missing report reads as a quiet run otherwise. Python's standard library only.
"""
import datetime
import fnmatch
import importlib.util
import json
import os
import re
import subprocess
import sys

sys.dont_write_bytecode = True  # no __pycache__ beside the tools
HERE = os.path.dirname(os.path.abspath(__file__))
_spec = importlib.util.spec_from_file_location(
    "combine", os.path.join(HERE, "..", "combine-job-reports.py"))
_combine = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_combine)
ORDER = _combine.ORDER

SCHEMA = 1
MAX_AGE = datetime.timedelta(days=2)
RERUNS = ("1", "2")
REPORT_DIR = re.compile(r"^(?P<side>fix|base)(?:-(?P<rerun>[12]))?-(?P<harness>[a-z][a-z-]*?)-scenarios-report(?:-(?P<job>.+))?$")
REPORT_FILES = ("harness-report.json", "harness-report.sigstore.json")
SCENARIO_PROJECT = re.compile(r"^Tests/[^/]+Scenarios\.Tests/")

# What judges a round: a PR that changes one of these is reviewed by a maintainer, and a round run
# with other tooling than develop's is run again (Plans/CONTRIBUTION_GATE_PLAN.md).
TOOLING = [
    ".github/workflows/pr-harness.yml",
    ".github/workflows/harness-report.yml",
    ".github/workflows/*-scenarios.yml",
    ".github/actions/**",
    ".github/scripts/**",
    "Tools/harness-round/**",
    "Tools/compare-reports.py",
    "Tools/combine-job-reports.py",
    "Tools/harness-runner/sweep-shards.py",
    "Tools/harness-runner/sweep-shards.txt",
    "Tests/ScenarioShared/**",
]


class RoundError(Exception):
    """Input the round cannot read: stop, never read it as a quiet run."""


# --- reading ---------------------------------------------------------------------------------

def noise_codes(path=os.path.join(HERE, "noise-codes.txt")):
    with open(path, encoding="utf-8") as f:
        return {l.strip() for l in f if l.strip() and not l.lstrip().startswith("#")}


def is_listed_noise(code, noise):
    return code.split(" ", 1)[0] in noise


def read_report(path):
    """{code: {severity, text}} of one report; RoundError when it cannot be read."""
    try:
        found = _combine.findings(path)
    except SystemExit as e:  # findings() stops on an entry it cannot read
        raise RoundError(str(e))
    if found is None:
        raise RoundError(f"no report at {path}")
    return {code: {"severity": sev, "text": text} for sev, code, _n, text, _seen in found}


def scan_artifacts(root):
    """{(side, rerun or '', harness, job or ''): report path} from the run's artifact folders."""
    out = {}
    for name in sorted(os.listdir(root)):
        m = REPORT_DIR.match(name)
        folder = os.path.join(root, name)
        if not m or not os.path.isdir(folder):
            continue
        reports = [f for f in os.listdir(folder) if f.endswith(".md")]
        if len(reports) != 1:
            raise RoundError(f"{name}: {len(reports)} reports in the artifact, expected one")
        out[(m["side"], m["rerun"] or "", m["harness"], m["job"] or "")] = os.path.join(folder, reports[0])
    return out


def read_needs(path):
    """{job id: result} from the workflow's toJSON(needs)."""
    with open(path, encoding="utf-8") as f:
        needs = json.load(f)
    return {k: (v or {}).get("result", "") for k, v in needs.items()}


def unit_name(harness, job):
    return f"{harness}/{job}" if job else harness


# --- compare ---------------------------------------------------------------------------------

def compare(artifacts, needs_path, out_dir, noise=None):
    noise = noise_codes() if noise is None else noise
    results = read_needs(needs_path)
    reports = scan_artifacts(artifacts)
    harnesses = sorted({k[len("fix-"):] for k in results if k.startswith("fix-")})
    problems = []
    for h in harnesses:
        for side in ("fix", "base"):
            r = results.get(f"{side}-{h}", "missing")
            if r != "success":
                problems.append(f"{h}: the {side} side did not finish ({r})")

    def units(side):
        return {(h, j): p for (s, rr, h, j), p in reports.items() if s == side and rr == ""}

    fix, base = units("fix"), units("base")
    for h, j in sorted(set(base) - set(fix)):
        problems.append(f"{unit_name(h, j)}: no report on the fix side")
    for h in harnesses:
        if not any(k[0] == h for k in fix):
            problems.append(f"{h}: no report on the fix side")
        if not any(k[0] == h for k in base):
            problems.append(f"{h}: no report on the base side")

    jobs = []
    for (h, j), fix_path in sorted(fix.items()):
        try:
            f = read_report(fix_path)
            b = read_report(base[(h, j)]) if (h, j) in base else None
        except RoundError as e:
            problems.append(f"{unit_name(h, j)}: {e}")
            continue
        new = sorted(c for c in f if b is None or c not in b)
        jobs.append({
            "harness": h, "job": j, "new_job": b is None,
            "candidates": [dict(code=c, **f[c]) for c in new if not is_listed_noise(c, noise)],
            "listed_noise": [c for c in new if is_listed_noise(c, noise)],
            "gone": sorted(c for c in (b or {}) if c not in f),
            "both": sorted(c for c in f if b is not None and c in b),
        })

    confirm = {}
    for u in jobs:
        if not u["candidates"]:
            continue
        c = confirm.setdefault(u["harness"], {"fix": [], "base": [], "multi": False})
        c["multi"] = c["multi"] or bool(u["job"])
        c["fix"].append(u["job"])
        if not u["new_job"]:
            c["base"].append(u["job"])
    matrix = {}
    for h, c in confirm.items():
        entries = [{"side": f"fix-{r}", "only": ",".join(c["fix"]) if c["multi"] else ""} for r in RERUNS]
        if c["base"] or not c["multi"]:  # a job new with the PR has no base to run again
            entries += [{"side": f"base-{r}", "only": ",".join(c["base"]) if c["multi"] else ""} for r in RERUNS]
        matrix[h] = entries

    state = {"schema": SCHEMA, "complete": not problems, "problems": problems, "jobs": jobs}
    os.makedirs(out_dir, exist_ok=True)
    _write_json(os.path.join(out_dir, "candidates.json"), state)
    _write_json(os.path.join(out_dir, "confirm.json"), matrix if not problems else {})
    with open(os.path.join(out_dir, "compare.md"), "w", encoding="utf-8") as f:
        f.write(_compare_md(state, matrix))
    return state, matrix


def _compare_md(state, matrix):
    lines = ["# Harness round: the first runs", ""]
    if state["problems"]:
        lines += ["**Incomplete**: the round stops here.", ""] + [f"- {p}" for p in state["problems"]] + [""]
    for u in state["jobs"]:
        lines.append(f"- `{unit_name(u['harness'], u['job'])}`{' (new job)' if u['new_job'] else ''}: "
                     f"{len(u['candidates'])} new, {len(u['gone'])} gone, {len(u['both'])} in both"
                     + (f", listed noise {', '.join(u['listed_noise'])}" if u["listed_noise"] else ""))
        lines += [f"  - new: `{c['code']}` {c['text']}" for c in u["candidates"]]
    lines += ["", "Run again: " + (", ".join(sorted(matrix)) if matrix else "nothing") + "."]
    return "\n".join(lines) + "\n"


# --- report ----------------------------------------------------------------------------------

def report(artifacts, needs_path, candidates_path, meta_path, git_dir, out_path):
    with open(candidates_path, encoding="utf-8") as f:
        state = json.load(f)
    with open(meta_path, encoding="utf-8") as f:
        meta = json.load(f)
    for key in ("head", "base", "fix", "fix_tree", "repository", "run"):
        if not meta.get(key):
            raise RoundError(f"{meta_path}: no {key}")
    results = read_needs(needs_path)
    reports = scan_artifacts(artifacts)
    problems = list(state["problems"])

    harnesses = []
    for u in state["jobs"]:
        h, j = u["harness"], u["job"]
        entry = {"harness": h, "job": j, "confirmed": [], "noise": [],
                 "listed_noise": u["listed_noise"], "gone": u["gone"], "both": u["both"]}
        if u["candidates"]:
            r = results.get(f"confirm-{h}", "missing")
            if r != "success":
                problems.append(f"{unit_name(h, j)}: the runs again did not finish ({r})")
            reruns = {}
            for side in ("fix",) + (() if u["new_job"] else ("base",)):
                for rr in RERUNS:
                    path = reports.get((side, rr, h, j))
                    if path is None:
                        problems.append(f"{unit_name(h, j)}: no report from {side}-{rr}")
                        continue
                    try:
                        reruns[(side, rr)] = read_report(path)
                    except RoundError as e:
                        problems.append(f"{unit_name(h, j)}: {e}")
            for c in u["candidates"]:
                code = c["code"]
                fix_seen = [1] + [int(code in reruns.get(("fix", rr), {})) for rr in RERUNS]
                base_seen = [] if u["new_job"] else [0] + [int(code in reruns.get(("base", rr), {})) for rr in RERUNS]
                if all(fix_seen) and not any(base_seen):
                    entry["confirmed"].append({
                        "code": code, "severity": c["severity"], "text": c["text"],
                        "fix": fix_seen, "base": base_seen,
                        "evidence": f"fix-{h}-scenarios-evidence" + (f"-{j}" if j else "")})
                else:
                    entry["noise"].append({"code": code, "fix": fix_seen, "base": base_seen})
        harnesses.append(entry)

    confirmed = sum(len(e["confirmed"]) for e in harnesses)
    out = {
        "schema": SCHEMA,
        "head": meta["head"], "base": meta["base"], "fix": meta["fix"], "fix_tree": meta["fix_tree"],
        "repository": meta["repository"], "run": meta["run"],
        "tooling": tooling(git_dir, meta["fix_tree"]),
        "harnesses": harnesses,
        "problems": problems,
        "verdict": "incomplete" if problems else ("findings" if confirmed else "clean"),
    }
    _write_json(out_path, out)
    with open(os.path.splitext(out_path)[0] + ".md", "w", encoding="utf-8") as f:
        f.write(report_md(out))
    return out


def report_md(r):
    lines = [f"# Harness round: {r['verdict']}", "",
             f"`{r['head'][:10]}` merged into develop `{r['base'][:10]}`. {r['run']}", ""]
    if r["problems"]:
        lines += ["## Did not finish", ""] + [f"- {p}" for p in r["problems"]] + [""]
    confirmed = [(e, c) for e in r["harnesses"] for c in e["confirmed"]]
    rank = lambda ec: (ORDER.index(ec[1]["severity"]) if ec[1]["severity"] in ORDER else len(ORDER), ec[1]["code"])
    lines += ["## New with this PR (confirmed)", ""]
    lines += [f"- **{c['severity']}** `{c['code']}` in `{unit_name(e['harness'], e['job'])}`: {c['text']} "
              f"(evidence: `{c['evidence']}`)" for e, c in sorted(confirmed, key=rank)] or ["None."]
    lines += ["", "## Each harness", "", "| Harness | New | Noise | Listed noise | Gone | Both |", "|---|---|---|---|---|---|"]
    for e in r["harnesses"]:
        noise = ", ".join(f"`{n['code']}` fix {n['fix']} base {n['base']}" for n in e["noise"])
        lines.append(f"| `{unit_name(e['harness'], e['job'])}` | {len(e['confirmed'])} | {noise or '-'} | "
                     f"{', '.join(e['listed_noise']) or '-'} | {len(e['gone'])} | {len(e['both'])} |")
    return "\n".join(lines) + "\n"


# --- git -------------------------------------------------------------------------------------

def git(git_dir, *args, check=True):
    p = subprocess.run(["git", "-C", git_dir, *args], capture_output=True, text=True)
    if check and p.returncode != 0:
        raise RoundError(f"git {' '.join(args)}: {p.stderr.strip()}")
    return p


def is_tooling(path):
    for pattern in TOOLING:
        if pattern.endswith("/**"):
            if path.startswith(pattern[:-2]):
                return True
        elif fnmatch.fnmatchcase(path, pattern) and path.count("/") == pattern.count("/"):
            return True
    return False


def tooling(git_dir, rev):
    """{path: blob id} of the tooling files in REV (a commit or a tree)."""
    out = {}
    for line in git(git_dir, "ls-tree", "-r", "--full-tree", rev).stdout.splitlines():
        info, path = line.split("\t", 1)
        if is_tooling(path):
            out[path] = info.split()[2]
    return out


def _parse_time(s):
    t = datetime.datetime.fromisoformat(s.replace("Z", "+00:00"))
    if t.tzinfo is None:
        raise RoundError(f"a time without its zone: {s}")
    return t


SHA = re.compile(r"^[0-9a-f]{40}$")


def _check_shape(r):
    """The report as the round writes it; a list of what is wrong."""
    wrong = []
    if r.get("schema") != SCHEMA:
        wrong.append(f"schema {r.get('schema')!r}, expected {SCHEMA}")
    for key in ("head", "base", "fix", "fix_tree"):
        if not isinstance(r.get(key), str) or not SHA.match(r[key]):
            wrong.append(f"{key} is not a commit id")
    if not isinstance(r.get("tooling"), dict):
        wrong.append("no tooling")
    if not isinstance(r.get("harnesses"), list) or not r.get("harnesses"):
        wrong.append("no harnesses")
    elif not all(isinstance(e, dict) and isinstance(e.get("confirmed"), list) for e in r["harnesses"]):
        wrong.append("a harness without its confirmed list")
    if r.get("verdict") not in ("clean", "findings", "incomplete"):
        wrong.append(f"verdict {r.get('verdict')!r}")
    return wrong


def verify(git_dir, pr_head, develop, signed_at, now=None):
    """(reasons it fails, notes for the review). No reasons: the check passes."""
    reasons, notes = [], []
    now = _parse_time(now) if now else datetime.datetime.now(datetime.timezone.utc)

    # 1. The package: the PR's last commit adds the report of the commit before it, and nothing else.
    parents = git(git_dir, "rev-list", "--parents", "-n", "1", pr_head).stdout.split()[1:]
    if len(parents) != 1:
        return ["no report: the last commit is a merge, not a report commit"], notes
    parent = parents[0]
    changes = git(git_dir, "diff-tree", "-r", "--no-commit-id", "--name-status", parent, pr_head).stdout.splitlines()
    expected = {f"A\tHarnessReports/{parent}/{f}" for f in REPORT_FILES}
    if set(changes) != expected:
        added = [c.split("\t", 1)[1] for c in changes]
        if not any(a.startswith("HarnessReports/") for a in added):
            return ["no report: the last commit is not a report commit"], notes
        if any(a.startswith("HarnessReports/") and not a.startswith(f"HarnessReports/{parent}/") for a in added):
            return ["the report is not for this code (it names another commit)"], notes
        return ["the last commit is not a report commit (it changes more than the report's two files)"], notes
    raw = git(git_dir, "show", f"{pr_head}:HarnessReports/{parent}/harness-report.json").stdout
    try:
        r = json.loads(raw)
    except ValueError as e:
        return [f"the report does not read: {e}"], notes
    wrong = _check_shape(r)
    if wrong:
        return ["the report does not read: " + "; ".join(wrong)], notes

    # 4. The merge it tested, and when.
    if r["head"] != parent:
        reasons.append("the report is not for this code (its head is another commit)")
    if git(git_dir, "merge-base", "--is-ancestor", r["base"], develop, check=False).returncode != 0:
        reasons.append("the round's base is not a commit of develop")
    merged = git(git_dir, "merge-tree", "--write-tree", r["base"], parent, check=False)
    tree = merged.stdout.split("\n", 1)[0].strip()
    if merged.returncode != 0:
        reasons.append("the round did not test this merge (it conflicts with the round's base)")
        tree = None
    elif tree != r["fix_tree"]:
        reasons.append("the round did not test this merge (the code it tested is not this PR merged into its base)")
    if signed_at == "-":  # the workflow could not verify the signature
        reasons.append("signature does not hold: the report was not signed by this repository's "
                       "pr-harness.yml run on this PR's code, or it was changed after")
    else:
        age = now - _parse_time(signed_at)
        if age > MAX_AGE:
            reasons.append(f"round older than 2 days ({age.days} days): run it again")
        elif age < -datetime.timedelta(minutes=10):
            reasons.append("the signature's time is in the future")

    # 3. The tooling is develop's, now.
    if tree:
        tested, current = tooling(git_dir, tree), tooling(git_dir, develop)
        if r["tooling"] != tested:
            reasons.append("the report's tooling is not the tooling of the code it tested")
        changed = sorted(p for p in set(tested) | set(current) if tested.get(p) != current.get(p))
        if changed:
            fork = git(git_dir, "merge-base", parent, develop).stdout.strip()
            by_pr = set(git(git_dir, "diff", "--name-only", fork, parent).stdout.split())
            if by_pr & set(changed):
                reasons.append("tooling changed in this PR: maintainer review (" + ", ".join(sorted(by_pr & set(changed))) + ")")
            else:
                reasons.append("tooling changed on develop since your round: run it again (" + ", ".join(changed) + ")")

    # 5. The verdict.
    confirmed = [c["code"] for e in r["harnesses"] for c in e["confirmed"]]
    if confirmed:
        reasons.append(f"{len(confirmed)} new finding{'s' if len(confirmed) != 1 else ''}: " + ", ".join(confirmed))
    elif r["verdict"] != "clean":
        reasons.append(f"the round is {r['verdict']}, not clean")

    # 6. Harness changes, for the review.
    fork = git(git_dir, "merge-base", parent, develop).stdout.strip()
    scenario = [p for p in git(git_dir, "diff", "--name-only", fork, parent).stdout.split() if SCENARIO_PROJECT.match(p)]
    if scenario:
        notes.append("This PR changes scenario projects (review their judging): " + ", ".join(scenario))
    return reasons, notes


# --- main ------------------------------------------------------------------------------------

def _write_json(path, value):
    with open(path, "w", encoding="utf-8") as f:
        json.dump(value, f, indent=2, sort_keys=False)
        f.write("\n")


def main(argv):
    cmd, args = (argv[1], argv[2:]) if len(argv) > 1 else ("", [])
    try:
        if cmd == "compare" and len(args) == 3:
            state, _ = compare(*args)
            print(open(os.path.join(args[2], "compare.md"), encoding="utf-8").read())
            return 0
        if cmd == "report" and len(args) == 6:
            r = report(*args)
            print(report_md(r))
            return 0
        if cmd == "verify" and len(args) in (4, 5):
            reasons, notes = verify(*args)
            for n in notes:
                print(f"Note: {n}")
            if reasons:
                for x in reasons:
                    print(f"FAIL: {x}")
                return 1
            print("The harness report holds.")
            return 0
        if cmd == "tooling" and len(args) == 2:
            for p, blob in sorted(tooling(*args).items()):
                print(f"{blob} {p}")
            return 0
    except RoundError as e:
        print(f"round.py {cmd}: {e}", file=sys.stderr)
        return 2
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv))
