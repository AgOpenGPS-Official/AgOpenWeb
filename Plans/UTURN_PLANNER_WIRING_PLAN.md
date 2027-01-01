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

(Since step 5 the answers are mostly there before they are asked: "The table of turns", below. What follows
is when an end is asked, which stands.)

**One end is kept: the one ahead of the tractor** (the maintainer, 2026-12-08). It is asked when the
tractor comes onto the stretch: as the turn before completes, or when AutoSteer is engaged on it.
Since step 5 the end a turn leads to is also searched while that turn is driven, and the answers
kept for the asking at the landing ("The table of turns"). (This is not the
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
| By hand | AutoSteer off; with the U-turn switch on the turn at the end ahead is shown, not taken (#702) |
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

At 18 km/h six more cases drove out of the field on AutoSteer just after a turn, all at a hard fence with
a 3 m or 6 m rig (I03 slant twice, G20 endbay, Baetas twice, G19 tip): the follower, traced and put right
in step 5.

## Step 5 as built (2026-12-08)

Four changes, each with its test.

**The follower follows a path in its order.** The six cases of step 4 that drove out of the field at
18 km/h (seven moves) were not a tractor running wide. The planner's turn at the tip of G19 (6 m rig,
6 m radius) goes left round a loop and comes back over its own first metres; the follower
(`YouTurnGuidanceService`) took the nearest point of the whole path each fix, so where the way back
crosses the way in it steered at the way in, went to full lock, then straight on until it was 4 m
off the path, which the guidance reads as the turn done. Now the cycle keeps how far along the path
the tractor has come (`GuidanceStep`, `YouTurnGuidanceInput.Progress`) and the follower looks for it
only round there: from 10 m of path behind (a tractor backed up in a turn) to 10 m past the nearest
point found. A caller that keeps nothing (`Progress` negative) searches the whole path as before. It
is the follower of both methods. Failing first: `A_turn_that_crosses_itself_is_followed_in_its_order`
(G19's own turn, pure pursuit and Stanley).

**The answer time allowed is half a second** (`SearchOptions.AnswerTime`), from the Pi's 825 searches:
half take under 30 ms, 99 in 100 under 0.32 s, at 40 / 71 / 107 µs a pose (median, 90th, 99th centile).
The budget is what the Pi searches in it at the 99th centile's rate (`PiPosesPerSecond` 10,000): 5,000
poses, as before, now derived. How far ahead of the tractor a turn may first leave its pass is what the
tractor drives in it at its speed now (`SearchOptions.DrivenInAnswerTime`: 1.25 m at 9 km/h, 2.5 m at
18 km/h) in place of `TurnSearch.AheadOfTractor`'s 2 m; a manual turn is asked with that distance
(`ManualTurnRequest.Ahead`). A whole second was walked first: at 18 km/h a turn asked at a landing
could not leave within 5 m of the tractor, "too near the end of the pass" went from 272 to 628 and
159 turns became moves by hand, for the one search in a hundred that takes longer than half a second.
Four searches of the 825 were slower than 200 µs a pose, all among Quinta Torta's obstacles with the
21 m rig (a turn 0.9 s, a refusal 2.1 s): those answers come late and are asked again, as now.

**The landing room is the operator's Extension** (the maintainer, 2026-12-08: a 2 m implement on a
small tractor needs less than a 15 m sprayer on a large one, and 20 m may be right for neither). The
U-turn settings already have it: Extension (`UTurnExtension`, 3 to 50 m, installed at 20 m, saved with
the tool), the present method's leg out of the turn along the new pass. `PlannerInputsFromApp` gives it
to the planner as `TurnSettings.LandingRoom`, and what may be left of a worked stretch
(`WorkedStretches.LeftOver`) reads it from the planner. The planner is made again when it changes, as
for any setting. Test: `The_landing_room_is_the_operators_Extension`. The corpus keeps 20 m, so the
walks below are not changed by it.

What it should be set to, measured on the walk (G19, how far after a turn completes the tractor is
within 0.1 m and 2 degrees of its pass): 13 to 14 m at 9 km/h and 19 to 20 m at 18 km/h, the same for
a 6 m radius and an 8 m radius. Less the 4 m of path left when a turn completes, that is some 10 m
and 16 m past the landing: about two of the follower's look-aheads (5 m and 7 m at those speeds). So
it goes with the speed worked at and the look-ahead more than with the turn radius; a trailed tool
adds its own length to come into line (the corpus has none). The corpus walked with shorter
rooms is below.

The sample against step 4 (1,384 cases, the Pi's search time):

| | 9 km/h step 4 | step 5 | 18 km/h step 4 | step 5 |
|---|---|---|---|---|
| Turns | 67,271 | 67,302 | 67,227 | 67,212 |
| Moves by hand | 9,490 | 9,459 | 9,541 | 9,549 |
| drove out of the field on AutoSteer | 0 | 0 | 7 | 0 |
| told "past the end of this pass" | 304 | 298 | 711 | 710 |
| told "too near the end of the pass" | 285 | 195 | 272 | 301 |
| told "not found in the time allowed" | 826 | 832 | 759 | 758 |
| Moves with nothing said | 7 | 7 | 16 | 9 |
| Stretches never driven | 721 | 750 | 570 | 554 |
| Ground worked, m | 11,031,629 | 11,030,954 | 11,035,525 | 11,035,100 |
| Turns onto worked ground | 5 | 5 | 12 | 5 |
| Redriven, m | 105 | 105 | 170 | 166 |

The follower's change alone, walked apart: 9 km/h the same as step 4 in every count; 18 km/h the
seven drive-outs gone, nothing said 16 to 9, turns onto worked ground 12 to 5, the rest the same.

Answers that came too late: 589 to 493 at 9 km/h, 983 to 1,011 at 18 km/h. The answer time does not
remove them at 18 km/h: the remedy of section 2 (the search of the end a turn leads to begun when
that turn is taken) is still open.

**The landing room walked** (the corpus given a room of 6, 10, 14 and 20 m, the app and the judge alike;
price 1 below is the planner as it was):

| | 9 km/h 6 m | 10 m | 14 m | 20 m | 18 km/h 6 m | 10 m | 14 m | 20 m |
|---|---|---|---|---|---|---|---|---|
| Turns | 69,957 | 69,204 | 68,565 | 67,302 | 69,805 | 69,115 | 68,423 | 67,212 |
| Moves by hand | 6,800 | 7,556 | 8,198 | 9,459 | 6,952 | 7,645 | 8,340 | 9,549 |
| Stretches never driven | 1,718 | 1,230 | 995 | 751 | 1,362 | 958 | 763 | 554 |
| Pass driven, km | 10,994 | 11,003 | 11,009 | 11,031 | 11,000 | 11,006 | 11,015 | 11,035 |
| Turns that break a rule | 15 | 19 | 18 | 14 | 52 | 39 | 39 | 36 |

Every break is a turn that starts off its pass; no turn abandoned, none out of the field at a hard
fence. How straight the tractor is when the next turn begins goes with the distance since it landed,
not with the room: within 0.02 m and 1 degree from 15 m at 9 km/h and from 20 m at 18 km/h (about
10 m and 2 s of travel); within 10 m of the landing typically 0.2 to 0.5 m and 2 to 15 degrees off.
The walk's tractor steers at once and its tools are mounted: a real rig needs more.

**A turn made early beyond half its stretch costs 3 m of turn a metre** (`SearchOptions.EarlyTurnCost`;
the maintainer, 2026-12-08). The shorter room drove less pass, not more: the search priced a metre of
pass left unworked (leaving a stretch before its end, landing in from where the next is entered) as a
metre of turn. On Baetas (3 m rig, 20 m stretches side by side between an obstacle and the fence) it
left each stretch 2 m in and landed 12 m into the next with a 38 m turn, where a 75 m turn works both
to within 6 m of their ends: 30 m of the two unworked against 12, along the whole row. The loss was on
the narrow rigs (never driven at 6 m against 20 m of room: 963 and 399 for the 3 m rig, 17 and 12 for
the 36 m). A turn that leaves early because none fits later (the 36 m rig in a tip) is not changed.

**A bend beyond the plain turn's costs 3 m of turn a metre** (by the angle since: the note after this one) (`SearchOptions.ExcessTurnCost`; the
maintainer, 2026-12-10, from a drive on a Pi 4: an 8 m tool at radius 8 beside the side bay of the test
field). Where the plain turn did not fit at the end of the pass the search worked more of the pass and
turned the tractor further: onto the pass beside, 290 degrees one way, 3 m straight and 110 back (400
degrees, the loop of a plain turn there turning 346); onto the other side 444. No driver makes such a
turn: they make the half circle or the loop, earlier on the pass. Turning is now counted since the
pass was left, either way alike, and what goes beyond the plain turn's between the two passes
(`TurnSearch.PlainTurnTurning`) costs as the body of the field does. Those two turns are now the loop
begun 27 m and 15 m before the end (42 m and 48 m of turn against 59 m and 62 m). On one end in twenty
of the corpus (16,929 turns asked alone): turns turning more than 90 degrees beyond the plain turn
1,565 to 153, more than 30 degrees 3,331 to 369; turns found 16,929 to 16,933; the pass left unworked
a turn at the mean 0.9 m more (3 m rig), 2.2 m (6 m), 4.8 m (12 m), 0.5 m (21 m), none (36 m). Not
walked as whole fields with the pipeline.

**The turning beyond the plain turn's is counted by the angle: 40 m a radian** (the maintainer,
2026-12-10, the same field that evening with the radius at 6 m). In the far bay, where the fence slants
across the ends, the turn onto the next pass left 3 m before the end, bent 91 degrees towards the next
pass, went 7 m along the fence and came 271 round the other way (362 degrees, 46 m; the loop turns 314
in 33 m): "not acceptable, it would toss the operator around left and right too much". At 3 m a metre
of bend the same angle cost less at a smaller radius (5 m of bend here, 7.5 m at a radius of 8), and
the bay's turns changed to the loop one by one between 3.5 and 4.5. The cost is now metres a radian,
whatever the radius (0.7 m a degree). The loop begins 8 to 10 m before the end and lands about 25 m in
from the end of the next pass, which the other turn worked: the price of the shape, taken knowingly.
Where a stretch is too short for the loop to begin earlier (pass -3 of that field, 11 m) the turn still
turned further (the note after this one).

