# The U-turn planner: built for production, then wired into the app

**Status:** agreed 2026-12-04; Phase 1 built (steps 1.1 to 1.9); Phase 2 in progress (2.1 to 2.5 built, 2.6 the walk built and its findings open). It follows the spike of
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

## The round, traced (2026-12-04)

Each new finding of the round followed from its evidence (`~/Documents/AgOpenWeb-spike-round-planner/`)
to its cause, by reading the dumps, the logs and the code. None is reproduced in a test yet; where
a cause rests on an inference it says so.

| Finding | Cause | Belongs to |
|---|---|---|
| First turn points at the edge (39 jobs) | The spike answered "is this pass inside?" from the pass table, which is cut at the turn line (2 m in). The first turn's side asks it of the operator's headland with 20 m needed; both were dropped, both sides had "ground", and the tie went to the edge | The spike's wiring |
| A turn "executing" 40 s after landing (24 jobs) | The turns ended on time, at the end of their path. The harness counts the tractor "on the pass" on any pass line, heading right, and these turns loop past one mid-turn. Behind it: the search gave a 133 m turn onto the neighbouring pass (16 m the wrong way, then 85 m across worked ground) where the present method's is about 74 m; one on another field crosses itself. Why the search chose them is not known | The harness's rule; and **the planner** |
| Manual turn not started; its settings without effect; 25 m out of the field; 8 m overlap (3 harnesses) | One cause. The spike's follower keeps how far along a turn the tractor is and starts again only for a new list object; the manual path is one list, refilled. From the second manual turn on, the turn was "complete" in the cycle it started: the pass moved with no turn driven, and guidance swerved the tractor across the headland and out | The spike's wiring (the follower) |
| "The end of this pass is behind", T8 | The same follower: it looks only ahead of where the tractor was, so backing up 7 m mid-turn read as leaving the path and the turn was dropped | The spike's wiring (the follower) |
| "The end of this pass is behind", J5 | The pass crosses the field twice with a notch outside the fence between; the job starts in the notch, driving onto the second stretch. The spike's rule saw "past the end of a stretch, on none" and did not look for a stretch ahead | The spike's wiring |
| Offset tool 3 m beside its pass, J8 | The present builder made every turn (the spike hands offset tools to it), with the spike's follower still on: a turn joined 17 m along its path, on a pass shorter than the entry leg, was "complete" at once. Says nothing about an offset rig in the planner, which never ran | The spike's wiring (the follower) |
| Refused with 78 % left, J6 | The spike's last word spoke in the tick a turn completed, on the distance to the end of the pass just left (0.1 m). The planner was never asked | The spike's wiring |
| 49 % unworked, J2 | **The design.** 13 obstacles, eleven of 1 to 7 m², none marked drive-through. The present method drives through them with the sections closed and sprays 98.5 %. The planner ends the stretch at each (rightly: the tractor may not be on it) and in normal mode turns onto the next pass; nothing comes back for the stretch beyond. About 1,500 of 4,200 m of pass driven | **The planner (the order)**, and the harness's expectation |
| Field left in J3, C9, U2, T12 | The same stop and the same ground on both sides; only the message's words differ | Nothing |
| Look-ahead, turn-off delay, sections or zones (settings sweep) | The probe's own noise: its baseline runs differ by more than the effect. AutoSteer is off in it and no turn is made. The same noise on `develop` | Not the planner; the harness |
| `editDragIdx is not defined` (web client) | A load-order race in the page, on `develop` too: `map-input.js` reads a variable `tracks.js` declares later | Not the planner; its own issue |

**What it comes to.** Of the round's new findings, four causes are the spike's wiring: one table
made to answer a question about another area, a follower that cannot take a path joined late, a
refilled list or a tractor backing up, and two of the spike's own rules about the end of a pass.
Two are the planner's and change Phase 1: **obstacles and the order** (settled below: round it), and **long turns
onto the neighbouring pass** (1.5). The rest is not the planner's.

**What the wiring faults have in common**, for Phase 2: each was a spike change switched on by one
global switch while the present code ran beside it, or a planner answer slipped into a present
helper with other arguments. Phase 2 has one builder for every rig before the switch is turned,
and no helper answers from two sources.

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

**1.2 The allowed area.** Built (`AllowedArea`): how far any point is inside the fence and from
the nearest obstacle, on a grid of points half a metre apart, read between them. It is made from
the field's shape alone, so the U-turn distance, the radius and the rig change nothing in it, and a
new area keeps the part of the one before whose shape is the same (an obstacle added leaves the
fence's distances). Held against distances worked out edge by edge at 236,000 points over the
corpus: on allowed ground within 15 m of a fence or an obstacle it reads at most 0.18 m short (on
the line into a corner) and at most 0.08 m too far (within a metre of an obstacle's corner). The
biggest farm field with its 82 obstacles takes 22 ms on the development machine, 40 ms with a
fence point every 2 m.

Open curves' ends are settled: **the area needs nothing for them.** The present method gives the
U-turn a boundary of its own across the opening of a curve whose ends face each other
(`CurveEndOpening`), because it builds a turn against a turn line. The planner turns on any ground
it may drive on, and the opening is such ground. What is left of the question is the pass
table's: a pass is carried on past the end of its curve to the fence unless that end is the
line's real end (the app's own `CurvePass` says which), and there the stretch ends with the cause
"the line ends".

**1.3 The pass table.** Built (`PassTable`): questions 1 and 2. Every pass is a line of any shape,
the one the app makes for it (an AB line, a curve's pass with no bend tighter than the U-turn
radius and run on past its ends, a closed track's ring, a pivot's circle), walked every quarter
metre against the allowed area and cut into stretches by the present method's own rules
(`PassEnds`): driven where the tractor is in the field, inside the turn line where it is the U-turn
distance from the fence; nearer than that and back again is driven through; a run under the
landing room at the outer end is left off. The biggest farm field's 200 passes take 10 to 20 ms on
the development machine, a curve of 249 points 40 ms.

Held three ways. On fields whose answers anyone can work out. On the corpus (692 tables, 432 of
them curves, 56,000 stretches) against the fence and the obstacles themselves, edge by edge: no
stretch has the tractor out of the field, nearer an obstacle than the U-turn distance, or the
implement over a hard fence or on an obstacle, and the table's line is the app's. And against
`PassEnds.Find` as the state machine asks it, on the farm fields' AB lines with a soft fence:
7,228 pass ends, 6,671 the same within a metre. The 557 that differ, each sorted by what the fence
itself says between the two ends:

- 538: today's turn line is not round that part of the field. The fence moved in by the U-turn
  distance falls into several pieces where a field has a neck, and the app keeps the largest
  (`PolygonOffsetService.CreateInwardOffset`). The table has every piece.
- 12 (six passes): the pass comes within half a metre of the fence (3 to 46 cm) and today drives
  on. The table ends the stretch there: it drives a pass only where the tractor's middle is half
  a metre inside the fence (`PassTable.InsideFence`). The one rule of the two that differs by
  intent; half a tractor is over the fence there.
- 5: a stretch of 0.3 to 1.5 m, shorter than the spacing of the points today walks, or a corner of
  the fence the pass cuts by 3 cm between two of them. Today's walk steps over both.
- 2: a run of 17.5 m that today's points measure as 20 m and drive on to, and one of 20.7 m they
  measure as under 20 and stop before. By today's own rule the table is right in both.

None is a fault of the table (the test fails if one ever is).

Decided here:

- **A pivot's circles are passes of this table**, as a closed track's rings are. A ring that can be
  driven all the way round is one stretch with no end (`EndCause.NoEnd`): no turn is made from it,
  as today, and the operator moves to the next ring. A ring the fence cuts is a pass with two ends
  like any other, turned at.
- **A pass beside an obstacle** ends where the tractor comes within the U-turn distance of it, or
  where the implement would be on it. The spike kept the whole implement the U-turn distance off
  on a pass too, which left a pass unworked that ran clear of a pole by metres.
- **A tool to one side**: the tractor steers on one side of the pass going with the track and on
  the other coming back. A stretch is ground that can be worked either way, so the tractor's place
  on both sides is asked. Step 1.4 may make this finer.
- **Which passes are in the table**: those a point of the fence lies beside, then outwards either
  way until five running have no ground in the field (a ring in the middle of a field has all the
  fence on one side of it).

Left for later steps: `Locate` takes a point to the nearest place on the pass, and on a curve that
comes back past itself the nearest place can be on the wrong limb (2.2, where the tractor's last
place is known); the wiring must show that the headings the app's track points carry are the ones
`CurveProcessing.CalculateHeadings` gives (2.1).

**1.4 The rig.** Built (`RigFit`): may the tractor be at this pose, with the implement where it
then is. The implement is placed as the app places it (`RigGeometry`, and a trailed tool by the
kinematics of `ImplementSweptPath`): mounted behind or ahead, to one side, with a body length,
trailed, tow-between. Round a turn its corners are within 2.4 cm of the app's for all six kinds
tried. The rules are the judge's: in a turn the tractor keeps the U-turn distance from fence and
obstacles, the whole implement keeps it from every obstacle and from a hard fence.

**The design changed here, as expected: a trailed tool is carried with the path, not covered by a
shape.** The proposal was to search with a shape that covers wherever the tool might be and check
the turn found afterwards. A shape that covers a 12 m tool swinging on a drawbar is most of a
circle, and refuses turns that fit; a smaller one lets through turns that then fail the check.
Instead whoever walks a path keeps the tool's place (`RigState`: a value, two pivots and two
headings) beside each pose and steps it on, as the app's own tool position does. Each pose of a
turn is asked about with the tool where that very path has put it, so a turn made of poses that
fit, fits, and nothing is checked afterwards. What it gives up: the search (1.5) treats two ways
of reaching the same pose as one, and they may have the tool at different angles; the one kept is
the cheaper, so a turn may be missed, never a wrong one made.

