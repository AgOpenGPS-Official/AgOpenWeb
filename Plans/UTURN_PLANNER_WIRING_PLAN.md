# The U-turn planner's wiring: asked by stretch, at the landing, with one stated drive

**Status:** agreed with the maintainer 2026-12-08 (the points settled are at the end). No code yet. It changes Phase 2 of
[UTURN_PLANNER_BUILD_PLAN.md](UTURN_PLANNER_BUILD_PLAN.md) (2.3 and 2.6); the planner of Phase 1 stays.

## Why

The planner is sound. On the same 1,384 walks (2026-12-07, one case in four of the corpus with a 36 m
rig added) it leaves the present method far behind on every rig: 23 m of ground redriven against
948 km on the 3 m rig, 7 moves by hand with nothing said against 16,208.

The wiring is not. Since 2.3b every round of walks has found faults, each fixed where it showed
(G25, G33, Quinta Torta, Tapada, J5 are named in the code's comments), and the next round found more.
Read together they have three causes, all in how the app asks the planner and keeps what it was told:

1. **A turn is asked from where the tractor is, late.** The turn at the end of a stretch belongs to
   the field, but `TurnRequest` carries the tractor's pose, and the search starts its steps 2 m
   ahead of it (`TurnSearch.Find`), so the answer changes with the tractor's position to within a
   step. The app asks only when the turn before has completed (6 to 7 m past its landing), one
   candidate a fix. From this: the 621 fields that part from the plain walk "where the app asked
   from", the 81 turns lost because the turn had to leave before the app could ask, the 23 searches
   found from 0, 5 and 10 m and not from 1 or 6, the manual turn's answer with under a second, and at
   18 km/h a turn answered too late to drive (traced below).
   2.1 of the build plan says "questions are asked ahead while a pass is driven". That was not built.
2. **The drive has no stated state.** `TickPlanned` is eight separate tests, each working the
   situation out again from flags (`_plannedEnd`, `Settled`, `Accepted`, `_pastSeen`,
   `_noStretchSeen`, `_plannerTurn`, `_manualQuestion`, and `TurnPath` and `IsExecuting`, which other
   code writes too). "Told once" is kept three ways and reset a fourth. A situation nobody wrote a
   test for is a move by hand with nothing said.
3. **It is a part of the present state machine.** It shares `CompleteTurn` (with a planner branch
   inside the present method's), `AimTurnAt`, the working state and the sound flags. The spike's
   lesson was "no helper answers from two sources".

And one of method: 2.6 held the app's walk against the plain walk step by step. One step's
difference changes every step after it, so most of the 415 open fields were closed by teaching
`WalkComparison` another explanation. Cause 1 is in it as "the one difference the walks are built
to have".

## 1. Asked by stretch

**The question.** `TurnRequest(From, Way, To, LandWay, NotBefore)`: a turn from the end of one stretch
onto another, leaving the pass no earlier than `NotBefore` metres along it. No pose.

**The search starts from the stretch's end**, not from the tractor: the places the turn may leave the
pass are the end, a step before it, two steps before it, back to `NotBefore` (or 80 m, as now). So
the same end has the same places whoever asks and from where.

**What follows.** An answer for `NotBefore = a` is also the answer for any later `b` while the turn it
gives leaves at or after `b`: the search already chose the best place to leave, and it is still
there. So an answer does not go stale as the tractor drives. It is asked again only when the tractor
is put on the stretch past where the turn leaves (AutoSteer engaged late), with `NotBefore` ahead of
the tractor by what it drives in the answer time allowed (below).

The plain walk asks the same question (from where it landed or was put), so the two walks ask alike
and the "asked elsewhere" explanation goes from `WalkComparison`: a field that still parts there is open.

**The manual turn** is from where the tractor is by its nature, and stays so. It leaves the pass ahead
of the tractor by what the tractor drives in the answer time allowed, not by a fixed 2 m (the open
point of 2.3c).

**The answer time allowed** is one number for the hardware we support, from the Pi's measurements,
and the search's budget is what fits in it (the budget is step 4's; today a turn takes up to 0.9 s on
the Pi and a refusal 2.1 s). Distances that depend on it are speed times it, never metres in the code.

## 2. Asked at the landing, and a turn that ends where it lands

**An end** is a stretch and the way it is driven. For an end the link keeps:
- the candidates (`Next`: a lookup; made again when what is worked, the mode or the side changes);
- for each candidate its question and answer. An answer is a fact of the field: it holds for the
  planner's generation, whatever is worked. Only the candidates' order depends on the drive;
- the end's outcome, read from those: the first candidate in order with a turn, once every one
  before it is refused; no turn, with the reason, once all are; else still asking.

All of an end's candidates are put to the worker at once, in order (today: one a fix, each waiting
for the one before). When one has a turn the later ones are called off.