**The work goes on to the side of the last turn driven** (the maintainer's drive of 2026-12-11 on G04 sidebay,
8 m at a radius of 6, and their choice of rule). The side the work goes was the first turn's or the operator's
arrow and nothing else changed it, and the normal order offers every unworked pass on that side, nearest first,
before any on the other. The drive began to the lower passes, reached the edge at pass -19 and turned back to
pass 0 (164 m). Still held to the lower side: after passes 0 to 3 it took a 108 m turn into the bay (pass 2's
second stretch) with pass 4 unworked 10 m away; worked the bay down to pass -2 and up to pass 5; left it for
pass 4 (54 m) with pass 6's stretch beside it; and came back from pass 7 for that one. No turn was refused in any
of it. Now each turn driven that goes to another pass sets the side (`PlannedDrive.SideFollows`, the normal order
only: the alternate and the snake go back and forth by their pattern; the operator's arrow and a manual turn set
it as before). On that field: from pass 0 up to pass 24, then the bay in one visit, pass 6 down to -2. What is
left behind on the first side waits until the side the work has turned to is done, and costs one long turn back.
`PlainWalk` does the same. Tests: `The_work_goes_on_to_the_side_of_the_last_turn_driven` (the drive),
`A_bay_is_worked_in_one_visit_once_the_work_has_turned_back` (the order on that field).
The settings sweep against the one before (2,307 cases, 46,140 walks): no turn breaks a rule; turns made
2,283,365 to 2,285,166 (+1,801, +0.08 %), by hand 280,235 to 278,434 (-1,801, -0.64 %; 10.93 to 10.86 of 100 pass
ends); turn driven +60 km (+0.07 %), pass driven -33 km (-0.01 %); turns refused on the way 1,337,984 to
1,281,623 (-4.21 %). The sweep's walk already changed side after a move by hand with nothing left on its side,
so this is mostly the turn back at the edge.

