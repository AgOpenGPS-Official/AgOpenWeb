# Building the contribution gate: the round workflow, the report, the check

**Status:** planned 2026-12-21, not started. It builds the design agreed in
[CONTRIBUTION_GATE_PLAN.md](CONTRIBUTION_GATE_PLAN.md) and has to be in place the day the first sprint
after Release 1 opens ([SPRINTS_AFTER_R1_PLAN.md](SPRINTS_AFTER_R1_PLAN.md)). The rules were made
public on 2026-12-21 (CONTRIBUTING.md, Discussions #1122). Until the workflow exists, they point to
`Docs/HARNESSES.md` and `Tools/harness-runner/README.md` as a preview.

## Decisions (2026-12-21)

- **Both sides of a round run in the fork**, on the same kind of runner. No results are taken from
  upstream's nightly runs. GitHub Actions is free for public forks, and a round depends on nothing
  outside the fork's own run.
- **A round tests the merge.** The base is upstream `develop`'s tip when the round starts; the fix
  side is the PR's branch merged into it. What was tested is what the PR would merge into, so a
  branch that is behind `develop` is not tested against old code. The check accepts a round signed
  in the last 2 days.
- **The workflow pushes the package itself.** When the round is clean, it adds the report commit
  (`HarnessReports/<head>/`, two files) to the branch. It needs `contents: write` in the author's
  own fork and no secret, so every package arrives in the right shape.
- **A new finding counts only when it is confirmed.** It is counted when it comes back on both
  reruns of the fix and on neither rerun of the base. Anything else is listed as noise, with its
  counts, and does not fail the round.

## What a round costs (measured on develop's nightly runs, December 2026)

| Harness | Jobs | Longest job | Runner time |
|---|---|---|---|
| Field job (`job-scenarios.yml`) | 6 + combine | 100 min (rig) | 257 min |
| Working day | 1 | 41 min | 41 min |
| Dump replay | 1 | 29 min | 29 min |
| Vehicle & Tool | 13 shards | 18 min (no sweep) | 29 min (no sweep) |
| Web client | 1 | 23 min | 23 min |
| GPS/NTRIP | 1 | 21 min | 21 min |
| Update | 1 | 17 min | 17 min |
| Steer wizard | 1 | 12 min | 12 min |
| Field | 1 | 6 min | 6 min |
| Machine module | 1 | 5 min | 5 min |
| ISOBUS | 1 | 4 min | 4 min |

- **One side:** about 440 runner-minutes, before the Vehicle & Tool settings sweep. The nightly runs the
  sweep only when what it covers changed and on Sundays; a round always runs it (about another
  100 runner-minutes, split across the shards).
- **A whole round:** about 1,100 runner-minutes for both sides, plus the confirming reruns. That is free
  on a public fork.
- **Wall time:** a free account runs 20 jobs at once, and the first stage has about 60, so jobs queue.
  The longest path is the rig group (about 100 min), then its confirming reruns (about 100 min more).
  Expect 3–4 hours. Phase 4 measures it.

## The shape

```
pr-harness.yml (workflow_dispatch, in the fork, on the branch)
 ├─ resolve      head = the branch head; base = upstream develop's tip; fix = head merged into base,
 │               made by every job itself (.github/scripts/round-checkout.sh), never pushed
 ├─ fix-<h>      ┐ each of the 11 harness workflows called with ref=fix, side=fix
 ├─ base-<h>     ┘ and with ref=base, side=base: 22 calls, side by side
 ├─ compare      the reports per harness and job: new / gone / both, the noise list applied;
 │               writes the confirm matrix (the jobs with a new finding)
 ├─ confirm-<h>  only the harnesses with a candidate: a matrix of fix-1, fix-2, base-1, base-2,
 │               each running only the jobs that had a candidate (the `only` input)
 ├─ report       harness-report.json: confirmed / noise / gone / both, with the tooling hashes
 └─ package      clean: attest the report (Sigstore), commit HarnessReports/<head>/ and push it to
                 the branch, but only if the branch still points at head. Not clean: no commit; the
                 summary lists the findings, and the evidence dumps are kept as artifacts.

harness-report.yml (upstream, pull_request, read-only): verifies the package; a required check
```

## Phase 0: make the eleven harness workflows callable

Each `*-scenarios.yml` gets an `on: workflow_call` beside its `workflow_dispatch`, so a round and the
nightly run the same definition. Nothing about a harness is written twice.

- **Inputs:**
  - `ref`: the commit to check out.
  - `side`: empty for the nightly; `fix`, `base`, `fix-1` and so on for a round.
  - `only`: the jobs or shards to run, in the harnesses with more than one: the field job ones by key,
    the Vehicle & Tool parts by name, the dump replay by dump id. The single-job harnesses don't take it.
  - No `full` input: a call leaves `nightly` unset, and a run that is not a nightly already runs
    everything, the Vehicle & Tool settings sweep included.
- **Artifact names start with the side** when one is given (`fix-field-scenarios-report`). Inside one
  run an artifact name must be unique, and the nightly's names stay as they are, so the bug report
  Worker and `github-compare.sh` keep working.
- **Concurrency.** Today the group is `<harness>-${{ github.ref }}`. A round's 22 calls share one
  `github.ref`, so the fix and the base calls would cancel each other. The group takes the side
  (`<harness>-${{ github.ref }}-${{ inputs.side || 'run' }}`).
- **The "anything new" step** passes when the workflow is called: `nightly` is unset. A round always runs.
- **Dump replay** keeps reading public dumps only. A fork has no private ones, and
  `AGOPENWEB_REPLAY_PRIVATE` is never set in a workflow.
- **The check:** one nightly before and one after the change. The same jobs run, the artifacts have
  the same names, and the findings match.
- **Done 2026-12-22.** The eleven, dispatched on the branch, matched the nightlies of e0562f4f and
  2a9ac7b0 (no new finding; one working-day finding gone against one night only, the noise). A
  temporary caller ran field on the fix and on `develop` side by side (neither cancelled, artifacts
  `fix-` and `base-`), Vehicle & Tool with `only: careful,sweep-zones` (two parts) and the field job
  with `only: turn`.

## Phase 1: the round's tool, `Tools/harness-round/round.py`

Python, standard library only, like `compare-reports.py`. It reuses `combine-job-reports.py`'s
`findings()` to read the reports, so a report is read one way everywhere.

- **`round.py compare <fix-dir> <base-dir>`:** the downloaded artifacts of both sides.
  - Per harness and job: new, gone and in both, by finding code. The noise list,
    `Tools/harness-round/noise-codes.txt`, is moved there from the plan's harness-runner location so
    the tooling sits in one folder.
  - A side that did not finish (a job failed, a report missing) stops the round as **incomplete**, not
    clean. This follows the 2026-11-13 lesson that a missing report reads as a quiet run.
  - Writes `candidates.json` and the confirm matrix: for each harness, the jobs to run again.
- **`round.py report <round-dir>`:** the first runs and the reruns, written as `harness-report.json`.
- **`round.py verify <report> <repo>`:** the upstream check's logic (Phase 3), so it can be tested
  without GitHub.
- **Tests:** `Tools/harness-round/tests/`, Python `unittest`, with small report fixtures. Run in CI
  by a new step in `build-and-release.yml` (seconds).
- **Done 2026-12-22.** As built:
  - The tool reads the run's artifacts by name (`<side>-<harness>-scenarios-report[-<job>]`) and the
    workflow's `toJSON(needs)`, whose jobs are named `fix-<h>`, `base-<h>` and `confirm-<h>`: the
    contract `pr-harness.yml` keeps.
  - `compare` writes `confirm.json`, the matrix of each `confirm-<h>` job (`side`, `only`). A job new
    with the PR has no base reruns; its finding is confirmed on fix 3 of 3.
  - The tooling is hashed as git blob ids, read from the tree, so the check compares it without a
    checkout. The list adds `.github/actions/`, `.github/scripts/` and `harness-report.yml`.
  - The report's shape is checked in `verify` itself (standard library only, no JSON schema file).
  - `verify` recomputes the merge with `git merge-tree --write-tree`; the round must make its fix
    commit the same way (`merge-tree` and `commit-tree`), so the trees are equal by construction.
  - The noise list starts with `HOST-LOOP-SLOW` and `CONTROL-TICK-OVER-10-MS`. `SWEEP-PROBE-NOISY` is
    the spot runner's (`runner-compare.sh`), never in a GitHub report, so it is not listed.
  - 30 tests; breaking each rule (confirmation, age, tooling, the package's shape) fails one.

The report, `harness-report.json`:

```json
{
  "schema": 1,
  "head": "<sha>", "base": "<sha>", "fix": "<sha>", "fix_tree": "<tree sha>",
  "repository": "<owner>/AgOpenWeb", "run": "<run url>",
  "tooling": { "<path>": "<git blob id>", … },
  "problems": [ "…" ],
  "harnesses": [
    { "harness": "job-scenarios", "job": "rig",
      "confirmed": [ { "code": "…", "severity": "…", "text": "…",
                       "fix": [1, 1, 1], "base": [0, 0, 0], "evidence": "<artifact>" } ],
      "noise":  [ { "code": "…", "fix": [1, 0, 1], "base": [0, 0, 0] } ],
      "listed_noise": [ "HOST-LOOP-SLOW" ],
      "gone": [ "…" ], "both": [ "…" ] } ],
  "verdict": "clean"
}
```

`fix` and `base` hold one entry per run: the first, then the two reruns. A confirmed finding is
`fix: [1,1,1]`, `base: [0,0,0]`. A new harness job (rule 4) has no base side, so its findings are
all the PR's.

The tooling hashed (the list the check compares):
- `.github/workflows/pr-harness.yml`, `.github/workflows/*-scenarios.yml` (a round runs those as well)
- `Tools/harness-round/` (the noise list included), `Tools/compare-reports.py`,
  `Tools/combine-job-reports.py`, `Tools/harness-runner/sweep-shards.py` and its shard lists
- `Tests/ScenarioShared/`

## Phase 2: `pr-harness.yml`, the round

Run from the fork's Actions tab on the branch (`workflow_dispatch`, no inputs). Upstream runs the
same file on the maintainers' own branches.

- **resolve:** fetches upstream `develop` (public, no token) and takes its tip as the base. It stops
  at once if the merge conflicts ("conflicts with develop: merge or rebase first") or if the branch's
  last commit is already a report commit.
- **The merge is never pushed** (found building it): a workflow's token may not push commits that
  change workflow files, and develop's newer workflows are in the merge. Each harness job, given the
  head and the base, makes the merge itself (`.github/scripts/round-checkout.sh`, after its checkout):
  `git merge-tree --write-tree` and `git commit-tree` with a fixed author and date, so every job, and
  resolve, makes the same commit, and the check's recomputed tree is the same. The base side checks
  out the base. Each harness workflow takes a `base` input for it.
- **fix and base:** the 22 calls. Both sides run with the harness definitions of the
  workflow's own commit; the check makes sure those are develop's.
- **compare, confirm, report:** as in Phase 1. A matrix over one reusable workflow is allowed
  (`uses` is fixed, `with` takes the matrix), so the confirm stage is one job per harness, skipped
  when the harness has no candidate.
- **package:**
  - Permissions: `id-token: write`, `attestations: write`, `contents: write`.
  - `actions/attest-build-provenance` attests `harness-report.json`. Its bundle is saved as
    `harness-report.sigstore.json`.
  - The commit adds only `HarnessReports/<head>/harness-report.json` and
    `HarnessReports/<head>/harness-report.sigstore.json`. Its message is
    "Harness round: clean (<head> merged into <base>)".
  - It is pushed only if the branch still points at `head`. Otherwise: "the branch moved during the
    round; run it again".
- **Summary:** each harness's new, gone, both and noise, so an author reads the result without
  downloading anything. Each confirmed finding's evidence dump (`evidence/<job>.zip`) is an
  artifact, as the nightly keeps it. Only three harnesses upload one today (field, field job,
  Vehicle & Tool); the report names the artifact for every harness, so the others need theirs added.
- **Job conditions:** the jobs after the reruns are `!cancelled()`: GitHub skips a job when a job
  before it in the chain was skipped, and the reruns are skipped when nothing is new.
- **Tried 2026-12-22 on upstream** (a temporary push trigger, three harnesses: field, ISOBUS, machine
  module; removed before merge):
  - clean: the report was signed and pushed as the branch's last commit;
  - a planted machine module finding: rerun twice on each side, confirmed `fix [1,1,1]`,
    `base [0,0,0]`, verdict `findings`, nothing pushed, the run failed with "Not clean";
  - a branch behind develop that conflicts with it: stopped in resolve with the conflict message.
  The full eleven run first in Phase 4, which measures the wall time.

## Phase 3: `harness-report.yml`, the check upstream

Runs on `pull_request_target` (opened, synchronize, reopened, ready for review) for every PR into `develop`: read-only, no
secrets. On `pull_request` GitHub would run the workflow and the tools as the PR has them, so a PR could
soften the check that judges it; on `pull_request_target` they are develop's. It never checks out or
runs the PR's code: it fetches `pull/<n>/head` and reads the commits as git objects
(`.github/scripts/harness-report-check.sh`, then `round.py verify`). It fails, naming the reason, unless
all of these hold:

1. **The package's shape.** The head commit adds only `HarnessReports/<parent>/` with the two files.
   Reason: "no report", "the last commit is not a report commit", "the report is not for this code".
2. **The signature.** `gh attestation verify harness-report.json --bundle harness-report.sigstore.json
   --repo <the PR's head repository> --signer-workflow <head repository>/.github/workflows/pr-harness.yml
   --source-digest <parent>`. The report was made by that workflow, in that repository, run on the
   PR's code, and it is the report that was signed. Reason: "signature does not hold".
3. **The tooling is develop's.** The tooling files at `<parent>` must be identical to `develop`'s now,
   not just the base's: a round is judged by what the PR merges into (decided 2026-12-21). Reasons:
   - "tooling changed on develop since your round: run it again" when develop moved on.
   - "tooling changed in this PR: maintainer review" when the PR changes them.
4. **The merge tested, and recent.** The report's `head` is `<parent>`, its `base` is a commit of
   `develop`, and merging `<parent>` into `base` again gives the report's `fix_tree`: the code tested
   is the PR merged into develop. The signature's time (Sigstore's transparency log, not the
   author's clock) is within the last 2 days. Reasons: "the round did not test this merge",
   "round older than 2 days: run it again".
5. **The verdict.** `clean`, with no confirmed finding. Reason: "3 new findings".
6. **Harness changes are listed.** Changes to scenario projects (`Tests/*Scenarios.Tests/`) pass, but
   the check lists them in its summary so the review sees them.

It is made required on `develop` the day Sprint 1 opens, for every PR, the maintainers' included.
Before then it runs as a check that is not required, so contributors can try it.

**Built 2026-12-22.** As built:
- Until the repository variable `HARNESS_REPORT_REQUIRED` is `true` (set the day Sprint 1 opens, with
  the branch protection), a PR with no report passes with "Not required yet". A report that is there is
  checked all the same. A merge as the PR's last commit (GitHub's "Update branch") is no report.
- The signature: `gh attestation verify --repo <head repo> --signer-workflow
  github.com/<head repo>/.github/workflows/pr-harness.yml --source-digest <parent>
  --deny-self-hosted-runners`; the round's time is the earliest of Sigstore's verified timestamps. When it
  does not hold, `round.py verify` names it ("signature does not hold") after the package's shape.
- Tried on the report a short round signed on upstream (d9ee5670, Phase 2): against develop it fails
  with "tooling changed in this PR: maintainer review" (that branch is the tooling); against the
  branch's own tooling it holds. The report edited after signing, the same report claimed from another
  repository, and a report commit carrying new code all fail with their reasons.
- **It never ran on a PR until 22 Dec 2026.** GitHub blocks `pull_request_target` in public
  repositories by default since 2 Dec 2026: every run ended in `startup_failure`, a one-step workflow
  too, in the fork as upstream. The repository's Actions policy "allow pull_request_target:
  harness-report" (Settings > Actions > Policies, made by the maintainer 22 Dec) allows it for
  `.github/workflows/harness-report.yml` only. A new `pull_request_target` workflow needs its own place
  in that policy. The trigger always takes the workflow from the default branch, so trying a change to
  it means changing `develop`.
- **The report's push starts nothing upstream** (Phase 4): pushed with the fork's workflow token, it
  left upstream CI waiting for a maintainer's approval and the check not started at all. So the author
  opens the PR as a draft, runs the round, and marks the PR ready for review when the report is in; the
  check also runs on `ready_for_review`. Closing and reopening the PR does the same.

## Phase 4: trial in a test fork

1. **Fork set-up:** a fork under the maintainer's personal account (outside the upstream org, as a
   contributor's would be), Actions enabled, the workflow run on an unchanged
   copy of `develop`. All eleven harnesses run, no secret is missing, and the wall time is measured.
2. **Develop against develop, three times:** what still comes and goes is the noise left. The list is
   seeded with `HOST-LOOP-SLOW`, `CONTROL-TICK-OVER-10-MS` and `SWEEP-PROBE-NOISY`. Any other code is
   fixed or added to the list by a maintainer.
3. **A planted bug:** a known regression on a branch is caught, confirmed and blocks the package.
4. **The check against tampering:**
   - an edited report
   - an extra file in the report commit
   - a changed noise list
   - an old base
   - a report from another repository's run
   - a report for a different commit

   Each must fail with its reason.

**Run 22 Dec 2026** in chriskinal/AgOpenWeb, a fork under the maintainer's personal account:
- **Three rounds of develop against develop**, all clean, nothing confirmed:
  - `round-trial-1`, develop at de6cbf74: `BACKEND-NOT-FREED-AFTER-EXIT` (working day) on the first fix
    run only; the reruns gave fix 0 of 2 and base 0 of 3, so it was noise.
  - `round-trial-2`, develop 2b7a79dd plus a blank line, for the draft PR #1137:
    `WORK-STOPPED-WITH-THE-LINK-UP` (web client) on the base side only.
  - `round-trial-3`, develop 2b7a79dd: nothing.
  - `CONTROL-TICK-OVER-10-MS` on the base side in all three (on the noise list). No other code came and
    went, so the list stays as it is.
- **Wall time:** 2 h 49 alone (`round-trial-1`: 2 h 06 for both sides of the eleven, 41 min for the
  working day's reruns, 1 min for the report); 2 h 19 and 2 h 49 for two rounds side by side. A
  personal account runs 20 jobs at once, so jobs queue. 1,312 runner-minutes a round, free on a public
  fork.
- **The check on a real report from the fork:** "The harness report holds" on #1137 (dcc38bb7), after
  the PR was reopened.
- **The report's push starts no check** upstream (see Phase 3): hence the draft and "Ready for review".
- The planted bug (Phase 2) and the tampering cases (Phase 3) were tried before, on upstream and locally.

## Phase 5: the guide and the rules

- `Docs/HARNESS_ROUND.md`, for contributors:
  - enable Actions in the fork and run "PR harness" on the branch
  - read the summary and use the evidence dumps
  - what to do with an incomplete round, a moved branch or an old base
- CONTRIBUTING.md rule 3 links the guide in place of the preview. Discussions #1122 gets an update.
  CLAUDE.md, `Docs/CI.md` and `Docs/HARNESSES.md` name the workflow and the check.
- **Done 2026-12-22.** The guide has Phase 4's wall time (about 3 hours) and the draft PR marked ready
  for review once the report is in, since the report's push starts no check.

## Order and PRs

Each phase is its own PR, run through the gate by hand as it would be later. Phase 0 changes
the nightly, so it is checked against a nightly before and after. Phases 1 to 3 can be built
side by side once Phase 0 is in, and Phase 4 needs all three. None of it touches the app, so it does
not wait on Release 1. It has to be done and tried before Sprint 1.

## Risks to watch

- **Queueing.** 20 jobs at once on a free account. If a round goes well past 4 hours, merge the
  smallest harnesses into one job per side.
- **Artifact space.** The evidence dumps on both sides and the reruns, kept 30 days in the fork.
  If it gets close to the fork's limit, keep only the evidence of confirmed findings.
- **A harness that weakens its own judging.** A PR could relax a check inside its own scenario
  project and pass. The check lists those files (rule 6 above) and the review reads them.
- **Reusable workflow limits.** 11 distinct workflows, about 33 calls with the confirm stage, well
  within GitHub's limits. Phase 0 checks the current numbers.
