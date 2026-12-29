# The wide U-turn along the turn line (#1273)

**Status:** Agreed 2026-12-29. Step 1 (measure, no code change) done the same day: its figures are below. Step 2 next.

AgOpenGPS makes a wide turn when the pass it turns onto is more than twice the U-turn radius away
(a skip, or an implement wider than that): a quarter circle out of the pass, then along the turn
line, then a quarter circle into the next pass (`CYouTurn.CreateABWideTurn` /
`CreateCurveWideTurn`, chosen where `turnOffset > youTurnRadius * 2.0`). The turn line is the
boundary moved in by *Distance from boundary*, so the operator chooses how far from the boundary
the long part of the turn runs. With it at half the tram width, a sprayer's wheels stay on the
headland tram line through the turn.

The planner takes the shortest turn the rules allow, and cuts across where the turn line bends.
The method before the planner had AgOpenGPS's wide turn (`Docs/UTURN.md`).

This plan changes the planner's turns. The planner decides in ways that touch each other, so the
plan is made to change as little as it can, and to show what it changed.

## What is wrong, as far as it is known

From the code and from the tram case of #1127 (one field, a 20 m sprayer, radius 6 m; 46 turns
between neighbouring passes). Written before step 1; what step 1 measured is under
"Step 1: what was measured", and it corrects the first point: straight ends need the turn too.

- **On a straight end** the planner's ordinary turn should already be the wide turn: both arcs
  touch the same turn line, and the straight between them is that line. The tram case fits: on
  ends a degree or two off square, 32 of 44 turns leave the tram lines, by 2 to 9 m of the turn
  and at most 1.3 m further off than a turn rounded at the radius. Where a turn may land is
  stepped (0, 2, 4 m in from the end), which is one cause to look at.
- **Where the turn line bends between the two passes** (a corner, a curved fence) the planner cuts
  across: in the case's north-east corner it drives 29 m where the way along the lines is 62 m.

## Decided (2026-12-29)

1. **A turn that cannot go along the line falls back to today's turn.** Where the turn along the
   line breaks a rule (an obstacle, a hard fence, longer than Max Turn Length), the search's turn
   is given, as now. The operator is not left without a turn.
2. **Corners of the turn line are rounded at the U-turn radius.** A turn never bends tighter than
   the radius, here too. At a corner of angle a the turn runs inside the line by up to
   r (1 - sin(a/2)): 1.76 m at 6 m and 90 degrees.
3. **No setting.** Every turn onto a pass more than twice the radius away gets it, as AgOpenGPS.
4. **This plan is written down first**, before any code.
5. **A hard fence is in scope** (decided after step 1). With a hard fence the implement stays
   inside the fence, so the tractor cannot drive on the turn line where the implement reaches
   further than *Distance from boundary*: every wide turn there is off the line, and a candidate
   on the turn line would always fail and fall back. There the turn follows the line the rig can
   drive: the turn line, or further in where the implement needs it. AgOpenGPS has no hard fence;
   this is the same outcome (the long part of the turn along the edge) under AgOpenWeb's rule.

## The design: a candidate, not a cost