The pass table now asks the rig where the implement is on a pass (behind the tractor, driven
each way; a trailed tool carried along the pass, so in a bend it is where the bend puts it,
#1237), so a tool behind the axle reaches an obstacle a metre sooner coming back than going. An
edge of the implement costs two or three looks in open ground and one every half metre beside the
fence; the table of the biggest farm field takes 20 to 30 ms.

Left for 1.5: the app takes a tractor's heading on a path from one point to the next, so with
points half a metre apart on a 6 m bend it puts the end of a 21 m implement 0.4 m from where the
tractor's real heading does. The turn's points are to be near enough together (or the judge's
reading changed) that the two agree within its tolerance.

**1.5 The search.** Built: `TurnSearch` (and `DubinsCurve` beside it), from one stretch of pass
onto another, or why not. Hybrid A* as the spike left it: 1.5 m steps, the direct curve tried
from each pose, length as the cost with the body of the field counted three times and pass left
unworked at either end counted once, and the five savings that were measured (unreachable ground,
the backward check, the priced way, too far for the longest turn, the length held inside the
search). The budget is counted in poses, so the answer does not depend on the machine or its
load: the same question asked again, by eight threads at once and of a planner made again gives
the same path. Why a search ended is part of its answer (`SearchReport`: poses, the pose the turn
was found at, the landings, what stopped it).

What changed from the spike, each for a reason:
- *The longest turn is the operator's Max Turn Length.* A search that finds nothing because of it
  is asked again without it, so the refusal carries the length the turn needs.
- *A pass is driven to wherever its stretch goes; a turn leaves it only where the rig fits as a
  turn needs.* The spike stopped going along the pass at the first place the rig did not fit (a
  stretch driven through between the turn line and the fence), and could then only turn before it.
- *The last place a turn may begin is the end of the stretch itself*, not up to 1.5 m short of it.
- *A trailed tool is where the path has swung it* (1.4), in the search's own steps and along the
  direct curve. Asked backwards from the landing only the tractor is asked for a trailed tool.
- *A landing has the landing room ahead of it inside the turn line*, walked on the pass; the
  spike took the shorter of the landing room and what the pass driven had.
- *A reading may be 0.1 m short of the U-turn distance* (`TurnSearch.Give`, the spike's margin):
  a turn begins and lands on the turn line itself, and the grid reads centimetres either side.
- *A pass that runs along the turn line is on it* (`PassTable.OnTurnLine`, half of that give): a track
  made of an edge of the field with a tool twice the U-turn distance wide has its first pass on the
  turn line itself. Read a centimetre or two outside it, 0.8 m of 300 m was a stretch and the pass
  along the edge was never turned onto (a bug report of 15 Dec 2026). A pass that crosses the line
  ends where it crosses; one that leaves it at under 3 degrees is on it a metre or two more (4 of
  the corpus's 7,228 ends).
- *Round an obstacle every metre of the turn costs alike*: a metre near the fence is the cheap one
  for a turn at the end of a pass, and an obstacle with one side near the fence was gone round by
  that side, 151 m where the other is 96 m (the same bug report).
- *The ways round one obstacle are on one line* (`TurnSearch.Round`): each pass an obstacle cuts was
  searched on its own, and beside the obstacle the lines lay metres apart, one cutting back sooner
  than the next (the same bug report). A pass follows the way round of the pass beside it whose gap
  at the obstacle is wider (`WiderBeside`), with its own short curves onto that line and off it; the
  widest has the search's own. The search's own is kept too where it is the better by more than a
  tenth (`KeptLineWorth`: the other side of the obstacle, where the next line begins) or leaves 2 m
  less of the pass unworked (`KeptLineGivesUp`). Which pass follows which is the field's, so the
  answer does not depend on what was asked before; each way of driving has its line (one driven
  backwards did not fit). The widest's line is the cheaper of its own and the other way's driven
  backwards: one way's search can miss what the other found (a bug report of 24 Dec 2026: round a
  long tip the pass driven back swung 70 m out, 354 m where the line driven there was 334 m). That
  line is tried moved aside too (`BackLineAside`, the part used no tighter than the radius): the
  tool swings round a bend from the other side, and a line that fits one way can clip a corner the
  other (a chord 35 m out, 393 m, where the line 2 m aside is 387 m). Onto
  and off a kept line the cheapest curves are tried first and the next ones where those do not fit
  the rig (`PairsTried`), not the line given up. `SearchOptions.KeptLines` off gives each pass its own search, for a sweep.
  A pass's answer needs the way round of the pass it follows, and that one the next: asked all at
  once, one ask in a hundred of the corpus's 39,662 waited over 2 s and the longest 35 s (4 s
  before). So a turn the tractor waits on (`TurnTable.Search`, `TurnRequest.KnownLinesOnly`) follows
  a line only where it is known already, and is kept as a quick turn is; the filling of the table
  settles the lines with nothing waiting on it. The longest wait is then 4 s as before, and the
  turns settled are the same.
- *A way round runs along the obstacle's outline* (`TurnSearch.AlongTheOutline`, `EdgeLine`, #1309): which
  line a search finds beside an obstacle is one search's luck. A drive of 2026-12-30, the field of the
  24 Dec report with the passes 0.4 m over and driven the other way: round the long tip the ways round
  ran 70 m off the obstacle (391 m and 349 m, where they had kept within 30 m at 383 m and 340 m), and a
  pass the search found nothing for in its poses took the other way's line backwards and came back onto
  the pass 60 m late, a strip 60 m by 16 m left unworked. The line every pass can take is the obstacle's
  own: its outline moved out by the implement's reach and the U-turn distance (and 1, 2 and 4 m more
  where the implement's end swings out at a corner: the first it fits on), round its corners at that
  distance and across where it draws back at the radius, as the wide turn's line is the fence's (#1273).
  It is a line kept: either way round the obstacle is tried and the cheaper taken, with the pass's own
  curves onto it and off it, while it is worth what a line kept is (`KeptLineWorth`, `KeptLineGivesUp`)
  against the search's own; where the search found nothing, against what the lines of the other passes
  give (taken unweighed there it left up to 31 m more of a pass unworked). Else the way round is as
  above. It needs no other pass searched, so a tractor waiting on it has it at once.
  `SearchOptions.RoundTheObstacle` off gives the ways round as they were. Every way round of the corpus
  (39,664 asked, 2026-12-30): 24,494 found where 24,050 were (+444, 1.8 %), none lost. Of the 24,050
  both find: 4,401 m less driven of 1,571,298 m (0.3 %), 92,989 degrees less turned of 4,715,616 (2.0 %),
  and 1,423 m more of the passes unworked of 383,061 m (0.4 %): 2,581 leave more (2,314 of them under
  2 m, 3 over 10 m) and 1,051 less (64 over 10 m). An ask takes 41 ms more on a c7a core (the lines
  tried); what that is on a Compute Module 4 is not measured (the planner cost run asks no way round:
  its 906 searches have the same answers and times before and after).
- *A turn that leaves its pass early says what it left* (#1113, a tester's drive of 2026-12-19): an
  obstacle over the end of the next pass puts the landing past it, so the turn begins in the crop,
  well before the headland line. The tool works the pass into the turn's first metres; the ground
  between there and the headland line is never worked (the headland laps stop at the line), and the
  stretch counts as worked (all but the landing room, `WorkedStretches.LeftOver`). The early turn is
  the cost's trade and stays; the operator is now told, once, as the turn ends: which pass and how
  many metres at its end are not worked (`WorkedStretches.LeftUnworked`: from the job's coverage,
  between the end of `WorkedPart` and where the coverage begins, when the turn left over 5 m before
  that end). The stretch is not offered again: a stretch is driven whole, from one end, and a
  pass driven again for a few metres at its end is not what an operator does; that piece is worked
  by hand.

**The two long turns of the round, run again as unit tests on their fields.**
- *Olival, pass 3 onto 4* (the round: 133 m, "16 m the wrong way, then 85 m across worked
  ground"; here 117 m). The fence runs 2 m beside pass 3 to its end, and beside that end pass 4's
  line is outside the field: pass 4 begins where the fence steps back, 85 m in a straight line
  from the end of pass 3. The turn is half a circle away from the fence (there is no room to turn
  towards it) and the way back: no turn between those two ends is shorter. The present method's
  74 m turn (a left turn of 30 s in the round's base run) is then a different turn, not a better
  way round: by inference, not run here, it begins some 85 m before the end of pass 3, where pass
  4 is beside it, and leaves the rest of pass 3 unworked. **Why the search
  takes the long one is its cost**: a metre of pass left unworked costs the same as a metre
  driven along the edge of the field, and half a circle is shorter than the loop onto the pass
  next door, so at the edge it always works the pass to its end and comes back, however far
  (within Max Turn Length; in the body of the field, at three times, it turns early once the way
  back is over some 20 m). With Max Turn Length at 100 m the same question gives a 99 m turn
  begun 19 m early. **Settled (the maintainer, 2026-12-05): the pass is worked to its end**, as
  the search does; the early turn of AgOpenGPS and the present method is not taken (the field
  gets worked), and the operator who wants shorter turns lowers Max Turn Length.
- *Quinta Torta, a turn that goes over its own line* (shown with the harness's 8 m rig on pass
  -20 onto -19; the round's was pass -28 onto -27 with another rig, not run again). Passes 8 m
  apart with a radius of 8 m: the turn onto the pass next door is a loop. Where the fence slants
  across the end there is no room to swing out first on the fence's side, so the tractor bends
  away from the next pass and comes round over its own line, a keyhole, as a driver makes it. The
  path itself ends short of its own line; the tractor crosses it on the pass. On a square end the
  same rig does not cross. Of the corpus's turns 27 % do (below), so the follower takes such a
  path (1.6, 2.4).

The judge now reports each turn's length as so many times the plain turn's (`Verdict.TimesPlain`)
and whether it goes over its own line (`CrossesItself`), so such turns show in a unit test.

**Measured on the corpus** (every field, track and rig, the fence soft and hard, from the end of
every stretch either way onto the nearest stretch of the pass on either side; one question in
twenty): 18,455 turns asked for, 16,452 found, **none breaks a rule of the judge**. No turn: 1,336
with no room to land (said before any search), 501 where no turn fits (273 of them from the
backward check), 87 with the budget spent and none found, 70 too late to start, 8 not reachable,
1 over Max Turn Length. Length: half under 37 m, 99 % under 130 m, the longest 352 m; half are
under 0.97 of the plain turn, 90 % under 1.35, 99 % under 3.55 (the questions are not an
order's: the nearest stretch of the next pass may begin far off). 4,505 go over their own line.
Poses: half under 1,028 (a turn found, then 1,000 poses that do not better it), 99 % under 3,881.
Time on the development machine with every core busy: half under 37 ms, 99 % under 232 ms, the
longest 2.1 s. One question in 200 runs with the unit tests (under half a minute).

**The heading question left by 1.4** is answered by that measure: with the turn's points half a
metre apart the judge, which takes the heading from point to point, finds the implement at the
worst 0.14 m short of the U-turn distance from a hard fence and 0.16 m from an obstacle, and the
tractor 0.11 m from the fence; it allows 0.3 m. The point spacing stays 0.5 m.

Left for later steps: the rooms are cells of 2 m, so a neck wider than a metre and too narrow to
drive is searched until the budget is spent, and says "not known" instead of "not reachable" (87
of 18,455 above); and a budget that runs out with a turn in hand gives that turn.

**1.6 The turn.** Built: `TurnPlanner`, the allowed area, the pass table and the search made once
for one `PlannerInputs` (the area kept from the planner before where the field's shape has not
changed), answering questions 1, 2 and 4. With 1.7 it is the `ITurnPlanner`.
- *The automatic turn* (`Turn`): the tractor's pose and two stretches. The tractor is placed on
  its pass by its nearest point; one not yet on its stretch (driving in from the fence, through a
  notch) gets the turn planned from where the stretch begins. A stretch there is none of is
  "the pass is not in the field".
- *The manual turn* (`ManualTurn`) is one question from the tractor's pose: the turn leaves the
  pass 2 m ahead of the tractor and nowhere else, to the side asked for, and lands on the pass
  that many over, driven back, beside where it left or as soon after as that pass can be landed
  on (`TurnSearch.FindFromHere`). The rules are every turn's, so it has reasons the present
  method's has not: `NoRoomToTurnHere` where the tractor is nearer the fence or an obstacle than
  the U-turn distance, and "no room to land" where the pass beside has less than the landing room
  ahead of the landing (a turn asked for within 20 m of where the pass began). The present
  method makes its manual turn anywhere, unchecked. **Settled (the maintainer, 2026-12-05): a manual turn keeps the
  landing room**, as every turn does.
- *The form of a path*: points half a metre apart, each with the tractor's heading there
  (0 to 2π, clockwise from north), a new list for every answer; the first point on the pass
  driven where `LeavesAt` says, the last on the pass landed on where `LandsAt` says, heading
  along it. No leg along either pass: the passes are the guidance's. The present method's paths
  are 0.5 m points with headings too (and a leg in, a leg out).
- **A turn may go over its own line: decided, yes.** 27 % of the corpus's turns do (1.5): where
  passes are nearer than twice the radius and the fence leaves no room to swing out, the keyhole
  is the only forward turn. Refusing them would refuse the pass next door to every narrow tool
  at a slanted fence. So the follower keeps how far along the path the tractor is (2.4).

Measured on an eighth of the corpus's tables (one stretch in five; somewhere along it, either
way, either side, one or two passes over): 4,915 manual turns asked for, 3,816 found, none
breaks a rule of the judge; half are under 0.98 of the plain turn, 90 % under 1.17. No turn: 819
with no room to land (the sample asks near the start of stretches too), 117 no room to turn
here, 108 where no turn fits, 49 the pass not in the field, 5 the budget spent, 1 not reachable.

Not built: no turn is made from a ring that has no end (1.3); the order never asks for one (1.7).

**1.7 The order.** Built: `PassOrder` (question 3), and with it `TurnPlanner` is the
`ITurnPlanner`. It keeps nothing: the answer comes from the stretch the tractor is on, the way it
drives, the mode, the side the work goes and the stretches worked. So after a refused turn, a
turn by hand or a drive elsewhere the order goes on from where the tractor is; there is no
pattern to lose (the snake's order thrown away after a turn off it was the spike's weakest part).
- *The answer is a list* (at most 8 stretches from 5 passes), the mode's choice first. A refused
  turn is not the end (Settled, below): the caller asks for a turn onto each in order.
- *Round the obstacle*: a stretch that ends at an obstacle is followed by the rest of its pass,
  the same way, in every mode. A pocket between two obstacles with the landing room at neither
  end has no turn onto it: it is passed over for the stretch beyond, and on another pass it comes
  last in the list, for its reason. Such stretches are the operator's, by hand.
- *Normal*: the pass the rows skipped plus one over, then the ones after at the same step, never
  one the skip leaves out; with that side done, the other side. *Alternate*: AgOpenGPS's pattern
  (out by the step, back by one less) read from what is worked, and tested against the present
  `AdvanceAlternate` for skips of 1, 2, 3 and 5; where that pattern runs off the field the order
  goes on with what is left. *Snake*: every step-th pass out, the ones between on the way back.
- *A pass in pieces*: the stretches not worked, nearest first, each driven the way that begins
  nearer (or the only way it can be landed on).
- *The first turn's side*: the metres of the mode's next pass that lie in the work area, each
  side; a side counts with the landing room; with both, the side with more of the field; with
  neither, the one with more ground.
- *How far round is still "round it"* (was Open): a stretch further off than it is long is not
  offered. Measured both ways on 47 fields: without the rule 687 moves by hand in place of 695,
  and the turns longer (99 % under 127 m in place of 117 m, the longest 398 m in place of 368 m).
  The rule stays; it decides little.
- *A stretch in the headland is not ground left* (#1145): with a work area, a stretch with nothing of it
  inside (sampled every 5 m along the tool's line and both edges of the pass's width, 1 m in) is not ground
  to work. The passes along a side fence that runs with the track lie in the headland band, worked by the
  passes round the field; offered at the last pass (J1, Olival), the turn across the field to them was
  searched until the time ran out, and the operator was told "No turn was found in the time allowed" with the
  field done. Now, once no stretch with ground is left, they are not offered and it is "End of field reached".
  - While ground is left they are offered as before: driven, they are the way to pieces otherwise too far
    off (J14, Baetas: passes 29 to 33, then back to the far ends of passes 0 to 14). Left out at once, the
    order from pass 28 had only a pass across the field, and the field ended 4.5 points short.
  - The edges count: a 21 m cultivator's edge pass has its line in the headland and its inner half on
    cultivated ground no other pass covers (J11). 1 m in: a sliver along the edge beside the next pass (J1,
    0.5 m deep) is covered by the implement on that pass.

The plain walk now runs on the planner (`PlannerWalkTests`: 47 fields in the test run, one case
in thirteen by hand). 426 fields, all four modes, with the order and the landing as 1.8 left
them: every field worked to the end with no stretch left, 25,553 turns, none breaking a rule; half
under 35 m, 99 % under 156 m, the longest 380 m. 3,155 moves by hand, 1,975 of them onto a stretch
no turn may land on (2,423 such stretches); most of the rest are the landing room at an end. 48
fields needed no hand at all. The farm fields carry 1,879 of the hand moves on 30 fields (many
obstacles, many short pieces). A field takes 9.1 s of planning at the mean, 145 s at the most, on
a busy machine. (As 1.7 was merged: 4,354 moves by hand, 99 % under 120 m. With the other side
offered: 3,354. With the widening corner: 3,155.)

Not built, and not asked of the order: the route over a whole field (issue #19). Not carried
over, each measured and worse in the spike: the pass next door, looking turns ahead by cost, the
snake's dead-end guard, a tighter limit on length. For Phase 2 to look at: skip mode ends with
the passes between left to the operator (as now), as do the other modes' passes too short to land on.

**1.8 The present tests.** Sorted: [UTURN_PRESENT_TESTS.md](UTURN_PRESENT_TESTS.md), with the list
per test beside it. 515 tests (935 cases) touch the U-turn: 148 assert what the operator gets from
a turn or the order (P), 218 the trigger, the following, the arrow, buttons and notices (W, for
Phase 2), 58 how the present code gets there (R, listed for removal with it), 91 something else.
The P outcomes are asked of the planner: most were already tests of 1.2 to 1.7 or rules the judge
holds on every turn of the corpus; the rest are `PresentOutcomeTests`, on the present tests' own
fields and figures (a tool to one side, a tip of fence beside the pass, the orders written out,
the first side, the hourglass, the curves of issue 694).

It found one gap, closed here: with no pass that can be landed on the side the work goes, the
order now offers the other side (every pass that can be landed on first, the stretches no turn
may land on last). What else differs from the present method is listed in the sorted document;
two more were added on the maintainer's word (2026-12-05), and one is left (Open, below).
- *The widening corner*: a run shorter than the landing room may be landed on from a run shorter
  still, with half of it ahead of the landing. The judge holds the same rule, with the two runs
  from the table.
- *A tool to one side*: each way of a pass is cut on its own. Where the two ways have all but
  the same stretch it is one, as before; where a tip of fence or an obstacle cuts the pass for
  one way only, each way has its own stretches (`Stretch.Only`, `Allows`), `Locate` and a turn
  are asked the way driven, and the order counts ground worked one way as worked the other. A
  pass at the edge that can be driven one way only is now in the table for that way (1.3 gave it
  no stretch). The corpus has no tool to one side: this is held by unit tests only, and the
  plain walk does not yet know stretches that lie over each other.

**1.9 What it costs.** Measured (`PlannerCostTests.What_the_planner_costs`, Release): one table
in twelve of the corpus (115 planners made) and eight turns of each (906 searches, 934 times
"which stretch next"), single questions one after another, on the development machine (Apple
silicon, 10 cores) and on the Raspberry Pi 4B with the app's service and the Hat daemon running.

| | Development machine | Raspberry Pi 4B |
|---|---|---|
| A planner made (area, table, rooms): mean / most | 10 ms / 57 ms | 64 ms / 0.4 s |
| A search: half / 90 % / 99 % / most | 3.5 / 8 / 52 ms / 0.15 s | 27 / 56 ms / 0.43 s / 1.2 s |
| A search, mean: open AB / obstacles / open curve | 4.6 / 9.3 / 5.3 ms | 32 / 59 / 35 ms |
| Which stretch next: mean | 0.01 ms | 0.09 ms |
| A refusal that needs no search | under 0.5 ms | under 2 ms |

The Pi's slowest search was 0.8 to 2.1 s over three runs (the same question each time, with what
else the Pi was doing). Memory: a planner made allocates 3 to 16 MB (the most on fields with
obstacles), a search 0.3 to 2.7 MB (half 0.56 MB), "next" 2 to 4 kB. Half the searches expand
under 770 poses; 35 of 906 reach the 5,000 cap. The spike's figures on the Pi were per turn of a
walk, several searches each (0.5 / 1.3 / 0.5 s, slowest search 7 s): not the same measure, but no
search here is near its slowest.

*The budgets* (`The_planner_keeps_its_budgets`, in the test run): in bytes and poses, which do
not depend on the machine: a planner made under 32 MB, a search under 5 MB and 5,000 poses, "next"
under 16 kB, each about twice the most measured. Time is measured and is not a gate.

*The same answer on both machines.* The first comparison differed on one turn in 906: the
system's sine and cosine differ in the last place between macOS and Linux, and in a search that
is enough. The planner now has its own (`PlannerMath`: additions, multiplications, divisions
and square roots only, which every machine rounds alike; its bits are held by a test that passes
on both). With that, every table and every answer on an AB line is the same on both machines
(61 tables to the last bit, some 1,400 answers). On curves one turn in 285 still differs: the
pass lines of a curve come from the app's own curve code (`CurveProcessing`, shared with the
guidance), which uses the system's functions, and 52 of 54 curve tables differ in their last bits
before the planner has done anything. Both turns keep every rule. To make curves the same too,
that shared code would use the same functions: Open, below.

*The whole corpus* (`PlannerWalkTests.The_whole_corpus`, Explicit: every field, track, rig, fence
and mode, 5,536 walks; 11 minutes on a 64-thread spot instance; `WALK_OUT` writes each walk, turn
and move by hand). Every field worked to the end, no stretch left; 329,153 turns, half under 35 m,
99 % under 145 m, the longest 400 m; 40,151 moves by hand (7.3 a field, as in the sample), 24,501
of them onto a stretch no turn may land on; 620 fields with none. A field takes 3.7 s at the mean,
90 s at the most. The reasons for the moves by hand: the next pass without the landing room at
this end 21,319; no turn fits 8,260; the mode's next pass not in the field 4,917; no turn within
the search's 5,000 poses 1,881; the tractor too near the end to start 1,828; skip mode's passes
left at the end 1,384; the next pass out of reach 437; longer than Max Turn Length 125.

The first run found three turns that broke a rule (of 329,153), all one fault: the curve's last
metres ran along the pass landed on, before its stretch begins (14 m on Baetas, 50 m on G18's
wavy curve). The tractor is on the pass from where it joins it, so it landed where the stretch is
not, without the room ahead; the answer said it landed at the curve's end. The search now refuses
such a curve (`JoinsBefore`) and finds another: 13 turns changed, no move by hand. The walk's
length check also took a turn that goes straight on along its own pass past the stretch's end
for a fault; it now counts that part. With both, the whole corpus breaks no rule.

**Phase 1 is done when**
- over every field, mode, tool width and skip of 1.1, the judge finds no rule broken in any turn;
- the plain walk, going on by hand where there is no turn, works every stretch of every field;
  every move by hand has the planner's reason, and each kind of reason has been looked at on at
  least one field and found true;
- on the three fields driven in AgOpenGPS the plain walk works at least what AgOpenGPS did;
- offset and trailed tools, the manual turn, open and closed curves are answered by the planner
  (a pivot's whole ring has no turn: 1.3);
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

Built: `TurnPlannerService` and `PlannerInputsFromApp`; nothing in the app calls them yet.
- *One builder for every rig* (`PlannerInputsFromApp.Build`): the fence and whether it is hard,
  the obstacles that are not drive-through, the operator's headland as the work area, the track
  with the guidance's nudge, the tool's geometry (`RigGeometry.Geometry`) and the pass spacing as
  the guidance has it (the sections' width less the overlap), the U-turn radius and distance.
  Max Turn Length is the default until it is a setting (2.5). On one case in forty of the corpus,
  every rig, the app's field, track and config give the same rig, settings, fence and obstacles
  as the corpus, and the same stretches on every pass; a pass, with an overlap, a nudge and a tool
  to one side, is where `PassGeometry.Offset` puts it.
- *The service* (`Use`, `AskTurn`, `AskManualTurn`, `Planner`, `Failure`): each new set of inputs
  is a generation, its planner made on the worker (with the one before, so the field's distances
  are kept where its shape has not changed). What was asked of the generation before is called
  off, and its answer dropped, never given; so is a question the asker calls off. `Use(null)`
  lets the planner go. A question is answered on the question itself, set once by the worker.
- *When it is made.* Not on the field's open step: the planner needs the track, which is chosen
  after the field opens, and the nudge, which moves while driving. The GPS cycle gives it inputs
  when any of them changes (2.2) and none when the field or the track goes; the close step's
  part is that the cycle's boundary goes then.
- *Bad input is reported.* The first test of the service found that a fence of points that are not
  numbers made a planner with no passes and said nothing. `TurnPlanner.Make` now refuses inputs
  not fit to plan in (`PlannerInputs.Fault`: a point not a number, a fence or obstacle with no
  area, a track of one point, no pass spacing, no radius, a distance below nothing, no Max Turn
  Length) with the reason, and the service keeps it as `Failure` and logs it. No case of the
  corpus has one.

**2.2 The cycle.** `UTurnStep` reads answers and posts questions; nothing is allocated per fix and
the hot-path budgets hold with the switch on.

Built: the switch and the cycle's link; the turns are still the present method's.
- *The switch* is `AGOPENWEB_FEATURES=planner` (`SwitchedFeature.UTurnPlanner`; not in `all`, which
  is for hidden features). With it on, `BackendServices` registers `TurnPlannerService` and the
  GPS pipeline takes it; with it off the pipeline has no planner and nothing changes.
- *The link* (`UTurnPlannerLink`, in `UTurnStep`, the cycle's thread): each fix it compares what
  the inputs are built from (the boundary, its outer ring and points, hard, the obstacles and
  which are drive-through, the track and its points, the nudge, the headland, the tool's widths,
  overlap and geometry stamp, the U-turn radius and distance) and gives the service new inputs
  only when one of them changed; the boundary and track are compared by reference, as the present
  turn line is. The field or track gone lets the planner go. It locates the tractor on its pass
  each fix (`Here`: the stretch, where it ends ahead and what ends it), and holds one question at a
  time (`Ask`, `AskManual`), called off when the inputs change.
- *What it costs the cycle*, measured on the budget harness's field in Release: about 150 bytes a
  fix (the place on the stretch), no polygon edges, on an AB line and on a 1,000-point curve
  (7.0 KB and 34.4 KB a fix without it). The planner is made on its worker; the budgets hold with
  it on (four scenarios added to `HotPathBudgetTests`).

**2.3 The state machine.** It keeps what is about the person: the trigger and the alarm, the
arrow, a skip changed mid-turn, backing out, the retry, the hand-back. The creation path per mode
goes: every mode asks the same four questions. Each finding of the round that tracing put here is
a failing test first: the first turn's side on Olival from pass -6, a job started in the notch
of Quinta Torta (J5), and nothing about the end of a pass judged in the tick a turn completes on
values taken before it (J6). What is worked and what is not becomes the drive's state passed to the
planner, with the spike's open point settled (a stretch taken over part-way).

Built in three steps, each its own change: (a) the drive's state, (b) the automatic turns from
the planner, (c) the manual turn. All three built.

*2.3a, the drive's state* (built). **What counts as worked** (the maintainer, 2026-12-06): a stretch
is worked when the job's coverage map or this planner's driving on AutoSteer covers all of it but
the landing room (20 m, and never more than half the stretch). Ground worked by hand and in an
earlier session counts, and a rig with no sections still has its driving. A stretch taken over
part-way is not worked: it stays in the order and is driven whole, from one end (the spike counted
a stretch entered as worked, and the rest of it was lost). `WorkedStretches`, kept by the cycle's
link: each fix it records the span driven on the stretch the tractor is on, and looks at the
coverage of a few stretches not yet worked (500 lookups at most, every 5 m along a stretch, on the
tool's own line), going round them all; a worked stretch is not looked at again, and a stretch can
be looked at at once (the one a turn is planned from). A new planner (another field, track,
nudge, tool or setting) has other stretches: what was driven goes, and the map tells again.

*2.3b, the automatic turns from the planner* (built). With the switch on, the cycle's U-turn step runs
`YouTurnStateMachine.TickPlanned` (`YouTurnStateMachine.Planned.cs`; since 2026-12-08 a class of its
own, `PlannedDrive`, see [UTURN_PLANNER_WIRING_PLAN.md](UTURN_PLANNER_WIRING_PLAN.md)) in place of the present
creation; the present code is not changed. At each end (a stretch and the way it is driven) it asks
the four questions in every mode: where the stretch ends (the link's place), the first turn's side
(once a track, then the operator's arrow), which stretch next with the stretches worked, and a turn
onto each candidate in order on the planner's worker. The first found is the turn; with none the
operator is told the first refusal, once for that end. The state machine keeps the trigger, the
alarm, the arrow and the completion. The first turn's side is asked of the worker as the turns are
(`AskFirstSide`): it measures the ground on each side in the work area, 1.4 million polygon edges on
the budget harness's field, where a fix may use 100,000. What the first walks through the pipeline found (47 cases,
one in 119 of the corpus) and is now held by tests (`PlannedTurnTests`, in `PlannedTurnRig`):
- A planner path ends where it joins the next pass, the follower cuts its last bend, and the way
  the new pass is driven is read from the heading on the next fix: completed early, the tractor drove
  its new pass the wrong way. The path now goes on 10 m along the pass it lands on (never past the
  stretch), and a planner turn completes by the tractor's progress along its path (the nearest point
  looked for a little ahead of the last), since a U-turn's lead-out runs beside its start.
  (Since step 4 of `Plans/UTURN_PLANNER_WIRING_PLAN.md` the lead-out is gone: the turn completes where it
  lands, and the way and the stretch are the turn's until the tractor is aligned on its new pass.)
- A turn's lead-out and landing are the planner's driving too: they count towards the stretches
  worked (`WorkedStretches.TurnDriven`); without them normal mode turned back onto worked passes.
- The present method sounds "no U-turn" once until a turn is built; after a move by hand onto
  another end without a turn the operator heard nothing. Each end is told, and an end driven past
  before every candidate was asked (a stretch of 1 m) is told with what was found.
After these the walks match the plain walk: 3,198 turns to 3,206, 526 moves by hand to 503, every
field done, one turn judged a breach (a landing 17 degrees off the pass on a curve). The pipeline
walk's judge (2.6) now excuses a turn between two short stretches with the planner on, as the plain walk's.
**Open** (done in 2.5c): 5 of the 526 moves by hand came with nothing said. One is a gap between two stretches of a
pass at an obstacle, driven into on AutoSteer with a turn planned 224 m on (the planner knows the
stretch ends there; the operator should be told); two look like an end told once and then reached
again after a move by hand. Taken up with 2.5.

*2.3c, the manual turn* (built). With the switch on, the manual U-turn button asks the planner
(`YouTurnStateMachine.TriggerManualPlanned`): a turn from where the tractor is, to the side pressed, onto the
pass the skip says (`ITurnPlanner.ManualTurn`), searched on the planner's worker. Nothing else is planned while it
is asked; an automatic turn planned and not yet driven gives way to it, as today. The answer is taken on a
later fix, in the automatic tick or, with the U-turn switched off or no turn line, in `TickManualPlanned`: a turn
is driven at once, with the lead-out and the completion of every planner turn, and the work goes on to the side
the operator turned; a refusal is told with its reason (no room to land on the pass beside, no room to turn
here, ...), with no sound, as the present method's refusals of the button. An answer that comes after the
tractor passed where the turn leaves the pass (2 m ahead of where it was asked) is asked again from where the
tractor is then, and so is one dropped because the field, track or a setting changed: three times at most, then
the operator is told to press again. AutoSteer off or the track gone calls the question off. Held by
`PlannedManualTurnTests`: the planner's turn and its landing, two in a row, a refusal told, the U-turn switched
off, a late answer, and no field.
**A manual turn with no field** (the open point of 1.8) is the present method's for now: there is nothing to
plan in, and the present manual turn needs no fence. To be decided before 2.7 removes the present builder.

**2.4 Following a turn.** If turns may cross themselves (1.6) the follower keeps how far along
the turn the tractor is, and that belongs to the turn (started new with every turn, whoever built
it), from where the tractor joins the path, and it takes backing up. Tests, failing first: two
manual turns in a row; a turn joined 17 m along its path; 7 m backed up mid-turn (T8). If turns
may not cross themselves, the follower is not changed.

*Built: the tests; the follower is not changed.* (Changed since, 2026-12-08: it follows by the tractor's
progress along the path; a turn of the planner's that crossed itself was driven off at 18 km/h. See the
wiring plan, step 5.) The three findings were the spike's follower, which
kept how far along a turn the tractor was and looked only ahead of it. The app's follower
(`YouTurnGuidanceService`) keeps nothing: each fix it takes the nearest point of the whole path, and
where two legs of the path come near each other, the one whose heading matches the tractor's (pure
pursuit); a planner turn completes by the tractor's progress along it, looked for a little ahead of
the last, which catches up within a fix or two (2.3b). In the app's pipeline on corpus fields
(`PlannedTurnFollowingTests`, `PlannedManualTurnTests`), with pure pursuit and with Stanley: two
manual turns in a row are each driven to their end; a turn joined 17 m along its path is driven to
its end, not complete at once; a turn over its own line (Tapada, a 3 m rig skipping one pass), backed
up 7 m at a quarter, half and three quarters of its length, is not dropped and lands on its pass.
None failed, so nothing was changed: the tests hold it.

**2.5 The operator's words.** Every reason through `YouTurnEffects.TellOperator`, in `en.json`.
The data for the warnings work is offered; the warnings are not built here.

Built in three steps, each its own change: (a) Max Turn Length as the operator's setting, (b) every
reason in `en.json`, (c) the open points of the walks (the moves by hand with nothing said, the
landing 17 degrees off).

*2.5a, Max Turn Length* (built). A U-turn setting (`GuidanceConfig.MaxTurnLength`, installed at 400 m,
`TurnSettings.DefaultMaxTurnLength` the same constant): saved with the tool profile beside the other
U-turn settings (a file without it reads the default), in the Config frame and on the U-turn page as
"Max Turn Length", shown only when the host runs the planner (the Hello frame's planner bit, the
`fs-no-planner` class), refused out of 10 m to 10 km with the reason (`VehicleToolLimits`), in the
bug report's settings. The planner's inputs take it, and a change makes a new planner. A turn longer
than the setting is refused naming it and the length needed (`PlannedTurnTests`).
Its test found that the operator was told the nearest candidate's reason ("no turn fits", a stretch
with no turn at any length) when every other was refused only for Max Turn Length: the setting was
never named. When no candidate has a turn and one was refused only for its length, the operator is
now told that, with the shortest length needed, so the setting is raised or the end driven by hand;
else the nearest candidate's reason, as before.

*2.5b, the operator's words* (built). What the planner tells the operator is made with `OperatorText`
(`AgOpenWeb.Models`): sentences, each a literal template with named values (a length in metres).
`Tools/i18n-extract.py` collects the templates from the C# code into `en.json`; the toast carries
the sentences and values, and the page translates each sentence and shows a length in the operator's
units (`js/operator-text.js`). Every refusal reason (`TurnRefusal.Text()`) and every message of the
planner's automatic and manual turns is in `en.json` (`PlannerWordsTests`: both fail with `en.json`
as before); the page's side runs under node (`OperatorTextPageTests`). The present method's messages
are not: they go with it (2.7). The data for the warnings work is the planner's place on the stretch
(`Place`: where the stretch ends ahead and what ends it), already given each fix (2.2).

*2.5c, the open points of the walks* (built). The sample walk through the pipeline (47 cases) was walked
again with each move by hand marked told or not: 3 came with nothing said (the 2.5a and 2.5b changes took
two), and the landing 17 degrees off did not come back (no turn breaks a rule). Two faults, each held by a
test that failed before (`PlannedTurnTests`):
- AutoSteer engaged past where a stretch ends was never told: no end is asked there. On G13 the tractor was
  put past pass 70's last half metre, 2 m from the fence; on Tapada in the gap pass 92's first stretch
  leaves at an obstacle, with the next stretch's turn planned 205 m on (the obstacle driven into on
  AutoSteer of 2.3b). Past the last stretch, or in a gap that the fence or an obstacle crosses ahead of
  the tractor, the end behind is now told once, naming what ends it. A gap the pass stays in the field
  through is not (it is only nearer the fence or an obstacle than the U-turn distance), nor one the tractor
  is out of the field in, driving in (J5's notch).
- An end told with no turn stayed told after AutoSteer went off (Quinta Torta: told in the gap before an
  obstacle, driven round by hand, AutoSteer on again on the same stretch, nothing said at its end). With
  AutoSteer off an end told is forgotten, so it is asked again and told again if there is still no turn.

**2.6 The pipeline walk.** The spike's walker (the real `GpsPipelineService`, a bicycle model)
written again as a test tool, and held against the plain walk of 1.1 field by field. A difference
between the two is a fault of the wiring or of following, by construction. Big runs on spot.

*Built.* `PipelineWalk` (the walk of 2.3b's figures, which walked the present method for Phase 1's
comparison) walks a field of the corpus through the app's pipeline with the planner switched on;
`WalkComparison` finds the first step where it parts from the plain walk (`PlainWalk`, each walk now a
list of steps: a turn or a move by hand, from which stretch onto which). The two have one operator: told
there is no turn, they take over as the tractor leaves the stretch it was told of (at once when it is on
none), and the nearest stretch not worked is measured from that stretch's end; the stretches a turn leaves
and lands on are worked. On the sample, making the walks agree found only faults of the walk tool (an operator who took
over on the wrong stretch, a stretch turned off within 5 m left unworked), none in the app.
- *The one difference the walks are built to have*: where a turn is asked from. The plain walk asks from
  exactly where it landed or was put; the app asks from where the tractor is when it asks, at the end of a
  turn's lead-out (10 m along the pass it lands on) or a metre into a stretch it was put on. The plain
  walk's turn, asked again from where the app asked, is refused there: on the sample 7 times "No turn fits"
  (the plain walk's turn left 2 to 6.5 m after its landing or entry, before the app could be there) and
  once "No turn was found in the time allowed" (Tapada, a turn round an obstacle found from 0, 5 and 10 m
  along and not from 1 or 6: the search's budget is on the edge there).
- *The sample* (47 cases, one in 119): 39 fields take the same steps, 8 are explained, none is open; 3,205
  turns to the plain walk's 3,206, 506 moves by hand to 503, none with nothing said, no turn breaks a rule.
- *Once, under load*: G08 parted once in two runs of the sample (the walks side by side on all of runner's
  cores) and never in seven walks alone. No shared state or wall-clock rule that could change a walk was
  found. An open difference is now walked again, alone, and one that does not come back is reported apart.
- *The whole corpus* (5,536 cases, 47 minutes on a 64-thread spot instance, 2026-12-07): every field done;
  328,791 turns to the plain walk's 329,153, 40,448 moves by hand to 40,151. 4,500 fields take the same steps
  as the plain walk; 621 part where the app asked from (495 "No turn fits", 121 "No turn was found in the
  time allowed", 5 "too near the end"); **415 are open**. Each open field was to be walked again alone: the
  first 28 parted the same way again (the walks are repeatable; the rest were not walked again, hours on one
  thread: now only the first 20 open fields are, `WALK_AGAIN` for another number). 104 turns break a rule (none on the sample), and 186 moves by hand came with nothing said.
- *Open, from the corpus* (where each open field first parted from the plain walk; to be taken up one by one,
  each fault a failing test first):
  - *Faults, it seems* (about 85): the tractor on AutoSteer drove onto an obstacle (33) or out of the field
    (44, 24 of them with nothing said), or AutoSteer went off "past end of curve" (9).
  - *Another way over the field, it seems* (about 270): a turn from the same stretch onto another pass (146),
    a turn where the plain walk had none and went by hand (101), another stretch of the same pass (5). The
    guess, not yet looked at: the app and the plain walk count other stretches worked (the app from the
    coverage map and its driving, the plain walk from its own list), so the planner's candidates come in
    another order. To be judged by what the field comes to (moves by hand, ground left, turns that break a
    rule), not by the step.
  - *Not yet sorted* (about 60): the plain walk turns and the app tells "no turn" (30), or both go by hand
    from other stretches after the app was refused a turn (43, some counted above).
  - *The 186 moves with nothing said*: AutoSteer off for "the dual antenna heading is off the direction of
    travel" (118: the app's rule or the walk's bicycle model, to be found), out of the field on AutoSteer
    (56), "past end of curve" (7), a turn not done in a kilometre (1).
  - *The 104 turns that break a rule*: not yet looked at.
  Phase 2's "the pipeline walk and the plain walk agree, or each difference is explained" is not met.

**2.7 The switch-over.** In its own changes, after the proof below: the switch on by default; then
the present builder removed (`YouTurnCreationService`, `PassEnds`, `PassSeatWall`, `TurnLanding`,
the landing checks in the pathing service) with the tests listed in 1.8; `Docs/UTURN.md` written
again as the planner's rules.

*The switch, built (2026-12-12; the maintainer: the planner is the default and the old turn system hidden).* The
switch is turned round: the planner makes the turns, and `AGOPENWEB_FEATURES=oldturn` (`SwitchedFeature.OldUTurn`,
not in `all`) is the way back until the present builder is removed; `planner` in the list is ignored. The page
hides the old method's settings (turn style, Smoothing: `fs-oldturn`) and shows the planner's, and the U-turn
indicator draws one glyph. `system_info.txt` of a bug report says which method runs. Found on the way: a profile
that still held K-turn ended a planner turn when the tractor reversed in it (the follower's K-turn rule), and the
test of backing up mid-turn had held nothing since turns are straightened (no turn crossed its own line, so it
was inconclusive). A planner turn now has no style, and the test takes any turn, with each saved style.

*The first harness round with the planner (2026-12-12).* The scenario rigs each list their own services and none
had the planner: it is registered in all eleven as in `BackendServices`. The field jobs then found, each held by a
test that failed before:
- *The planner was made again after every turn.* The app gives the cycle the headland line with every sync of the
  guidance state, the cycle kept a new copy each time, and the link compares the headland by reference. With the
  planner went the passes driven; J1 (Olival, 17 passes) made 37 turns over the same ground until its time ran
  out. The cycle keeps its list when the same line is given again.
- *With a headland the map never said a pass was worked.* A stretch runs to the turn line, through the headland,
  where the sections are off: 14 m at each end of every pass on a 16 m headland, more than the landing room. So
  only this planner's own driving counted, against the rule of 2.3a (ground worked by hand and in an earlier
  session counts). A stretch's worked part is what lies inside the headland line (`ITurnPlanner.WorkedPart`,
  found as the planner is made, off the cycle), and what may be left is the landing room or half of that part.
- *The Extension* (the landing room) was not among what the link compares: changed, the old room stayed until
  something else changed.
- *The planner was kept after the field closed* (the working day: the heap). The service kept the last planner
  made, to hand its distances to the next; with no inputs there is no next.
- *The planners with one setting changed* (for the hints at an end with no turn) each worked out the field's
  distances again: they share the planner's.

*Rounds 2 to 6 (2026-12-12), and what was settled with the maintainer.* The last round, the planner against
`develop`: 15 new findings, all in the job harnesses; the eleven harnesses with no U-turn unchanged; the old
method's "field left" at the end of a job (6.3 to 63.8 % of the field) gone in four.
- *With nothing to turn onto, the field is done.* The order ended with "ground left" where what was left was
  pieces of a pass further off than they are long, or too short to land on, at the end of some twenty jobs. The
  planner ends as it always does, "End of field reached"; the operator is not told of the pieces (talk of little
  pieces only confuses). On Baetas with a 7.98 m drill that is 4 % of the field.
- *A turn that lands inside the cultivated area is a limit, not a fault.* At a slanted or stepped end the turn
  leaves its pass early and lands further along the next one; with a headland that can be inside the worked
  ground, and the implement is still coming onto its line for the first metres (Olival, one or two turns in a
  field; up to 4.9 m beside the pass at the hand-back with a trailed mower). How fast it settles is the
  steering's, not the turn's. Not changed: perfect is not to be the enemy of good. It goes on the limits page.
- *The heap over the day was not growth.* The coverage map keeps its arrays after a field is closed; the reading
  is the size of the field closed last, and the two sides of the round ended in different fields. The table of
  turns fills while the tractor stands, to an end (15.6 MB on Tapada da Casa at 3 m), and goes with the field.
- *What is left is the harness's model* (issue #1077): its operator stops the job at the first turn refused,
  where the planner's rule is that the field gets worked; it runs 50 times faster than the planner's clock; and
  some of its measures fit the method before (a turn's late end, the exit at the hand-back).
- *Open:* AutoSteer off and on half way round a turn (the tractor goes back onto the pass it left and drives it
  again), and the one spot of double spraying on four Olival jobs, which the harness does not place.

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
- **Pivots**: a pivot's circles are passes of the table, as a closed track's rings are (1.3). A
  ring that can be driven all the way round has no end and no turn is made from it, as today.
- **Max Turn Length counts the whole turn, in metres**: what the operator sees on the map. A low
  value refuses every turn of a wide tool at a high skip (a 21 m tool skipping 10 passes has a
  plain turn of over 230 m), so the refusal names the setting and the length the turn needs.
- **A pass that meets an obstacle is driven round it.** Where a stretch ends at an obstacle that
  is not drive-through and the pass goes on beyond it, the next stretch is the rest of the same
  pass, reached by a turn round the obstacle, in every mode; the next pass only when no such turn
  is found, and then with its reason. It is what a driver does at a pole, and it asks nothing new
  of the search: a landing on the same pass, the same way. (The round's largest loss, J2: the
  spike turned onto the next pass and left what lay beyond, half the field.) The job harness's
  obstacle fields expect the present method (through the obstacle, sections closed); their
  expectation is written again on purpose, with Phase 2.
- **The field gets worked, one way or another** (the maintainer, 2026-12-04: nobody leaves ground
  unworked that they can reach by hand, or by a long turn they agreed to). What follows from it:
  - *A refused turn is not the end.* The order (1.7) gives the mode's next pass first, then the
    mode's further passes on that side, nearest first, never one that skip mode leaves out; the
    operator is told only when none of them has a turn, with the reason for the nearest.
  - *What is beyond Max Turn Length is said as that*: the turn's length and the setting, so the
    operator raises the setting or drives there. It is not "the field is done".
  - *After a drive by hand the work goes on.* Wherever AutoSteer is switched on again, the planner
    answers from there with what is still unworked (Phase 2: the drive's state outlives a
    hand-over).
  - *It is measured that way.* The spike's walker and the job harness stop at the first "take
    over", so they count a refusal as everything after it lost (the 2 to 3.5 % for a 250 m limit
    is that). The plain walk goes on by hand, to the nearest stretch not worked, and reports the
    ground the planner worked before any hand move, the moves by hand, and what no one could
    work. Phase 1's measure of a setting or a rule is the first two, not ground "lost".
- **Max Turn Length's default is 400 m** (the maintainer, 2026-12-04), from the spike's full run
  (181,000 turns: half under 34 m, 99 % under 136 m, 99.9 % under 247 m, the longest 368 m). It
  refuses nothing the spike made; the operator lowers it.

## Open

- **Curves on two machines** (1.9): a curve's pass lines differ in the last bit between macOS
  and Linux, because `CurveProcessing` uses the system's sine, cosine and arctangent; one turn in
  some 300 on curves then differs between the two (both good turns). The cure is for that code to
  use `PlannerMath`'s functions (moved to the models): a change to code the guidance shares, so
  the maintainer's to decide. It matters when a turn made on a tractor is asked again at a desk.
- **A manual turn with no field** (from the present tests, 1.8): the present method makes one;
  the planner is made for a field. Until 2.7 the present manual turn answers there (2.3c); what answers
  once the present builder is removed is still to be decided.
- **A manual turn's answer has under a second** (2.3c): the turn leaves the pass 2 m ahead of where it
  was asked, so at 9 km/h the planner's worker has some 0.8 s to answer before the tractor is past it
  (then it is asked again, three times at most). The Pi check of "Phase 2 is done when" measures the
  manual turn's answer too; if it is late there, the turn is asked from where the tractor will be.
- **The harness's "back on the pass"** means the pass landed on, not any pass line; and a turn far
  longer than the plain turn is a finding of its own. Harness changes, made with Phase 2.
