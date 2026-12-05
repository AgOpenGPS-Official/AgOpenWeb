# The U-turn planner: built for production, then wired into the app

**Status:** proposed 2026-12-04, not started. It follows the spike of
[UTURN_PLANNER_PLAN.md](UTURN_PLANNER_PLAN.md), whose report is the evidence for it.

## Decided

- **The search planner replaces the present U-turn method** (the maintainer, 2026-12-04). The present
  method does worse than AgOpenGPS on the fields compared and needs a fix per field shape.
- **Nothing of the spike's code is kept.** It was written to learn from: statics, settings read from
  the environment, one simplified rig. Its wiring into the app failed the scenario harnesses (24 new
  findings, none gone; the spike's report has the round). What is kept is what it showed: the
  method, the settings that work, and the things that were tried and lost ground.
- **Two phases, in this order.** Phase 1 makes the planner fit for production as a component with
  no part of the app in it. Phase 2 wires it in. The spike did both at once and could not tell a
  fault of the planner from a fault of the wiring; the order here is so that each can be told.

## What "the planner" is

One component that answers questions about a field and never acts. It is given the field (fence,
obstacles, which are hard), the track with its nudge, the rig, and the operator's U-turn settings.
It answers:

1. **The passes**: every pass cut into the stretches that can be worked, each with its two ends,
   and at each end whether a turn may land there and, if not, why.
2. **Where this stretch ends** ahead of the tractor, how far that is, and what ends it (fence,
   obstacle, end of the line). The warnings work reads this; it is not built here.
3. **Which stretch comes next** in the mode driven (normal, alternate skip, snake), and which side
   the first turn goes.
4. **A turn** from a pose on one stretch onto the end of another: a path, or no turn and the reason
   in words for the operator. The manual turn is the same question from where the tractor is now.

True of every turn it returns, checked by a judge that is not part of it: forward only, no bend
tighter than `UTurnRadius`, the tractor `UTurnDistanceFromBoundary` from fence and obstacles, beside
a hard fence or an obstacle the whole implement too, landing on the pass along it with 20 m of
room. In skip mode it never lands on a pass the mode leaves out: those are the operator's.

It holds no state of a drive (what is worked, what was asked before): the caller passes that in.
It knows nothing of the state machine, the GPS cycle or threads; a search takes a budget and a
cancellation and is the same on every machine.

## First: read the round

Before Phase 1's scope is fixed, each of the round's new findings is traced from its evidence
(kept in `~/Documents/AgOpenWeb-spike-round-planner/`) to one of three: a fault of the spike's
wiring (Phase 2 must not repeat it), something the planner itself did not cover (Phase 1's scope),
or a harness expectation written around the present method (the harness changes, on purpose).
What is known before tracing:

| Finding | Jobs | Likely belongs to |
|---|---|---|
| First turn points at the edge the operator started from | 39 | Question 3 (Phase 1), asked by the state machine (Phase 2) |
| A turn still "executing" 40 s after the tractor is on its pass | 24 | Phase 2: when a searched turn counts as driven |
| The manual turn does not start; the settings for it change nothing; 25 m out of the field unwarned (Safety) | 3 harnesses | Question 4 for the manual turn (Phase 1), its button (Phase 2) |
| "The end of this pass is behind" said 4 s into a job | 2 | Not known |
| Refused with 49 to 78 % of the field left | 3 | Not known: the spike never walked the harness's own fields |
| Offset implement lands 3 m beside its pass | 1 | Phase 1: the rig |
| Look-ahead and turn-off delay show no effect | Settings sweep | Not known; may follow from a job ending early |

No code is written for this step. Its result is added to this plan.

## Phase 1: the planner

Each step ends with tests that run in the unit test projects, offline, with no app. The steps land
in this order because each is the ground the next is tested on.

**1.1 The contract and the referee.** The types of the four questions and their answers, and the
options (the spike's settings that are kept, as one record with defaults, none from the
environment). Then, before any planner code, the two test tools:
- *The judge*: the spike's scorer written again. It takes a field, a rig and any path and says
  which rule it breaks. It shares no code with the planner.
- *The plain walk*: a field worked from the planner's answers alone, the tractor placed exactly on
  each path, no pipeline and no steering. It says which stretches were worked and, for each that
  was not, the reason the planner gave. It is deterministic, so a change in its result is a change
  in the planner.

The fields: the farm fields and the generated ones the spike used, and those it did not: the job
harness's J, C, P, T and U fields, the testers' fields in the tests, and the twelve exported for
AgOpenGPS with what AgOpenGPS did on the three driven.

**1.2 The allowed area.** The fence moved in, less each obstacle, as a grid of distances; built
once per field and setting, and again only for what changed. Open curves' ends (`CurveEndOpening`
today) are settled here: the spike cut curves as the app extends them and left this open.

**1.3 The pass table.** Question 1 and 2, for straight lines, curves, open curves and closed
tracks. The 15 cases of 6,820 where the spike's table and `PassEnds.Find` differed are looked at
one by one. Whether a pivot's rings are passes of this table or pivots keep no automatic turn is
decided here from what today's code does for them.

**1.4 The rig.** From `RigGeometry`: hitch length, a tool to one side, a trailed tool. An offset
tool moves where the tractor lands so that the tool is on its pass. A trailed tool's place depends
on the path behind it, which a search over poses does not carry: the proposal is to search with a
shape that covers it and then check the turn found with the tool trailed along it, searching on if
it fails. This is the step most likely to change the design, so it comes before the search is
finished, not after.

**1.5 The search.** Hybrid A* as the spike left it: 1.5 m steps, the direct curve tried from each
pose, length as the cost with the body of the field counted three times, the longest turn from the
operator's Max Turn Length (below), and the five savings that were measured (unreachable ground, the backward check,
the priced way, too far for the longest turn, the length held inside the search). The budget is
counted in poses, not time, so the answer does not depend on the machine's load. Why a search
found nothing is part of its answer, not a log file.

