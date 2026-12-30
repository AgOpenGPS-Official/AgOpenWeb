# The wide U-turn along the turn line (#1273)

**Status:** Agreed 2026-12-29; built, measured and driven on the HAT unit 2026-12-30. The figures of every step are below.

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
6. **The long way round is not taken** (decided on the first candidate's figures: 346 turns over
   1.5 times as long, the worst 6.5 times, round bays). Where the turn along the line is more
   than 1.5 times as long as the search's turn, the search's turn is given. The search is run for
   the comparison only where the turn along the line is over 1.5 times the plain turn.
7. **The planner cannot defy physics.** Where a pass ends in a corner of the line, or two legs of
   the line are nearer than twice the radius, no tractor can drive the line there: the turn
   joins it at the first place a bend at the radius reaches it. This is a stated limit
   (`Docs/UTURN.md`), not a fault to be worked on.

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
- A turn the tractor has already passed the start of (`TurnRequest.NotBefore`) gets the turn
  along the line too, from where the tractor is (changed in step 2: the turn would otherwise
  change its shape when it is asked again from further up the pass).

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

## Step 2: the candidate as built (2026-12-29)

- **The line** (`EdgeLine`): the fence moved in by *Distance from boundary* and its corners
  rounded at 1.05 times the radius, a point every 0.5 m. With a hard fence there are four, tried
  in order: the implement's reach to the side further in, then 1, 2 and 4 m more.
- **The turn** (`TurnSearch.AlongTheEdge`): the first place on the pass a bend at the radius
  reaches the line from, the line, the last place a bend leaves it onto the next pass. It is the
  path the search already builds round obstacles (a kept line), so every rule is checked by the
  code that checks every other turn. `Report.FoundAt` is 0 for it.
- **A switch for the measurements** (`SearchOptions.AlongTheEdge`, on; no setting for the
  operator): the same build gives the base. With it off, all 1,123,644 answers of the corpus are
  those of develop.
- **The measure** (`EveryTurnOfTheCorpusTests.OffTheLine`): the metres of a turn that are not on
  the pass it leaves, on the pass it lands on, on the line, or a bend at the radius between
  them. The first measure (the distance of the turn's middle from the line) read every slanted
  end and every tip of a field as off.
- **Tests:** `WideTurnAlongTheEdgeTests` (a slanted end, a cut corner, a narrow turn the same
  point for point, a hard fence, an obstacle on the line, the long way round a bay, the line
  itself). The tram case's "asked" test for passes 5 and 6 runs; four of its 46 turns leave the
  tram lines (34 before), all four at places a 6 m radius cannot follow (decision 7; said to the
  reporter on #1127).

**Every turn of the corpus, before and after** (1,123,644 stretch ends; the same build with the
wide turn off and on, one spot machine, 2026-12-29):

| | Before | After | Change |
|---|---|---|---|
| Answers with the wide turn off that differ from develop's | | | 0 of 1,123,644 |
| Narrow turns that differ | | | 0 of 826,838 |
| Turns that became a refusal | | | 0 |
| Turns given | 979,041 | 980,855 | +1,814 (+0.19 %) |
| Wide turns given | 235,466 | 237,280 | +1,814 (+0.77 %) |
| Wide turns between two fence ends that leave the line | 154,226 of 207,056 (74.5 %) | 11,562 of 208,734 (5.5 %) | -142,664 |
| Length of the turns that changed, at the mean | 45.3 m | 47.1 m | +1.8 m (+3.9 %) |
| Pass left unworked by them, at the mean | 13.8 m | 13.6 m | -0.2 m |

- The 1,814 new turns were refusals: 1,529 `BudgetSpent`, 275 `NoTurnFits`, 9 `NoRoomToLand`,
  1 `NoTurnADriverMakes`.
- 198,232 of the 208,734 (95.0 %) run along the edge; the other 10,502 are the search's (a rule
  broken on the line, or the cap). By the line between the two ends: straight 98 to 99 %, a bend
  or a corner 87 to 98 %, a bay 51 % (soft fence) and 79 % (hard).
- Of the 11,562 that leave the line, 9,810 are the search's. The other 1,752 run along the edge
  and read 0.6 m or less off (0.1 m at the median): the measure's own points, not the turn.
- Of the 197,051 turns that changed, 3,008 (1.5 %) are over 1.25 times as long and none over
  1.5 times (the cap).

**The corpus walked, before and after** (`PlannerWalkTests.The_whole_corpus`, 5,536 fields;
develop at the branch point against the candidate, one spot machine, 2026-12-29). No rule broken
and no fault on either side; every field is done with no stretch left.

| | Before | After | Change |
|---|---|---|---|
| Turns made | 328,742 | 329,020 | +278 (+0.08 %) |
| Moves by hand | 40,590 | 40,312 | -278 (-0.68 %) |
| Fields with no move by hand | 629 | 636 | +7 |
| Moves by hand onto a stretch no turn may land on | 25,032 | 25,021 | -11 (-0.04 %) |
| Pass driven | 85.5 % | 85.6 % | +0.1 points |
| Pass driven before the first move by hand | 38.8 % | 39.0 % | +0.2 points |
| Turn length, median / 99 in 100 / longest | 33 / 168 / 400 m | 33 / 173 / 400 m | 99 in 100: +5 m (+3.0 %) |

- Moves by hand fall on every rig (3 m: 17,065 to 16,978, -0.51 %; 6 m: 10,039 to 9,990,
  -0.49 %; 12 m: 7,538 to 7,493, -0.60 %; 21 m: 5,948 to 5,851, -1.63 %), with both fences
  (hard -216, -0.97 %; soft -62, -0.34 %) and in every mode (normal -43, alternate -71, skip
  -91, snake -73).
- By the reason said: "No turn fits" 8,507 to 8,373 (-134, -1.58 %), "No turn was found in the
  time allowed" 2,198 to 2,085 (-113, -5.14 %), too little room to land 20,975 to 20,932 (-43,
  -0.21 %), "too near the end of the pass to start the turn" 1,866 to 1,875 (+9, +0.48 %).