**A turn no driver makes is no turn** (the maintainer, 2026-12-11, of that pass -3, which swung 103 degrees
one way and came 283 round the other: "This should be considered a fail and be a handback. Making long turns
in one direction and then back the other way is very uncomfortable for a human operator. Most tractors don't
have seats or seatbelts that lend themselves to high G maneuvers"; and of the turns that curl: "not realistic.
I don't know anyone who does them when driving by hand. Turns that cross over themselves. If it gets that
tight folks usually change to skip passes"). Two rules of every turn, beside the cost (`TurnSearch`,
`NoDriversTurn`):
- **No curl.** The turn does not cross the pass it left within twice the radius behind where it left it, the
  pass it lands on within twice the radius on from the landing, or itself. Every bad turn of that bay
  crossed one of the two passes; the loop never does. Further back a turn may cross the pass it left: Olival's
  pass 3 onto 4, a half circle and 87 m back to a pass that begins far behind, is a turn.
- **No swing.** A turn takes the tractor from its heading to the opposite one, by the left or by the right.
  Its heading stays between the two, and beyond each by no more than the plain turn swings out (34 degrees
  for passes 8 m apart at a radius of 6, nothing for a half circle) and `SearchOptions.MostSwingOut` more
  (30 degrees, ours: the papers on headland turns limit the steering rate and the speed for the machine's
  sake and give no figure for the operator). Counted on the heading, not bend by bend: a limit on each bend
  was met by a turn of 57 and 61 degrees with a wiggle between them and 313 back, and small bends either way
  along a fence leave the heading where it was. A pose that swings further is not searched from.