For a turn onto a pass more than twice the radius away, the turn along the line is built directly:
an arc out of the pass onto the turn line, the turn line with its corners rounded at the radius,
an arc into the next pass. It is then checked by the rules every turn is held to
(`TurnSearch`: the rig fits at every pose, forward only, no tighter than the radius, the landing
room, Max Turn Length, the judge's rules). If it passes, it is the end's turn. If not, the search
runs as it does today.

Why this way:

- **No cost is touched.** The body cost, the cost of turning beyond the plain turn and the most
  swing out stay as they are. A changed cost changes every turn in the corpus a little, and what
  it changed cannot be told from what was meant.
- **A turn of twice the radius or less takes the path through the code it takes today.** The
  tests can show it: the same answer, point for point.
- **With a hard fence** the line followed is the nearest to the fence the rig may be (decision 5):
  the same candidate on another line, checked by the same rules.
- **Near obstacles the planner's own turns stay.** The candidate fails the rig's fit there, and
  the search finds its way round, which AgOpenGPS does not.
- The manual turn is not changed: AgOpenGPS's is not a wide turn either.

What it does change, on purpose:

- At a corner the turn leaves its pass earlier and is longer, as AgOpenGPS's. More of the pass
  there is left unworked.
- Everyone who skips passes gets these turns, not only a sprayer.
- A turn the tractor has already passed the start of (`TurnRequest.NotBefore`) is searched as
  today: the candidate is the end's turn only.

Not in this work: reading the tram lines themselves (#1127, an enhancement).

## Steps

Each step ends with its figures written into this file. A gate that fails stops the work for a
decision; nothing is tuned past it.

1. **Measure, with no change to the planner.** For every wide turn of the corpus and of the tram
   case: how far it runs from the turn line, and for how much of its length. Sorted by straight
   end, bend and corner, by rig, by mode. This sizes the fault, says whether the straight ends
   need anything at all, and is the baseline for step 3. The tram case comes in as tests (from
   the branch named on #1127).
2. **Build the candidate**, with unit tests of its own: square, slanted, bent and corner ends;
   left and right; a skip; a curve track; a trailed tool; a hard fence; an obstacle on the line
   (falls back). Each turn judged clean by `TurnJudge`.
3. **Regression**, below.
4. **In the app:** a harness round, the hot-path budgets, the planner's time on the Pi 4B, then
   the maintainer's drive on the HAT unit with a sprayer's settings and with a skip.

## Step 1: what was measured (2026-12-29)

On develop cf77f63e, no change to the planner. `EveryTurnOfTheCorpusTests` asks every turn of the
corpus (each stretch end, both sides, the pass one, two and three over; five rigs, the fence soft
and hard) and writes a line for each: 1,730 planners, 1,123,644 turns asked, 53 minutes on one
64-thread spot instance. `Tools/turns-summary.py` counts them.

- Turns given: 979,041 of 1,123,644 (87.1 %). Refused: no room to land 63,289 (5.6 %), no turn
  fits 53,101 (4.7 %), budget spent 26,487 (2.4 %), not reachable 1,611 (0.1 %), longer than Max
  Turn Length 109, no turn a driver makes 6.
- Wide (the pass more than twice the radius away): 296,806 asked (26.4 %), 235,466 given
  (79.3 %), 207,056 of them between two fence ends.

A wide turn is **off the line** when its middle (the points further than the radius to the side of
both passes) runs more than 1 m deeper in the field than the turn line. The line between the two
passes is sorted by how far it bends from the straight between their ends on it.

| Fence | The turn line between the passes | Wide turns | Off the line | Median depth | 90th |
|---|---|---|---|---|---|
| Soft | straight (a slanted end too) | 79,915 | 61,108 (76.5 %) | 1.6 m | 4.3 m |
| Soft | bends 1 to 3 m | 6,445 | 5,377 (83.4 %) | 1.9 m | 4.7 m |
| Soft | a corner, or bends over 3 m | 15,129 | 14,767 (97.6 %) | 5.2 m | 14.0 m |
| Soft | bows in (a bay) | 6,512 | 6,153 (94.5 %) | 6.5 m | 29.0 m |
| Hard | straight | 53,852 | 53,835 (100.0 %) | 7.8 m | 14.0 m |
| Hard | bends 1 to 3 m | 23,850 | 23,817 (99.9 %) | 7.8 m | 12.0 m |
| Hard | a corner, or bends over 3 m | 16,551 | 16,517 (99.8 %) | 13.1 m | 21.5 m |
| Hard | bows in (a bay) | 4,802 | 4,795 (99.9 %) | 14.0 m | 29.0 m |

What it says:

- **Straight ends need the turn too.** Three wide turns in four are off the line there, mostly by
  a metre or two: many ends are slanted, and the planner's turn goes square across where
  AgOpenGPS's follows the slant.
- **At corners and bays** nearly every wide turn is off, by 5 m and more.
- **With a hard fence** every wide turn is off the turn line, as it must be (decision 5). These
  figures are against the turn line; step 2 measures the hard fence against the line the rig can
  drive.
- **The tram case** (#1127, now `TramLineCaseTests`): 46 turns made, 34 of them leave the tram
  lines, 6 refused.

The baseline for step 3 is this run: each line has a print of the turn's path, so the same run on
the changed planner shows every turn that moved. 826,838 of the lines are narrow turns, which may
not. Both sides are run on the same kind of machine.

## Regression

Before and after are the same commit of develop with and without the change, run the same way
on the same machine. Every figure is given as the raw change and as its share of the total.

| Check | What it shows | Where |
|---|---|---|
| Narrow turns are the same (`EveryTurnOfTheCorpusTests`, `Tools/turns-summary.py` with both folders) | Every stretch end of the corpus whose turn is twice the radius or less: the answer before and after, point for point | spot (53 minutes) |
| The corpus walked (`PlannerWalkTests`, every case) | Turns made, moves by hand, refusals by reason, pass left unworked, turn length, how far from the turn line | spot (some 7 h of processor time) |
| The judge | No rule broken by any turn that was not broken before | the same run |
| The corpus through the app's drive (`PipelineWalkTests`) | Moves by hand, and those with nothing said; the plain walk and the pipeline's still agree (`WalkComparison`) | spot |
| The tram case | Of its 46 turns, how many leave the tram lines (32 today), the corner too | runner |
| The method before the planner | The candidate against `CreateCurveWideTurn` on the same ends, as a stand-in for AgOpenGPS: the greatest distance between the two paths | runner |
| What AgOpenGPS did (`AgOpenGpsDrive`) | The planner still does at least what AgOpenGPS was seen to do on those fields | runner |
| A harness round, base against fix | The rest of the app: fields, jobs, vehicle and tool, a working day | spot (`spot-round.sh`) |
| Hot-path budgets | Nothing new on the GPS cycle or the control tick | CI |
| The planner's time | An answer on the Pi 4B takes no longer; the candidate needs no search, so the wide ends should be quicker | the Pi 4B |

**Gates.** Any of these stops the work:

- a narrow turn whose answer differs;
- a turn that breaks a rule it did not break before;
- more moves by hand than before, on any rig or mode;
- a move by hand with nothing said that was not there before;
- the pipeline's walk and the plain walk no longer agreeing where they did;
- a harness finding that the base does not have.

The spot runs keep their results off the instance as they are written (an instance can be
reclaimed), under `/Volumes/Storage/harness-out/`.

## Open

- Where exactly the line the rig can drive lies with a hard fence (an implement to one side, a
  trailed tool that swings), and the measure of a turn against it.
- A corner the candidate cannot round within the rules, with a shorter turn across found by the
  search: the fallback is decided (1 above); whether the operator should be told the turn does
  not follow the line is not.