- A walk takes another way through the field once one turn differs, so single fields move both
  ways: 249 have fewer moves by hand and 38 have more (48 moves between them; the most is 7, on
  a field of 185, where the passes it came to in another order had less room to land).

**The corpus through the app's drive, before and after**
(`PipelineWalkTests.The_planner_through_the_pipeline_on_the_whole_corpus`, 6,920 cases with the
36 m rig; the same pair of sources, built Release, both sides at once on one spot machine,
2026-12-30). Every field is done on both sides.

| | Before | After | Change |
|---|---|---|---|
| Turns made | 328,928 | 329,154 | +226 (+0.07 %) |
| Moves by hand | 53,388 | 53,161 | -227 (-0.43 %) |
| Moves by hand with nothing said | 0 | 0 | 0 |
| Turns abandoned | 0 | 0 | 0 |
| Turns onto worked ground | 14 | 13 | -1 |
| Pass driven on AutoSteer | 52,957 km | 53,021 km | +64 km (+0.12 %) |
| Stretches never driven (under 5 m of them) | 4,081 | 4,138 | +57 (+1.40 %) |
| Turns the walk's judge faults | 781 | 771 | -10 (-1.28 %) |
| Cases with the plain walk's steps | 3,156 | 3,287 | +131 (+4.15 %) |

- Moves by hand fall on all five rigs (3 m -60, 6 m -22, 12 m -48, 21 m -76, 36 m -21), with
  both fences and in all four modes.
- The walk repeats closely: the same source built Debug and Release differs by 5 moves by hand
  and 5 stretches never driven over 1,616 cases, so the changes above are the candidate's.
- **Stretches never driven, +57** (124 cases up by 158, 81 down by 101). Such a stretch is one a
  turn lands on and a turn leaves with under 5 m between the two: develop has 4,081 of them. The
  205 cases where the count moved, walked again with each such stretch written out: 210 are new
  and 149 are gone (704 on both sides), half of them 31 m long or less. Of the 210, 151 were left
  by hand before and are left by a turn now (G20 endbay, 21 m, hard fence: pass 4, 85 m, was
  driven to its end and left by hand; the turn it now has leaves 43 m before the end, the
  landing is 39.5 m in at the other, and 2.2 m are driven). The 1,814 turns that were refusals
  leave 25.8 m of their pass unworked at the mean (21.0 m at the median; 355 over 40 m), against
  13.6 m for the turns that changed.
- **In metres the field is worked more:** pass not driven falls from 9,287.2 km to 9,222.8 km of
  62,244 km (-64.4 km, -0.69 %); 3,547 cases have more pass driven and 384 less. In the 205
  cases it rises by 0.7 km of 1,556 km.