**One end is kept: the one ahead of the tractor** (the maintainer, 2026-12-08). It is asked when the
tractor comes onto the stretch: as the turn before completes, or when AutoSteer is engaged on it.
Nothing is asked of the end a turn leads to while that turn is still driven. (This is not the
spike's looking two or three turns ahead to choose a turn, which gained nothing: the turn chosen
would be the same either way; the question here is only when its search begins.)

**A turn completes where it lands** (the maintainer, 2026-12-08: the turn connects to the next pass,
and the pass is followed). Today the path goes on 10 m along the new pass and the turn completes
4 m before that ends, because the way the new pass is driven is read from the tractor's heading on
the next fix, and the follower cuts the last bend. The drive knows the way: it is the turn's
(`Onto.Way`). The way is taken from the turn until the tractor is aligned with its pass, and the
lead-out goes. So the end is asked from the landing itself, where today it is asked 6 to 7 m on.
The test that brought the lead-out in (the new pass driven the wrong way) stays and must pass.

**What is measured, to know whether one end is enough.** A turn that must leave its pass within a
few metres of the landing has, at 18 km/h, 5 m a second to be answered in. The walks count each end
whose answer came after the tractor passed where the turn left, at 9 and 18 km/h with the Pi's
search time. If there are such ends, the remedy is to begin the search of the end a turn leads to
when that turn is taken (its landing is known then); it changes when a search begins and nothing
else here.

## 3. One stated drive

A new class, `PlannedDrive` (`Services/YouTurn`, the GPS cycle's worker, its state its own), in
place of `YouTurnStateMachine.Planned.cs`. `UTurnStep` runs it or the present state machine, never
both. The present state machine goes back to what it was before 2.3 (no `_plannerTurn`), and is
removed whole in 2.7.

**Each fix the drive is in exactly one of these**, worked out from this fix's inputs (the planner,
the place on the pass, the way, AutoSteer, the ends kept) and the state before:

| State | With |
|---|---|
| Off | no track to turn on (contour, a recorded path), or the U-turn switched off or without a turn line, and no turn of the button's |
| No planner | being made, or why none could be |
| By hand | AutoSteer off |
| Driving in | before a pass's first stretch, the pass in the field to it |
| On a stretch | its end: asking / a turn / no turn and why / the field is done |
| Past the end | what ended the stretch: fence, obstacle, end of the line; or a gap the pass leaves the field in |
| On no stretch | a pass with none |
| Turning | the turn, and how far along it |
| Manual turn asked | the side |

**What the operator is told belongs to the state.** Every state has its message or has none on
purpose (a turn ahead; driving in; turning). The message is said when the state, its end or its
reason is another than the one last said, and "last said" is forgotten when AutoSteer goes off. That
is the whole of "told once", and "every end the tractor drives to on AutoSteer is told" is a test
over the table, not a search for the case missed. `Settled`, `_pastSeen`, `_noStretchSeen`,
`AutoSteerOff` and the sound flags go.

**What others write becomes what the drive is told**: the operator's arrow, the skip changed, the
U-turn switched off, the track changed, a manual turn pressed. Today some of these are found out
afterwards (a turn "accepted" whose path is gone).

**What others read is written once a fix, at its end**, from the state: the turn's path, triggered
and executing, the side, the next track drawn, the distances for the display. The drive never reads
them back. On completion it sets the pass and the way.

**The pass number** stays the guidance's while the operator drives (it takes the nearest pass); on
AutoSteer only a completed turn and a lateral move change it, as I read `GuidanceStep`. The drive
reads it each fix and keeps no copy.

## The three faults of 18 km/h, traced (2026-12-08)

Each case walked again alone at 18 km/h with the Pi's search time, every event told.