A turn onto a pass driven the same way has no plain turn, and only the curl is asked of it. When only such
turns fit the operator is told (`RefusalReason.NoTurnADriverMakes`: "The only turn onto the next pass here
swings far out and back or loops over the pass. Skipping passes gives room to turn."); a search that runs out
of its budget first says that, as before. On that pass -3 one way now gets 53 degrees out, 19 m straight and
233 round; the other way is handed back (a search of 200,000 poses finds 108 m along the fence). Turns that
were made and are not: the Baetas 20 m stretches between an obstacle and the fence (the turn that worked
them came round over its own pass; 2 m of the stretch is worked, or it is handed back), and a turn asked
with 10 m of pass left onto a pass 4 m away at a radius of 4 (it crossed itself).
What it costs, the settings sweep against the one before (2,307 cases, 46,140 walks, 2,563,600 pass ends): no
turn breaks a rule; turns made 2,293,658 to 2,283,365 (-10,293, -0.45 %), each a move by hand more (269,942 to
280,235, +3.81 %): by hand 10.53 to 10.93 of 100 pass ends. Pass driven -4,608 km (-1.26 %), turn driven
-2,406 km (-2.64 %). At the settings as installed the generated fields go from 5.71 to 5.86 of 100 by hand,
the farm fields (small, with obstacles and short stretches) from 32.65 to 33.89: one more in a 300-pass day
on the first, about four on the second, where a driver skips passes and the walk does not. A search that
finds only such turns runs to its budget: the sweep took 48 minutes for 42. `SearchOptions.Curls` lets a
search curl again, for the tests that show something else on such a turn.

**A turn found is straightened** (the maintainer's drive of 2026-12-11 on the same field: "The turn to reach the
other bay has a strange wave in it on one but straight on the other leg"). The search goes by steps of 1.5 m,
each straight or at the tightest bend, so it holds a heading that is not one of its own only by bending left
and right in turn: 34 m along a fence came out as eight bends of 14 degrees. The curve onto the pass is made
whole and was straight. The steps are the way through, not the line to drive: when the search is done, between
two places on the turn the direct curve replaces what is there wherever the rig fits on it and it costs no more
and turns no further (`TurnSearch`, `Straighten`; from each place the furthest is tried first, then half as
far; up to three times over, so that a bend left where the steps met the curve onto the pass goes too). The
line straightened is asked the fit of the rig, the landing and the two rules above again, and is not used if it
fails one. That turn: right 49 degrees, 23 m straight, left 74 round the corner, 143 m straight and onto the
pass; it changes hand twice, where it did six times, and turns 328 degrees for 446. Test:
`A_turn_that_goes_along_a_fence_goes_straight_along_it`.
A direct curve may begin with a straight run along the pass (a loop begun early came out as a bend of 14 degrees,
a straight, 32 back and 274 round; straightened it is 8 m along the pass and the loop). That run is the pass:
the turn leaves it where the run ends, begins there, and its length is counted from there (on the pass as
`JoinsBefore` has it: 0.3 m and 3 degrees). Without that, 31 of 16,381 turns of the corpus said a length more
than 5 m over what the judge measures (1 before, the same turn, at its landing end); with it 1 again. Test:
`A_turn_leaves_the_pass_where_its_line_does`. On those 16,381 turns no rule is broken, and they are 605 m
shorter in all (629,013 to 628,408 m, -0.10 %).
The settings sweep against the one before (2,307 cases, 46,140 walks): no turn breaks a rule; turns made
2,283,365 to 2,283,369 (+4), by hand 280,235 to 280,231 (-4, -0.001 %); turn driven 88,637 to 88,376 km (-261 km,
-0.29 %), pass driven 359,742 to 359,833 km (+91 km, +0.03 %); walk faults 6, as before.

**A far turn is found in the time allowed** (the maintainer's drive of 2026-12-11, G04 sidebay with left turns:
the side bay worked to its last pass, the passes left across the field, 330 m round the corner; every search
spent its 5,000 poses, "No turn was found in the time allowed", and the drive ended). The turn is there: with no
budget it is found after 30,000 poses. A search far from its landing orders its poses by the way priced over the
ground, and at its metres it looks at every pose that might yet be part of the cheapest turn. The priced way
beyond 40 m of a landing now counts for 1.25 times its metres (`SearchOptions.FarWayWeight`, `FarWayFrom`): the
turn onto each of the four passes tried is found in 2,300 to 2,900 poses, 325 to 347 m. Nearer than 40 m the way
counts for its metres: weighted all the way, a loop onto the next pass (I13 blob, 3 m passes) came out 39.2 m for
34.7 m with a second change of hand, and all the far poses lose the same from their price, so a far turn is found
after the same poses. A far turn is not the cheapest to the metre: the 206 m turn along the fence is 207 m and
turns 340 degrees for 328. Only a search with no turn after 100 poses has a priced way, so a turn found sooner is
as it was. The sweep (46,140 drives, against develop with the straightened turn and the working side): turns
2,285,172 to 2,288,173 (+3,001, +0.13 %), by hand 278,428 to 275,427 (-3,001, -1.08 %; 10.86 to 10.74 per 100
asked), refusals -31,803 (-2.48 %), turn driven 88,437 to 90,004 km (+1,567 km, +1.77 %), pass driven +33 km
(+0.01 %), no rule broken, the same 6 faults. On G04 sidebay the walk now turns from pass -19 into the bay, and
the bay's last stretch (pass -3) is left to the end: the order of the passes, not looked at here. Test:
`A_turn_the_long_way_round_out_of_a_bay_is_found_in_the_time_allowed`. Not explained: a landing on those passes
driven the other way is not found at 200,000 poses either, with the swing and curl rules off.

**Coverage cleared, nothing is worked** (the maintainer's drive of 2026-12-11: the whole field driven, the
coverage cleared, the simulator put back at the start to drive it again with left turns). `WorkedStretches`
kept every stretch it had seen worked (a worked stretch is not looked at again, and its own driving counts with
no coverage), so the order had no pass to offer and every end said "No U-turn: the next pass in this mode is not
in the field - take over manually at the end of this pass", with the sound, each time AutoSteer went on. The
coverage service counts its clears (`ICoverageMapService.TimesCleared`, `ClearAll` only: not a reload or a
change of the display's resolution); the cycle's link reads the count each fix and has `WorkedStretches` forget
when it changes. Tests: `In_the_cycle_a_field_whose_coverage_is_cleared_is_unworked`,
`Forgotten_nothing_is_worked_and_the_coverage_tells_again`.

**A wide implement is looked at between two poses** (`RigFit.FitsInTurn` with the pose before;
2026-12-10, from a sweep of the corpus over Distance from boundary and Extension: 2,307 cases, 46,140
walks). A path is looked at every half metre, and half a metre of path on a 10 m radius moves the end
of a 36 m boom 1.4 m. In three turns of 2.29 million (Tapada da Casa, the 36 m rig, 1 m from the
boundary) an obstacle's corner between two looks was passed at 0.64 m, the looks either side reading
0.90 m and more. Where a part of the implement has moved more than 0.75 m since the pose before, the
pose must have that much room to spare, or the poses between are looked at too. The same walks give
the same turns; three walks of wide rigs beside a hard fence take a tenth longer (31 s against 28 s).

A flat price was walked first, at 3 and at 10. It works more pass (88 % to 92 % at 3) but by changing
the everyday turn: the plain turn in open ground itself leaves its pass 10 to 20 m before the end
(3 m rig 18 m, 12 m rig 19.5 m, 21 m rig 9 m), and at 3 that turn became one a half longer that leaves
later (five failures of `In_open_ground_the_turn_is_the_plain_turn_found_at_once`; turns within 1.1
times the plain turn from 70 % to 36 %, a quarter more turn driven). At 10, 18 % and more searches
out of time. So the price is not flat: a metre given up costs a metre of turn while half of its stretch
is still worked, and 3 beyond. The plain turn keeps its price, and no turn is paid to give up most of
a stretch. Walked (flat 3 beside it):

| | 9 km/h 6 m, as it was | flat 3 | half | 20 m, as it was | flat 3 | half | 18 km/h 6 m, as it was | flat 3 | half | 20 m, as it was | flat 3 | half |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Turns | 69,957 | 69,905 | 69,967 | 67,302 | 67,213 | 67,311 | 69,805 | 69,801 | 69,830 | 67,212 | 67,089 | 67,221 |
| Moves by hand | 6,800 | 6,852 | 6,790 | 9,459 | 9,548 | 9,450 | 6,952 | 6,957 | 6,927 | 9,549 | 9,672 | 9,540 |
| Stretches never driven | 1,718 | 1,048 | 1,322 | 751 | 465 | 539 | 1,362 | 817 | 1,038 | 554 | 332 | 395 |
| Pass driven, km (of 12,458) | 10,994 | 11,446 | 11,007 | 11,031 | 11,474 | 11,041 | 11,000 | 11,448 | 11,011 | 11,035 | 11,477 | 11,044 |
| Turn driven, km | 2,781 | 3,513 | 2,796 | 2,724 | 3,439 | 2,733 | 2,767 | 3,502 | 2,782 | 2,708 | 3,426 | 2,717 |
| Turns within 1.1 times the plain turn | 70 % | 36 % | 70 % | 70 % | 35 % | 70 % | 70 % | 36 % | 70 % | 70 % | 35 % | 70 % |
| Turns over 1.5 times it | 5 % | 31 % | 5 % | 5 % | 32 % | 5 % | 5 % | 31 % | 5 % | 5 % | 32 % | 5 % |
| Turns that break a rule | 15 | 15 | 12 | 14 | 11 | 14 | 52 | 43 | 33 | 36 | 28 | 24 |
| told "not found in the time allowed" | 653 | 741 | 671 | 832 | 927 | 837 | 591 | 648 | 565 | 758 | 856 | 745 |

A quarter fewer stretches never driven (23 to 29 %) for half a percent more turn, more turns and fewer
moves by hand in every column, and the everyday turn as it was. The pass driven hardly moves (10 km):
the stretches won back are short ones. Failing first:
`A_short_stretch_is_worked_though_the_turn_that_gives_it_up_is_shorter`.
**No speed in the room** (the maintainer, 2026-12-08). The tractor is straight later at speed (15 m after
a landing at 9 km/h, 20 m at 18 km/h), but the turns begun before that are on stretches too short to be
straight on, where the room is half the stretch whatever it is set to: at 18 km/h 33 turns of 69,830 start
off their pass (12 at 9 km/h), each begun 5 to 10 m after a landing or after a move by hand with the tractor
5 to 25 degrees off. 10 m more room at 18 km/h is some 1,400 more moves by hand for 13 of them. The room is
the Extension and nothing else.

Open: a turn the guidance gives up 4 m off its path is completed as if it had landed (`CompleteFromGuidance`,
from #163); no case of the sample comes to it now.

## The table of turns (2026-12-08)

The maintainer's: when a field is opened to work, take a few seconds to build a table of the passes and the
stretches, know from it where the tractor is, where the next turn is and the one after; when the operator
changes something, work it out again.

The passes and stretches were such a table already (`PassTable`, made in tens of milliseconds, made again
when the field, the track, the nudge, the rig or a U-turn setting changes). The turns were not: each was
searched when the tractor came onto its stretch, and the search is the slow part. Since step 3 a turn
belongs to the end of a stretch and not to where the tractor is or what is worked, so it can be kept.

**The table** (`TurnTable`, the planner's): for a stretch, the way it is driven, the stretch landed on and the
way that is driven, the end's own turn (asked with no `NotBefore`) or that there is none. `AskTurn` looks
there first and answers on the asker's thread, on the fix it is asked: the end's turn when it leaves at or
after `NotBefore`, the refusal when there is none. Only a turn that must leave later (AutoSteer engaged past
where the end's turn leaves) or an end not in the table is searched, on the worker as before, and kept.

**Filled ahead**, by the planner's worker while nothing is asked of it, one search at a time; a question put
meanwhile stops the search under way, which is made again later. The drive says each fix which mode is driven
and which pass the tractor is on (`FillAround`), on AutoSteer or by hand. Filled for a field with nothing
worked: from each stretch, each way, to each side, the pass a step over (and the passes the alternate and the
snake fill in on), the candidates in order to the first with a turn.

**How long the whole table takes** was measured over the sample (1,384 cases, 370,813 searches, the Pi's
median 41 µs a pose; three times that at its 99th centile's rate):

| Rig | Stretches (median / most) | Searches (median / most) | Whole fill: median | 9 in 10 under | Longest |
|---|---|---|---|---|---|
| 3 m | 127 / 652 | 503 / 4,167 | 23 s | 46 s | 3.9 min |
| 6 m | 62 / 358 | 248 / 2,926 | 5 s | 19 s | 2.4 min |
| 12 m | 31 / 208 | 128 / 2,397 | 5 s | 15 s | 2.1 min |
| 21 m | 17 / 98 | 74 / 1,589 | 3 s | 7 s | 1.1 min |
| 36 m | 9 / 38 | 43 / 545 | 2 s | 6 s | 19 s |

Not a wait at field open. A third of the work is plain turns (780 poses each, nearly all of it proving that
nothing betters a turn found at once), a third other turns, a third ends with no turn. So the fill is in two
rounds (`feature/route-planning` of April planned a whole field in seconds because its turns were formulas
with no search; the quick round is the same idea, kept honest by the whole one):

| A search's budget | Ends with a turn that get one | The search's own turn | Whole field: median | 9 in 10 under | Longest |
|---|---|---|---|---|---|
| 50 poses | 91 % | 83 % of those | 0.3 s | 1.1 s | 5.9 s |
| 100 poses (`QuickPoses`) | 93 % | 85 % | 0.5 s | 2.2 s | 11 s |
| 300 poses | 96 % | 88 % | 1.2 s | 6.2 s | 32 s |
| 1,000 poses | 98 % | 95 % | 3.1 s | 19 s | 88 s |

- **The quick round**: every end searched with 100 poses. A turn so found fits; it is not always the best.
  A search that ran out of its poses with no turn says nothing, and that end waits for the whole round.
- **The whole round**: the search as it always was. Its answer takes the quick one's place in the table.
- **The order**: round the tractor first (the passes within two turns of its pass), quick then whole, so the
  turns about to be asked are the search's own; then the rest of the field nearest first, quick then whole.
- **A turn taken is kept** (the maintainer): the drive holds the turn it planned; a better one found later is
  for the next time that end is asked.

**A change**: the mode, the skip, the U-turn arrow and what is worked change which candidate is taken, a
lookup; the table stands (another mode has other ends, which are added). The nudge, the tool, the radius, the
distance from the boundary, the Extension, another track, the field: every pass has moved or every turn has
another shape, so the planner is made again and its table with it, round the tractor first: the end ahead has
its turn again in a fraction of a second. (Max Turn Length could keep the turns and only compare; it does not
yet.)

**With the early search** (the end a turn leads to asked when that turn is taken, of the stretches worked
then). The table alone was walked first and gained less than hoped: once the passes beside are worked the
drive asks about passes ten and more over, which the fill does not list (in one field 833 of 871 turns still
searched), and those are asked early instead. Late answers (the tractor past the end, or too near it, before
the answer came), the sample walked on the Pi's time, 2026-12-08/09:

| Speed, room | As it was | Early search alone | Table alone | Both |
|---|---|---|---|---|
| 18 km/h, 6 m | 1,040 | 779 | 839 | 690 |
| 18 km/h, 20 m | 998 | 945 | 866 | 839 |
| 9 km/h, 6 m | 468 | 444 | 398 | 395 |
| 9 km/h, 20 m | 483 | 484 | 446 | not walked |

**What it does not change, and what it costs.** The moves by hand are nearly the same (6,927 to 6,859 at
18 km/h and 6 m): the answer that now comes in time is mostly that there is no turn ("No turn fits", step 6),
told while the operator can still act on it. And stretches driven less than 5 m rise (1,038 to 1,205, 395 to
472 with the 20 m room): on a short stretch the next turn is known at the landing and is begun within a few
metres (turns begun under 5 m from the landing 665 to 816), where before the tractor drove the stretch out,
passed its end and was handed back. Each turn may give up half a stretch at a metre of turn a metre; the turn
landing and the turn leaving are priced apart. 170 of 70,000 turns, a quarter of a percent: accepted (the
maintainer, 2026-12-09), and the pair is not priced together.

## Step 6: "No turn fits" (2026-12-09)

The maintainer's yardstick: there will always be ends handed back and turns that cannot be made. What
counts is that the operator is told early enough to act, that the cases are few enough for the rest to
pay, and that it betters AgOpenGPS and the present method; not every case.

**Where the ends with no turn are.** A random quarter of the sample (346 cases, 81,336 ends of fields with
nothing worked; every end's candidates asked): 5.9 % have no turn, 2.7 % in the made fields and 18 % in
the four real ones (Tapada da Casa alone 16 % of its ends in the walks).

| Rig | Hard fence | Soft fence |
|---|---|---|
| 3 m | 3.8 % | 1.7 % |
| 6 m | 7.3 % | 6.8 % |
| 12 m | 9.7 % | 4.2 % |
| 21 m | 18.9 % | 2.9 % |
| 36 m | 38.0 % | 14.3 % |

They are the ends of short stretches: the stretch the tractor is on is under 20 m in 88 % of the 3 m
rig's, 80 % of the 6 m's, 68 % of the 12 m's (the slivers the turn line cuts off in corners and round
obstacles). Asked again with one thing changed: half the distance from the boundary gives 36 % of them a
turn; the fence soft, 41 % of those at a hard fence; no landing room, 12 %; three quarters of the radius,
9 %; ten times the search's budget, 9 %; three times Max Turn Length, none. 43 % have none whatever is
changed: for a tractor that only drives forward the turn is not there.

So most refusals are true, most of the rest hang on the operator's own settings, and one part is ours:

- **The deep round** (`TurnTable.DeepPoses`): an end refused only because the search ran out of the answer
  time allowed is searched again by the filling with ten times the budget; nothing waits on the filling.
  Walked (6 m room): moves by hand 6,797 to 6,653 at 9 km/h and 6,859 to 6,732 at 18 km/h, "not found in
  the time allowed" 683 to 524 and 651 to 530.
- **Told early.** While a turn is driven, the end of the pass it leads to is already asked (the early
  search). When every candidate is answered and none has a turn, the operator is told then: "No U-turn at
  the end of the next pass: (why). Take over manually at the end of the next pass." On the pass itself it
  is told again, as every end is.
- **Told what would help.** When the table is filled, each end left with no turn is asked again of a
  planner with one setting changed: the fence soft, half the distance from the boundary, no Extension
  (`TurnHelp`, `TurnTable.HelpFor`). The notice says which would give a turn there ("With a Soft boundary
  a turn would fit here."). Worked out for the ends of a field with nothing worked; an end asked of other
  candidates has no such line.
- **A pass passed over is told** (#1084, 2026-12-14). When the turn onto the pass the order asked first is
  refused and a turn onto a pass further on is taken, the operator is told: "No U-turn onto the next pass:
  (why). The turn goes to a pass further on." Before, only an end with no turn at all was told, and the
  refusals of a pass passed over were in the log only (a pond: the path round it landed on the short stretch
  behind, and from that landing no turn onto the next pass was found with the Extension at 20 m). What would
  help is asked of the planner for that one turn, leaving no earlier than the one refused
  (`TurnPlannerService.AskHelp`): the table has no such answer, since the turn leaves from a landing and
  not as an end's own turn does. The notice comes when that is answered, a fix or more after the turn is
  taken. Not told: the rest of the pass driven, beyond an obstacle, left for later.
- **Hints at the settings** (the U-turn settings and the boundary list): what the distance from the
  boundary, the Extension, the radius and a hard boundary do to the number of automatic turns.

- **No count for the whole field** (the maintainer, 2026-12-09). One was built beside the U-turn settings and
  taken out after the first drive: on the side bay field (16 m) it said 7 of 107 pass ends had no turn, and
  the field was driven with every turn made and one end handed back. It counted every stretch each way to
  each side, and only the turn onto the neighbouring pass, where the drive goes elsewhere. What an operator
  will meet depends on where they start, which way, and what they do by hand (turns, skips): no number
  made beforehand is right. The notice at each end, early, is what tells them.
- **Told twice** (the maintainer, 2026-12-09): early, and again on the pass.

The early notice and the settings' help change nothing in how a field is driven: walked at 9 and 18 km/h
(6 m room), the same turns and moves by hand as the deep round alone.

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
  in the code. Its value is set from the Pi's figures in step 5 (half a second).
- **No end kept ahead.** Only the end ahead of the tractor is asked. Whether that is enough at speed
  is measured (section 2), and the search of the next end begun earlier only if it is not. (It was
  not: step 5 searches it while the turn is driven, "The table of turns".)