- **No limit** (decided 2026-12-30: it does more harm than good). Measured: (a turn along the edge that leaves more than 20, 30 or
  40 m unworked given only where the search has a turn too; the 205 cases, 200 others, and the
  plain walk's one case in 13). At 20 m it takes back 12 of the 57 stretches and gives back 26
  of the 131 moves by hand saved; the 200 other cases do not move. A limit in metres falls on
  the wide rigs beside a hard fence, where every turn leaves that much (36 m, hard: all 279 new
  turns leave over 20 m).
- **Turns faulted after and not before: 6** made on both sides (3 the other way). All six were
  run alone and none is the turn's fault: a turn is triggered on the cycle the one before it
  completes, or within a few metres of it (the next turn leaves the pass where the last one
  landed), the walk takes the two for one turn and judges the first path against the second's
  pass ("the path ends 21.00 m beside pass 4"). It is the walk's bookkeeping, and the kind
  develop is faulted 781 times for.
- **Cases with the plain walk's steps before and not after: 23** (154 the other way). 21 have
  one of the walk's own explanations (the app asks from where the tractor is, the plain walk
  from the end, and one of the two is refused: the classes 3,610 cases have on develop); 2 were
  open (develop has 1,801 open and the candidate 1,788) and were walked alone:
  - `G15 neck|Curve bow|12m-r8|hard|snake`: the app says "End of field reached" with the neck's
    passes (-5 to -17) not driven, and the walk drives them by hand. It is right to: every
    stretch left lies wholly in the headland (the neck is narrower than two headlands), which
    is not ground to work (#1145), and nothing else is left. The plain walk reached the neck in
    another order, with work still left elsewhere, and turned there.
  - `I17 endbay|AB 175 deg|36m-r10|hard|alt1`: beyond the planner's limits, a 36 m rig on a
    field that small (4 turns, 8 moves by hand); which pass gets a turn follows searches that
    ran out of time.

**Against the wide turn of the method before the planner** (one case in 29 of the corpus, 239
cases, each walked through the app with the old method and with the planner; the 785 wide turns
both make between the same two passes on both sides; the greatest distance of the planner's path,
where it is off both passes, from the old method's; 2026-12-30):

| | Before | After |
|---|---|---|
| At the median | 1.44 m | 0.28 m |
| 9 in 10 within | 10.72 m | 2.46 m |
| Within 1 m | 257 (32.7 %) | 690 (87.9 %) |
| Within 2 m | 456 (58.1 %) | 702 (89.4 %) |
| Over 5 m apart | 146 (18.6 %) | 67 (8.5 %) |

- The far end does not move (99 in 100 within 164 m on both sides). Of the 67 still over 5 m
  apart, the old method's turn is over 1.5 times as long as the planner's in 39 (139 m against
  77 m at the mean of the 67) and the planner's the longer by that much in 4. Not looked at one
  by one.

**The harness round** (the change against develop at its base, all eleven harnesses, 18
comparisons, spot, 2026-12-30): 17 with nothing new. The update harness failed on both sides, on
faults of the old releases it installs (v26.7.2 writing a profile that disagrees with itself and
failing to write `appsettings.json`; v26.7.1 not coming up, 5 times on the base and once with the
change); not rerun.

**Planner time** (`PlannerCostTests.What_the_planner_costs`, 906 searches, on a Compute Module 4
(the Pi 4B's processor) beside the running service, Release, run twice with the same picture;
the first run's figures, ms; 2026-12-30):

| | Before | After |
|---|---|---|
| Every search, half under | 27.48 | 28.40 (+0.92, +3.3 %) |
| Every search, 9 in 10 under | 51.20 | 56.39 (+5.19, +10.1 %) |
| Every search, 99 in 100 under | 738.17 | 758.75 (+20.58, +2.8 %) |
| A turn on an AB line, open field, half under | 10.51 | 14.36 (+3.85, +36.6 %) |
| A turn on an AB line, with obstacles, half under | 27.15 | 21.95 (-5.20, -19.2 %) |
| No turn, refused without a search, most (17 with obstacles on an AB line) | 0.92 | 206.53 |
| The whole run | 57 s | 61 s (+4 s, +7 %) |

- The along-the-line turn is tried before a refusal that took no search: under a millisecond
  became 8 ms for 9 in 10 and 207 ms at the most (214 ms in the second run).
- The slowest searches are the same five on both sides, 0.9 to 2.7 s, all ended by the budget
  or near it; the change does not add to them.

## Regression

Before and after are the same commit of develop with and without the change, run the same way
on the same machine. Every figure is given as the raw change and as its share of the total.

| Check | What it shows | Where |
|---|---|---|
| Narrow turns are the same (`EveryTurnOfTheCorpusTests`, `Tools/turns-summary.py` with both folders) | Every stretch end of the corpus whose turn is twice the radius or less: the answer before and after, point for point | spot (53 minutes) |
| The corpus walked (`PlannerWalkTests`, every case) | Turns made, moves by hand, refusals by reason, pass left unworked, turn length, how far from the turn line | spot (11 minutes built Release, an hour built Debug) |
| The judge | No rule broken by any turn that was not broken before | the same run |
| The corpus through the app's drive (`PipelineWalkTests`) | Moves by hand, and those with nothing said; the plain walk and the pipeline's still agree (`WalkComparison`) | spot (128 cores, both sides at once, built Release: the last 4,700 cases took 27 minutes; a case takes 2.4 times its time of 8 December) |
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

- A trailed tool that swings and an implement to one side beside a hard fence: the four lines
  tried are a guess at where the rig fits, checked by the rig's fit and not derived from it.
- Turns that end at an obstacle are not given the turn along the line (the pass does not reach
  the line there); they are the search's, as before.
- A corner the candidate cannot round within the rules, with a shorter turn across found by the
  search: the fallback is decided (1 above); whether the operator should be told the turn does
  not follow the line is not.