| Fault | What happened | Belongs to |
|---|---|---|
| AutoSteer off "past end of curve", nothing said (G33 neck, 3 m, hard, alt1) | Not a late turn. The walk's operator put the tractor on pass -68 at the curve's tip, where the planner has 8 m of pass; the guidance found the tractor past the end of its curve on the next fix and took AutoSteer off. The app tells the operator that (a toast with the reason, `FailureReported`); the walk counts only what the planner told, and with slower answers the planner had said nothing yet. All three runs have 16 such disengages; only the count "with nothing said" moved (1, 6, 8) | The walk's measure; and cause 3: the planner and the guidance do not agree where a curve's pass ends |
| A turn not done in a kilometre (Tapada, 3 m, hard, snake) | A turn completed; three candidates were asked and refused, one a fix or two apart; the fourth was answered 9 fixes (4.5 m) after the landing with a turn leaving the pass at once, triggered the same fix 1 m from its start, and never driven to its end | Cause 1: asked late, one candidate at a time, from the tractor |
| 342 m redriven (Tapada, 3 m, soft, alt1) | A turn landed on pass -12's short second stretch, not yet worked. The lead-out carried the tractor through it; when the turn completed the app located the tractor on the next stretch of the pass, long and worked, planned that stretch's end, found no turn, and told the operator to take over at its end, 340 m on over worked ground | The lead-out, and cause 2: the stretch is found again from the position where the turn already says it |

So cause 1 is not behind the curve-end disengages, as this plan first supposed. Two of the three are
what sections 2 and 3 remove. The first leaves a question of its own: **where a curve's pass ends,
asked of two places** (the planner's table and the guidance's curve), to be settled so that the drive
has a state for it ("on a pass past the end of its line") and one answer. And the walk is to count a
move by hand as told when the app told the operator anything, the disengage reason included.

## The order of the work

Each its own change, a failing test first where behaviour changes. Walks on spot, suites on runner.

1. **Trace the three faults of 18 km/h** to their cause. Done (above): one was not cause 1.
2. **`PlannedDrive`, asking as today.** A restructure with no change meant. Proof: the 1,384 walks at
   9 and 18 km/h take the same steps and make the same turns as runs B and C; any difference in what
   is told is listed and judged. `PlannedTurnTests` and the manual turn's tests pass unchanged.
   Built 2026-12-08 (below).
