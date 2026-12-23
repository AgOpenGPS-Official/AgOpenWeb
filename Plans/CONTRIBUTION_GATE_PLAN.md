# Contribution gate: a PR arrives with a clean harness round

**Status:** agreed 2026-12-02. The rules were made public on 2026-12-21. The build is planned in [PR_HARNESS_BUILD_PLAN.md](PR_HARNESS_BUILD_PLAN.md). The first work after Release 1, in place before the
sprints of [SPRINTS_AFTER_R1_PLAN.md](SPRINTS_AFTER_R1_PLAN.md) take PRs.

## Why

Until Release 1 the maintainer ran the harness rounds on contributors' PRs and fixed what they
found. That does not scale: several contributors have features waiting, most of the code is
written by AI coding agents, and not every author checks what their agent wrote. The CI checks do
not find these bugs; the harnesses do, because they drive the new code and compare it with what
the code did before. A finding new with a PR is the PR's.

So after Release 1 the work moves to the author: **a PR is a complete package, the change and the
report of a clean harness round on it, and nothing merges into develop without one.** The
maintainer reviews what the harness cannot judge (is it wanted, is it in scope, is it built to the
rules) and no longer runs rounds or fixes a contributor's regressions. How an author gets to a
clean round is the author's business.

The maintainer's own PRs go through the same gate, the same way.

## The rules for a PR

1. **An agreed issue first.** A feature or a change of behaviour starts as an issue the maintainer
   has accepted, with its scope. A PR without one is not reviewed.
2. **The whole feature in one PR.** No size limit: a feature is not delivered piecemeal, so the
   round checks all of it together and every part is reviewed beside the rest.
3. **A clean round on the PR's code, in the PR** (below), checked by the `harness-report` check.
   A PR without a passing check is not reviewed.
4. **The PR brings its own coverage.** A fix has a unit test that fails on develop and passes with
   it (built from the finding's dump when a harness found it). A feature has unit tests and a
   scenario job in the harness for its area (`Docs/HARNESSES.md`) that drives it: its own round
   then tests it, and every later PR's round keeps it working.
5. **The architecture rules hold.** `ArchitectureTests`, the MainViewModel surface test and the
   hot-path budgets already fail a PR on their own; a PR does not raise a budget to pass.
6. **The author answers for the PR.** Findings and review comments go back to the author, who
   fixes them. The maintainer does not fix a contributor's PR, even when that would be quicker.

## The round: `pr-harness.yml`

One workflow, `workflow_dispatch`, run in the repository the branch is in: the author's fork (a
public fork runs GitHub Actions free; none of the harness workflows needs a secret, they read only
the `NIGHTLY_ALWAYS` variable), or upstream for the maintainer's branches.

- **Both sides, one place.** The base is upstream `develop`'s tip when the round starts;
  the fix is the branch merged into it, so the round tests what the PR merges into (decided
  2026-12-21, replacing the branch's merge base). Every harness runs on both, on the same kind of runner at the nightly's pace
  (8 ms a fix, for two cores), so a difference is the branch's and not the machine's.
- **Every harness, every time.** The path filter the nightly uses for the slow harnesses
  (`nightly-fresh.sh`) is not used: a PR does not get to say what it touches.
- **New findings confirmed.** Each finding new on the fix side is run again, that job only, twice
  on each side. It counts only when it comes back on the fix and not on the base; a one-off is
  listed as noise, not as the PR's.
- **Known noise listed, not counted.** A checked-in list (`Tools/harness-round/noise-codes.txt`)
  of findings that come and go on develop with nothing changed: `HOST-LOOP-SLOW`,
  `CONTROL-TICK-OVER-10-MS`, `SWEEP-PROBE-NOISY` today. Shown in the report, never failing it.
  The list shrinks by fixing the cause; adding a code to it is a maintainer's change.
- **The report**, `harness-report.json`: the fix and base commits, the hashes of the tooling the
  round ran with, and per harness the findings new (confirmed), gone, in both and noise; each
  confirmed finding with its bug report dump beside it in the run's artifacts.
- **Signed.** The workflow attests the report (`actions/attest-build-provenance`, Sigstore): the
  bundle, `harness-report.sigstore.json`, says which workflow file, in which repository, at which
  commit produced this exact report. It is checked without asking the fork for anything.

## The package

The PR's last commit adds only the two files (the round's workflow adds and pushes it when the round is clean, decided 2026-12-21), under `HarnessReports/<fix commit>/`:
`harness-report.json` and `harness-report.sigstore.json`. The fix commit is that commit's parent:
the code the round ran on. The reports are kept in the repository when the PR merges, a record of
what each change was tested with. A PR that changes code after its report needs a new round and a
new report commit.

## The check upstream: `harness-report`

A required check on `develop`, run on every PR with `pull_request`: read-only, no secrets, and it
reads nothing but the PR itself. It passes only when:

- the head commit adds only `HarnessReports/<sha>/` files, and `<sha>` is the head's parent;
- the **signature holds** (`gh attestation verify --bundle`, offline against Sigstore's root): the
  report was made by `.github/workflows/pr-harness.yml` at the parent commit, and the report is
  the one signed;
- at the parent commit, **the round's tooling is develop's**: `pr-harness.yml`,
  `Tools/harness-runner/`, `Tools/compare-reports.py`, `Tools/combine-job-reports.py`,
  `Tests/ScenarioShared/` and the noise list are identical to `develop`'s at the time of the check. Otherwise the check
  fails with "tooling changed: maintainer review": a PR could pass its own round by changing how
  findings are judged, or what its workflow signs;
- the round **tested the merge and is recent**: the PR merged into a `develop` commit, signed in
  the last 2 days;
- the report has **no confirmed new finding**.

A PR that adds or edits scenario jobs in a harness project (rule 4) passes the check, but the
check lists the harness files it changed, so the review sees them. A new job has no base side: its
findings all count as the PR's.

When it fails it says why ("no report", "signature does not hold", "round older than 2 days",
"tooling changed", "3 new findings"). The author fixes it; the maintainer is not involved.

## What the maintainer still does

- Accepts or declines the issue, before any code (rule 1).
- Reviews the code of a PR whose check passed: is it wanted, in scope, built to the rules.
- Reviews a PR that changes the round's tooling, the noise list or an existing scenario's judging.

## Two PRs that break each other

Each PR is clean against develop; two merged together can still break something. The nightly on
develop finds it the next morning. If that proves too late, GitHub's merge queue can run the round
on the commit that would land (`merge_group`, on upstream's runners, one PR at a time), with no
work for the maintainer. Not part of the first step.

## When it starts

- `CONTRIBUTING.md`, `CLAUDE.md` (a "Before a PR" section that agents read; `AGENTS.md` points
  there) and the PR template state the rules and the package.
- Each open PR gets a note: it is reviewed when its sprint starts (as the sprint plan says) and
  only as a complete package from that day.
- The `harness-report` check is made required on `develop` the day the first sprint opens, for
  every PR, the maintainer's included.

## The work

1. `pr-harness.yml`: both sides, the confirming runs, the noise list, the report and its
   attestation.
2. Run it in a test fork: all eleven harnesses, no secret missing; a develop-against-develop round
   to see the noise left; the bundle verified offline from the PR alone.
3. The `harness-report` check; required on `develop`.
4. The rules in `CONTRIBUTING.md`, `CLAUDE.md` and the PR template; the note on the open PRs.