**1.6 The turn.** Question 4 on top of the search: the automatic turn, and the manual turn as one
question from the tractor's pose with its own reason when refused. The path leaves in the form the
follower takes (point spacing, headings). Whether a turn may cross itself is decided here: the
spike's did, and the follower had to be changed for it.

**1.7 The order.** Question 3: the next stretch in each mode over a table in pieces, the first
turn's side from where there is ground, a far stretch only when the turn is no longer than the
ground it opens. Today this is spread over the state machine and `YouTurnPathingService`, and it
is where the spike understood least (the snake's order thrown away after a turn off it). The
order stays one turn ahead, as now; the route over a whole field (issue #19) is not part of this.
Not carried over, each measured and worse: the pass next door, looking turns ahead by cost, the
snake's dead-end guard, a tighter limit on length.

**1.8 The present tests.** The 836 tests that touch the U-turn are sorted: those that assert what
the operator gets from a turn become tests of the planner here; those about the trigger, the arrow
and the buttons wait for Phase 2; those that assert how the present code gets there are listed for
removal with it.

**1.9 What it costs.** Time and allocation per question on the development machine and on the Pi
4B, on the same sample each time, and a budget set from the figures for the table and for a search.

**Phase 1 is done when**
- over every field, mode, tool width and skip of 1.1, the judge finds no rule broken in any turn;
- every stretch the plain walk leaves unworked has a reason, and each kind of reason has been
  looked at on at least one field and found true;
- on the three fields driven in AgOpenGPS the plain walk works at least what AgOpenGPS did;
- offset and trailed tools, the manual turn, open and closed curves are answered by the planner
  (or, for pivots, decided otherwise in 1.3);
- the same input gives the same answer on the development machine and the Pi;
- the cost on the Pi is no worse than the spike's (0.5 / 1.3 / 0.5 s of search per turn, slowest
  search 7 s);
- no statics, no environment settings, and the planner's files meet `develop`'s rules.

## Phase 2: into the app

The planner stays behind a switch, off, until this phase's end; the present method is the default
and is not changed meanwhile.

**2.1 The service.** Registered once in `BackendServices`, its config injected, its thread
stated. It owns a worker: questions are asked ahead while a pass is driven, a search never runs in
the GPS cycle, and an answer that comes after the field, track or setting changed is dropped. The
table is made on the field's open step and let go on its close step.

**2.2 The cycle.** `UTurnStep` reads answers and posts questions; nothing is allocated per fix and
the hot-path budgets hold with the switch on.

**2.3 The state machine.** It keeps what is about the person: the trigger and the alarm, the
arrow, a skip changed mid-turn, backing out, the retry, the hand-back. The creation path per mode
goes: every mode asks the same four questions. Each finding of the round that tracing put here is
a failing test first. What is worked and what is not becomes the drive's state passed to the
planner, with the spike's open point settled (a stretch taken over part-way).

**2.4 Following a turn.** The follower's search for the nearest point takes a searched turn as it
is (the spike's fix, made properly, or not needed after 1.6).

**2.5 The operator's words.** Every reason through `YouTurnEffects.TellOperator`, in `en.json`.
The data for the warnings work is offered; the warnings are not built here.

**2.6 The pipeline walk.** The spike's walker (the real `GpsPipelineService`, a bicycle model)
written again as a test tool, and held against the plain walk of 1.1 field by field. A difference
between the two is a fault of the wiring or of following, by construction. Big runs on spot.

**2.7 The switch-over.** In its own changes, after the proof below: the switch on by default; then
the present builder removed (`YouTurnCreationService`, `PassEnds`, `PassSeatWall`, `TurnLanding`,
the landing checks in the pathing service) with the tests listed in 1.8; `Docs/UTURN.md` written
again as the planner's rules.

**Phase 2 is done when**
- a full harness round, the planner on against `develop`, has no new finding, and the findings of
  the present method on the compared fields are gone;
- the pipeline walk and the plain walk agree, or each difference is explained;
- on the Pi no GPS cycle is over 100 ms, no answer is late, and the control loop is as it was;
- a tester has driven it and judged the turns themselves: their shape, their length, where they
  start. The spike's figures count ground and rules, not whether an operator accepts a turn.

## Not in this work

- The warnings before a pass ends, and at the fence (their own work; the planner gives the data).
- The route over a whole field (issue #19).
- Fixes to the present method. The three faults found against AgOpenGPS (the landing rule on
  Baetas, the 500 m turn round the bay, the obstacle with nothing said) become tests the planner
  must pass, not PRs to code that is going.

## Settled with the maintainer (2026-12-04)

- **Phase 1 is merged to `develop` step by step.** Its code is new files that nothing in the app
  calls, so no behaviour changes, each step is reviewed small, and CI holds it.
- **The longest turn is the operator's setting, Max Turn Length**, not a number in the code:
  whatever is picked is wrong for some of the users. In Phase 1 it is one of the planner's options
  (1.1) and the search holds to it (1.5); a turn refused for it says so, with the length it would
  have needed. In Phase 2 it becomes a U-turn setting (config, wire, the settings page, `en.json`).
- **Pivots** are decided in 1.3, from what the present method does for them.

## Open

- **What Max Turn Length counts, and its default.** The spike's limit was the plain turn (half
  circle and the passes crossed) plus 225 m, because a fixed 250 m lost 2 to 3.5 % of the ground:
  with a 21 m tool skipping 10 passes the plain turn alone is over 230 m. Two ways: the whole
  turn in metres (what the operator reads on the map, but a low value refuses every turn of a wide
  tool at a high skip), or the detour allowed beyond the plain turn (never refuses a plain turn,
  harder to explain). Proposed: the whole turn in metres, the refusal naming the setting, and the
  default taken from the spike's turn lengths in 1.1.
