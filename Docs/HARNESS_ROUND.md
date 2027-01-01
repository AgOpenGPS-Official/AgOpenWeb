# Running a harness round

From the first sprint after Release 1, every pull request carries the report of a clean harness round
as its last commit (rule 3 in [CONTRIBUTING.md](../CONTRIBUTING.md#before-you-open-a-pull-request)).
You run the round yourself, in your own fork, on GitHub's runners. It costs you nothing on a public
fork, and nobody else has to run anything for you.

## What a round does

The round runs all eleven scenario harnesses ([HARNESSES.md](HARNESSES.md)) on two sides:

- **the base**: `develop` as it is when the round starts;
- **the fix**: your branch merged into that `develop`, the code your PR would merge.

Then it compares the two sides' reports. A finding that only the fix side has is run again, twice on
each side, and counts as your PR's only when it comes back on all three fix runs and on none of the
base's. Anything else is noise: it is listed with its counts and does not fail the round. A few codes
that come and go on unchanged code are listed as noise from the start
([`Tools/harness-round/noise-codes.txt`](../Tools/harness-round/noise-codes.txt)).

When the round is clean, it signs its report and pushes it to your branch as the last commit. Upstream,
the `harness-report` check on your PR verifies that report when you mark the PR ready for review.

A round takes about 3 hours (2 h 20 to 2 h 50 in the trials).

## Before the first round

1. Fork the repository, if you haven't. The fork must be public, which forks of a public repository are.
2. Open your fork's **Actions** tab and click **I understand my workflows, go ahead and enable them**.
   GitHub asks this once per fork. Until then the round's workflow cannot be started.

Nothing else: the round needs no secret, token or setting.

## Running it

1. Push your branch to your fork, with everything the PR will contain, and open the PR as a **draft**
   (**Create draft pull request**; `gh pr create --draft`).
2. In your fork's **Actions** tab, pick **Harness Round**, then **Run workflow**, choose your branch and
   run it. With the `gh` command line: `gh workflow run pr-harness.yml --ref <your branch>`.
3. Don't push to the branch while it runs. If the branch moves, the round tested code that is no longer
   the branch's, and it will not push its report.

## When it ends

The run's summary says what happened: the first runs, side by side; what was run again; and the
report. The report is also an artifact of the run (`harness-report`).

**Clean.** Your branch has a new last commit, *Harness round: clean (... merged into ...)*, adding
`HarnessReports/<your last commit>/`. Pull it (`git pull`) before you do anything else on the branch.
The push updates your draft PR, but GitHub does not start the check for a push made by a workflow: click
**Ready for review** on the PR (`gh pr ready`), and the `harness-report` check runs on the report. If the
PR is not a draft, close it and reopen it. The report covers exactly the commit before it: **any
commit after the report needs a new round**, and so does GitHub's **Update branch** button, which adds a
merge commit.

**Findings.** The summary lists each confirmed finding: its harness and job, its code and what it saw.
The round pushes nothing. Fix it as the project fixes every finding:

1. Take the bug report dump the harness left (the artifact `fix-<harness>-scenarios-evidence`, where the
   harness keeps one; `evidence/<job>.zip` inside it). It holds the app's settings, field, job and GPS log
   at the moment the finding was seen.
2. Build a unit test from it that fails on `develop`'s code and passes with your fix.
3. Push the fix and the test, and run the round again.

A finding that is not yours (the base has it too) is never counted against you. If you think a
confirmed finding is noise, say so in your issue, with the run's link: a maintainer decides whether its
code goes on the noise list.

**Incomplete.** A side did not finish: a harness job failed, or a report is missing. The summary names
which. Open that job's log. A runner that failed or ran out of time: run the round again. If the base
side fails too, `develop` has a problem: say so in your issue.

**Conflicts with develop.** The round stops at its first job: merge `develop` into your branch or rebase
onto it, push, and run the round again.

## When the check fails

The `harness-report` check names its reason:

| Reason | What to do |
|---|---|
| no report | Run the round on your branch. Its clean report must be the PR's last commit. |
| the last commit is not a report commit | A commit was added after the report, or the report commit was changed. Run the round again. |
| the report is not for this code | The report names another commit. Run the round again on the branch as it is. |
| signature does not hold | The report was changed after the round signed it, or it was not made by your fork's own **Harness Round** on GitHub's runners. Don't edit the report. Run the round again. |
| the round did not test this merge | The report does not match your branch merged into its base. Run the round again. |
| round older than 2 days | Run the round again: `develop` has moved on. |
| tooling changed on develop since your round | The harnesses or the round changed on `develop` after your round. Run the round again. |
| tooling changed in this PR: maintainer review | Your PR changes the harness workflows, the round's tools or `Tests/ScenarioShared/`. A maintainer reviews that change before anything else; agree it in your issue first. |
| N new findings | The round found something. See **Findings** above. |
| the round is incomplete | See **Incomplete** above. |

When your PR changes a scenario project (`Tests/*Scenarios.Tests/`), the check passes but lists the files,
so the review looks at how they judge. A harness job your PR adds has no base side: all of its findings
are your PR's.

## A walk report for a change to the navigation

A PR that changes the navigation (rule 8 in [CONTRIBUTING.md](../CONTRIBUTING.md#before-you-open-a-pull-request): the
U-turn planner, guidance, tracks, the GPS cycle) carries a walk report as well, in force now, for everyone. The
harnesses drive a few fields; the planner's corpus has hundreds (farm fields, generated ones, the fields of past
issues), and its walks show what a change does to every turn and pass of them. A change that looks right on its
own field can lose turns, shorten passes or make the app and the planner disagree elsewhere. The report shows
that before review, and the author explains it, not the maintainers.

**Run** the walks on two builds, `develop` and your branch merged into it, both built `-c Release` (Debug takes
three times as long). Each writes to the folder its variable names, one per side:

| Walk | Test | Output |
|---|---|---|
| The planner alone, 1 case in 13 | `PlannerWalkTests.The_corpus_one_case_in_thirteen` | `WALK_OUT` |
| The planner through the app's pipeline, 1 in 119 | `PipelineWalkTests.The_planner_through_the_pipeline_on_a_sample_of_the_corpus` | `WALK_OUT` |
| Every turn, 1 setup in 13 | `EveryTurnOfTheCorpusTests.Every_turn_of_the_corpus` with `TURNS_EVERY=13` | `TURNS_OUT` |

The method before the planner (`AGOPENWEB_FEATURES=oldturn`, `The_present_method_on_a_sample_of_the_corpus`) is
not in the report: it is off by default, and one of its cases gives another result from run to run on the same
build.

For example:

```bash
WALK_OUT=/tmp/base/plain dotnet test Tests/AgOpenWeb.Services.Tests -c Release \
  --filter "FullyQualifiedName~PlannerWalkTests.The_corpus_one_case_in_thirteen" --logger "console;verbosity=detailed"
```

On a 12-core machine one side takes about 40 minutes, most of it the pipeline walk (26 minutes); on a 4-core
runner, about three times that. `Tools/turns-summary.py <base folder> <fix folder>` compares the every-turn
folders. `WALK_IDS` (cases separated by `;`) walks only the cases named through the pipeline, for the field of
your own issue.

**The report**, in the PR's description or a comment on it, gives for each walk develop against the PR, as a
number and a percent: turns made, moves by hand, metres driven, stretches never driven, turns that break a rule,
turns onto worked ground, the cases where the app differs from the planner, and the turns lost and gained. Then
every difference, one by one: each turn lost, each stretch that got shorter, each case where the app and the
planner part, with why.

**What passes:** a new rule break or a new fault stops the PR; fix it. Any other difference is fine when it is
explained and is what the change is for. One that is not explained goes back to the author, like any review
comment (rule 6).

A fix for a field of an issue adds that field to the corpus (`Tests/AgOpenWeb.Services.Tests/TestData/PlannerCorpus/issue-fields.json`,
last in the list so the samples keep their cases), so every later walk drives it too.

## For the maintainers

- The round is `.github/workflows/pr-harness.yml`; the merge each harness job makes is
  `.github/scripts/round-checkout.sh`; the counting and the check's logic are
  `Tools/harness-round/round.py` (with its tests). The check is `.github/workflows/harness-report.yml` and
  `.github/scripts/harness-report-check.sh`, on `pull_request_target`, so a PR cannot change its own check.
- GitHub blocks `pull_request_target` in public repositories by default since 2 December 2026. The
  repository's Actions policy *allow pull_request_target: harness-report* (**Settings > Actions >
  Policies**) allows it for `harness-report.yml` only; a new `pull_request_target` workflow needs its own
  place in it, or it ends in `startup_failure`.
- A report pushed by the round starts no workflow upstream: the check runs when the author marks the PR
  ready for review (or reopens it), and the PR's CI may wait for your approval as any fork PR's does.
- A maintainer's PR needs no report: `MAINTAINERS` in `harness-report.yml` lists them (a report that is
  there is checked all the same). A new maintainer is added there and to `ALLOWED` in the `claude-md` job of
  `build-and-release.yml`.
- Until the repository variable `HARNESS_REPORT_REQUIRED` is `true`, a PR with no report passes the check
  with a note. Set it, and make `harness-report` a required check on `develop`, the day the first sprint
  after Release 1 opens: `gh variable set HARNESS_REPORT_REQUIRED --body true`.
- The design and how it was built and tried: [Plans/CONTRIBUTION_GATE_PLAN.md](../Plans/CONTRIBUTION_GATE_PLAN.md),
  [Plans/PR_HARNESS_BUILD_PLAN.md](../Plans/PR_HARNESS_BUILD_PLAN.md).