3. **Asked by stretch** (the planner's change): the search from the stretch's end, `NotBefore`.
   Failing first: the Tapada turn found from 0, 5 and 10 m and not from 1 or 6 is the same turn from
   each. The judge over the whole corpus again, since every turn may move by under a step.
4. **A turn completes where it lands; the end asked there, every candidate at once.** Failing first:
   Couto Ribeira 12 m normal (the turn must leave by 8 m, the app asked at 7.2 m). Then the count of
   answers that came too late, at 9 and 18 km/h.
5. **The values** (the build plan's steps 2 and 3 of this week): the landing room from the rig, the
   answer time allowed and the budget that fits it on the Pi.
6. **"No turn fits"**, a third of the moves by hand on every rig, and the 36 m rig's 60 % of ends by
   hand (the present method: 54 %). Looked at after 4, which changes those numbers.

## Step 2 as built (2026-12-08)

`Services/YouTurn/PlannedDrive.cs` in place of `YouTurnStateMachine.Planned.cs`. `UTurnStep` runs the drive
when the planner is on and there is a field and a track to plan in, else the present state machine; a turn
the present method started (the button with nothing to plan in) stays the present method's to its end. The
state machine has no planner branch left (`_plannerTurn`, `_plannedEnd`, the planner's part of
`CompleteTurn`); the drive calls only its pure helpers (`IsOnPath`, `IsPastStart`, `IsHeadingAlong`,
`LocalCurveHeading`, `DiscardPlannedTurn`). The drive logs to the cycle's log.

- **The state** is `PlannedDrive.State` and `End`, set each fix (`PlannedDriveStateTests`).
- **Kept from fix to fix:** the end ahead (asking, a turn, no turn, the field done), the turn planned or
  driven, a manual turn asked, the side, the turns made, and the place last told of. Nothing else.
- **Told once** is two rules: an end is told when its outcome is set (and dropped, so told again, when
  AutoSteer goes off); a place is told when it is another than the place before (forgotten on a stretch
  and when AutoSteer goes off). `Settled`, `Accepted`, `_pastSeen`, `_noStretchSeen`, `AutoSteerOff`, and the
  sound flags are gone.
- **What others change** is told to the drive by `UTurnStep`: `TurnDropped` (clear, discard, the skip
  changed), `SwitchedOff`, `Forget`, `CompleteFromGuidance`. The check that found a turn "accepted" whose
  path was gone is gone.
- **What others read** is written from the drive's turn at the end of each call (`Publish`).

Kept as it was, on purpose, for the steps after: asked from the tractor's pose, one candidate a fix; the
lead-out; the stretch found again from the position after a turn; a turn planned from a stretch the
tractor was then moved off stays planned until the tractor passes its start.

Differences meant (none seen in the walks):
- One effects object a fix: with the button pressed, what the fix's drive did is no longer thrown away
  (a turn completed in the fix of a refused press lost its completion).
- A status line ("YouTurn triggered!", "Following path") no longer replaces what the operator is told in
  the same fix.
- The place told of is one memory, not two: past an end, then on a pass with no stretch, then past that
  same end again without AutoSteer going off is told again.

Found and left for its own change: a planner turn the guidance completes (it ran off the path's end before
the drive's check) is not told to the worked stretches (`TurnDriven`), as before.

Proof, on the tree as built: the three traced cases, event for event; the sample at 9 and at 18 km/h with
the Pi's search time against runs B and C, the same on all 1,384 cases at both speeds (every column of the
walks but the timings; 67,138 and 67,076 turns, 9,625 and 9,696 moves by hand, 7,984 and 7,985 notices,
line for line). The Services suite (2,946 passed) and the hot-path budgets (29) pass.

## Step 3 as built (2026-12-08)

`TurnRequest(From, Way, To, LandWay, NotBefore)`: no pose. `TurnPlanner.Turn` searches the end's own turn
first, with no regard to the tractor (`TurnSearch.Find` with no `notBefore`), and that is the answer while it
leaves the pass at or after `NotBefore`. Only when the tractor is already past where it leaves is a second
search made, for a turn that leaves no earlier than `NotBefore`. With no turn of the end there is none.

The search (`TurnSearch`):
- The places a turn may leave the pass are counted back from the stretch's end in steps (the end, 1.5 m
  before it, 3 m), as far back as 80 m or the stretch's beginning: the end's, not the tractor's.
- They are looked at from the end back, each priced with the pass it leaves unworked, so a place further
  back is looked at only when a shorter turn could still make that good.
- A place on the pass is come to once and is not a pose "seen before" (a first place under a cell from the
  next one ended the search after one pose).

Tried and not kept: one search over the end's places at or after the tractor. It costs what the search cost
before, but the turn is not the same from each place (found from some, "not found in the time allowed" from
others): how many places lie behind changes the count of poses, and the search's stops go by that count.

The drive asks with `NotBefore` 2 m ahead of the tractor (`TurnSearch.AheadOfTractor`; a time in step 5).
The manual turn is still asked from the tractor's pose.

Failing first: `The_turn_at_an_end_is_the_same_from_wherever_before_it_the_tractor_is` (Quinta Torta, pass -5
onto pass -2: a turn from 0, 0.5, 2, 2.5 and 4 m onto the stretch, "not found in the time allowed" from 1,
1.5, 3, 3.5 and 6.5 m; G03 neck: three turns in turn).

The sample against runs B and C (1,384 cases, the Pi's search time):

| | 9 km/h before | after | 18 km/h before | after |
|---|---|---|---|---|
| Turns | 67,137 | 67,112 | 67,075 | 67,019 |
| Moves by hand | 9,624 | 9,650 | 9,695 | 9,753 |
| told "no turn fits" | 3,248 | 3,147 | 2,886 | 2,720 |
| told "not found in the time allowed" | 810 | 928 | 781 | 741 |
| told "past the end of this pass" | 420 | 493 | 979 | 1,303 |
| Moves with nothing said | 7 | 7 | 10 | 11 |
| Stretches never driven | 1,240 | 1,261 | 1,092 | 990 |

Fewer ends have no turn; more are told late. Traced (Tapada da Casa, 1 Principal, 3 m, hard, snake, at
18 km/h): on a stretch of 20 m entered by a turn, with six to eight stretches to ask, the search from the
tractor grew cheaper as the tractor neared the end (two fixes a refusal at the last), and the end's search
does not (up to eight fixes each): the same end with no turn is told "past the end" where it was told "not
found in the time allowed". This is the time of the asking, steps 4 and 5: all the stretches asked at the
landing, and the time an answer may take.

## Step 4 as built (2026-12-08)

**A turn completes where it lands.** The path is the planner's, with no lead-out. It completes with under
4 m of it left (the follower's look-ahead is on the new pass by then), or when the guidance runs off its
end. From then the drive keeps the landing (`PlannedDrive.Landed`: the stretch, the way, where): the way
the pass is driven and the stretch the tractor is on are the turn's, not read from the heading and the
position, until the tractor is on that stretch and aligned with it, or past its end, or AutoSteer goes
off, or the pass changes. A turn the guidance completes is told to the stretches worked too (found in
step 2, and now the usual way at speed).

**The end is asked as the turn completes**, on that fix, for the stretch landed on, with no turn leaving
before the landing. Every candidate is put to the worker at once, in order (`UTurnPlannerLink` holds
several questions); the first in order with a turn is taken once those before it are refused, and the
later ones are called off.

**The walk.** Its model of the worker (`TurnPlannerService.FixesToAnswer`) is one worker: questions
answered in the order asked, each search begun when the one before is done, one called off before its
turn costing nothing. The walk takes the landing's stretch and way from the drive, as the app has them
(it read them from the heading, mid-bend now), and what is told on the fix a turn completes is told of
the end ahead.

Failing first: `The_end_a_turn_leads_to_is_asked_as_the_turn_completes` (Olival; Couto Ribeira 2 Norte,
12 m, normal) and `Every_candidate_of_an_end_is_asked_at_once`. The pass of Couto Ribeira that the figures
of section "The order of the work" came from (asked at 7.2 m, to leave by 8 m) was not found again; the
test is of the rule, on that field.

The sample against step 3 (1,384 cases, the Pi's search time):

| | 9 km/h step 3 | step 4 | 18 km/h step 3 | step 4 |
|---|---|---|---|---|
| Turns | 67,112 | 67,271 | 67,019 | 67,227 |
| Moves by hand | 9,650 | 9,490 | 9,753 | 9,541 |
| told "past the end of this pass" | 493 | 304 | 1,303 | 711 |
| told "too near the end of the pass" | 248 | 285 | 234 | 272 |
| told "not found in the time allowed" | 928 | 826 | 741 | 759 |
| Moves with nothing said | 7 | 7 | 11 | 16 |
| Stretches never driven | 1,261 | 721 | 990 | 570 |
| Ground worked, m | 10,391,519 | 11,031,629 | 10,398,365 | 11,035,525 |
| Turns onto worked ground | 6 | 5 | 8 | 12 |
| Redriven, m | 40 | 105 | 90 | 170 |

Answers that came too late ("past the end" and "too near the end" together): 741 to 589 at 9 km/h,
1,537 to 983 at 18 km/h. One end is not yet enough at 18 km/h; the remedy of section 2 (the
search of the end a turn leads to begun when that turn is taken) stays open, with step 5's answer time.

Open, at 18 km/h only: six more cases drove out of the field on AutoSteer just after a turn, all at a
hard fence with a 3 m or 6 m rig (I03 slant twice, G20 endbay, Baetas twice, G19 tip). Traced on G19: the
guidance ran off the end of the path with the tractor still heading out, 100 fixes (the path's length)
after the turn began: at 18 km/h the walk's tractor does not hold a 6 m radius and runs wide of the path.
Supposed, not shown: it ran as wide before, and was not counted while the turn was "being driven" to the
end of the lead-out, 10 m further on. To be settled with the speed a turn is driven at.

## How it is judged

By what the field comes to, on the same sample at 9 and 18 km/h with the Pi's search time, against
the runs of 2026-12-07: moves by hand, moves with nothing said (to be none), turns that break a rule
(none), ground redriven, stretches never driven, and no answer late. The step-by-step comparison with
the plain walk stays as the tool that finds where two walks part; it is no longer the measure, and
it gets no new explanations.

## Settled with the maintainer (2026-12-08)

- **No lead-out.** A turn connects to the next pass and the pass is followed; the turn completes
  where it lands, the way taken from the turn.
- **The restructure first** (step 2, proven by unchanged walks), the changes of behaviour after it.
- **Answers by time**: an answer time allowed, and distances that are speed times it, never metres
  in the code. Its value is set from the Pi's figures in step 5.
- **No end kept ahead.** Only the end ahead of the tractor is asked. Whether that is enough at speed
  is measured (section 2), and the search of the next end begun earlier only if it is not.
