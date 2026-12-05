# U-turns: a planner that builds turns and checks them, in place of a rule per field shape

**Status:** spike done 2026-12-03, on the branch `spike/uturn-planner` (not merged, not for
`develop`). Its report is the last section, **The spike's report**. Decided by the maintainer on
2026-12-04: the search planner replaces the present method, built again from nothing; the work is
[UTURN_PLANNER_BUILD_PLAN.md](UTURN_PLANNER_BUILD_PLAN.md). The sections before it are the proposal of 2026-12-02 as it was
written: the design in it (candidates, then one check) was dropped during the spike for a search,
and the report says why.

## Why

The U-turn is the most fixed part of the app: 92 of the 430 fix PRs, 65 of them in the five weeks
since the job harnesses began driving whole fields. The fixes have three causes:

1. **The method.** The turn is decided at the end of each pass by rules on the local shape of the
   field, as AgOpenGPS does it: where the pass ends, whether the next pass has room, whether the
   turn stays in the field. A field shape the rules did not foresee needs a new rule or an
   exception: 11 fixes on landing and staying in the field, 9 on where a pass ends, 9 on the snake
   order. `Docs/UTURN.md` is the list.
2. **One question answered in several places.** The end of a pass was worked out by the state
   machine, the turn builder and the fallback, each its own way, until #848.
3. **A path through the code per mode.** Normal, alternate skip, snake and manual each have their
   own handler in `YouTurnStateMachine`; a rule added to one is missing from the others until it
   is noticed (the retry of #852, given to the other modes in #885).

The core has gone quiet (24 fixes in the week of 8 Nov, 6 in the last), but the fixes still coming
are in what was added last (the wide turn, the hard fence), and obstacles (Sprint 3, about 18,000
lines) add one more thing every rule must know about.

**AgOpenGPS is the guide to the outcome, not to the method.** The operator gets the turns they
know: where a turn starts, the pass it lands on, the modes, the arrow, the messages. How the turn
is found need not be AgOpenGPS's, and where its method is the cause of the faults it should not be.
Changing the method after Release 1 would give its testers one behaviour and then another, and put
every fix until then into code about to be replaced. So the question is settled now.

## What the research gives, and what it does not

The problem is studied as coverage path planning. The open-source library Fields2Cover
(Wageningen, BSD-3; arXiv 2210.07838) is the usual structure, four steps each done once for a field:
the headland (the boundary moved in), the swaths (laid over the inner field and cut to it), the
route (the order of the swaths: boustrophedon, snake, spiral, or an optimiser), and the path (a turn
between two swaths: Dubins or Reeds-Shepp curves, with continuous-curvature versions in v2). Version
2 takes non-convex fields and obstacles by cutting the field into cells.

What we take from it: **the split**, the end of a pass as the result of cutting it to an area, the
order as one problem with settings, and a small set of curve shapes for a turn.

What it does not give: **it does not check that a turn stays in the field.** It assumes "enough
manoeuvring space in the headlands", works straight parallel swaths (ours are also offset curves),
and plans for a robot that follows the plan. The check is the part our fixes are about, and is
ours to build. Work on turning in tight orchard headlands (arXiv 2501.10636) does check: the
tractor and the implement as two shapes held inside safe corridors; its search-and-optimise method
is more than a field's edge needs, and stays a later option where no simple turn fits.

Sources are the academic papers and the BSD library, as ideas, written in C#; not the turn methods
of commercial systems (patented), and not AgOpenNext's code (GPLv3).

## The design: build, then check

**1. The allowed area** (once per field and setting). What a turn may drive in, as polygons: the
turn line (the fence moved in by `UTurnDistanceFromBoundary`), less each obstacle's turn line, with
a curve's end opening as a wall of it (`CurveEndOpening`). Beside a hard fence the implement's
shape counts, beside a soft one the tractor's point. Today each of these is a rule in the builder
(`IsPointInsideTurnArea`, `RigFitsBetween`, `LeavesField`, `TurnClearance`, the setback loop).

**2. The pass table** (once per track, nudge, tool and field; kept). Every pass of the track, cut
to the area it is worked in: its pieces, each with its two ends, its length, and whether it can be
landed on at each end (20 m, `LandingLength`). A stretch outside the turn line that stays inside
the fence joins two pieces instead of ending one (J19), and where the rig does not fit past a hard
fence it ends one (`PassEnds.RigFits`): rules of the cutting, in one place. The end of a pass, the
distance to the turn and "is there room on the next pass" are then lookups, the same for every
caller. Today: `PassEnds.Find` walking the pass each time, `IsPathLandable`, `DistanceToPassEnd`.

**3. The order.** Which pass comes next is `SwathOrderingService`'s, as now; the modes are orders
over the pass table. "The nearest pass still to do that has room" is a query on the table, not a
turn built to see whether it works (`TurnOntoNearestOpenPass`).

**4. Candidates.** Between the end of the pass driven and the start of the pass to land on, a few
turns are built without regard to the field: the shapes we have (sagitta, omega, keyhole, the wide
turn along the allowed area's edge, the semicircle) and Dubins, each at a few places along the
pass back from its end. The places replace today's retries with the turn line moved in
(`CreateTurnPath`'s setback loop, `PassSeatWall`).

**5. One check.** Every candidate goes through the same check, and the first that passes, taken in
the order of preference, is the turn:
- the tractor's path stays in the allowed area;
- beside a hard fence the implement's swept shape keeps `UTurnDistanceFromBoundary` from it
  (`ImplementSweptPath`);
- no bend tighter than `UTurnRadius`;
- it starts ahead of the tractor, and ends on the next pass, along it, with the landing length
  ahead, not past the line's end (`TurnLanding`).

A candidate that fails says which check and by how much; when none passes there is no turn, and
the nearest miss is what the operator is told ("only 15 m of it at this end, 20 m needed"). An
obstacle is area taken out of step 1: nothing in steps 4 and 5 knows about it.

**6. The operator's side stays.** `YouTurnStateMachine` keeps what is about the person: the
trigger and the alarm, the arrow, a skip changed mid-turn, backing out, the manual turn, the retry
every 1.5 s, the hand-back with 4 m of arc left. It asks the planner for a turn instead of holding
a creation path per mode, so all modes share steps 2 to 5. Following a turn
(`YouTurnGuidanceService`), the settings, the wire and the web client do not change.

## The outcomes that must hold

`Docs/UTURN.md`'s rules, read as what the operator gets. Each becomes a check of step 5, a rule of
step 2, or a test: the turn line and not the headland decides; a turn only onto a pass with 20 m of
room; no turn that leaves the field; `UTurnRadius` is the operator's; rows wider than twice the
radius keep the distance from the boundary on an angled headland; a refused or missed turn is said
once, with its reason; the pass shown while turning is the one landed on; the modes and the arrow
as today. The 836 tests in the 123 test files that touch the U-turn are the record of the 92
fixes: those that assert an outcome must pass on the new planner, and those that assert how the
old code got there are replaced, each on purpose.

## The spike

A spike gathers data; it decides nothing and ships nothing. Its code is written to learn from, on
a branch that is not merged: it need not meet the rules for code on `develop`, and what is kept
afterwards is written again properly. It runs offline, in the unit test projects, with no harness
rounds. Whether the planner replaces the present method is decided once the data is in: if it is
plainly better the answer is easy, and if it is not, that is known before the release rather than
after.

What it builds, in the order that tells the most soonest:

- **S1. The scorer.** The checks of step 5 as a judge that takes a field, a pass and any turn
  path, whichever planner made it. Run first over what **today's** planner builds, on every
  harness field (the job harness's J, C, P, T and U fields, the farm jobs, the testers' fields in
  the tests) in each mode. Data: how today's turns score, and which break a rule today.
- **S2. The pass table.** Built for the same fields. Data: where its ends and landing answers
  differ from `PassEnds.Find` and `IsPathLandable`, and which is right in each case; how offset
  curves cut; what it costs to build.
- **S3. Candidates and the check**, first on the fields behind the fix chains (J9, J10, J18, J19,
  J20, the acute tip, the neck, the bulge, the bay at a hard fence, the open curve's corner), then
  on every field and mode. Data, turn by turn against today's: made or refused, where it starts
  and lands, its length, the reason given for a refusal.
- **S4. Fields nobody drew.** Generated fields (bays, necks, tips, slanted ends, islands, hard and
  soft) planned whole by both planners. Data: turns that fail the scorer, passes with room that
  are never reached, anything that throws.

## What the spike reports

- The comparison of S3 and S4 as tables, with the cases where the two planners differ shown one
  by one.
- Which of `Docs/UTURN.md`'s rules became a check, a rule of the cutting, or nothing at all, and
  which had no place in the design (the gaps in it).
- Of the tests that touch the U-turn, how many assert an outcome and how many assert how the
  present code gets there.
- What planning costs per turn and per field, against the hot-path budgets.
- What was harder than expected, and what the full work would be: its size, what of the present
  code it keeps, what it removes.

S1 and S2 are reported first, on their own: they are useful whatever follows (a judge of turns
that does not depend on how they were made, and one answer to where a pass ends), and they show
how long the rest will take.

## Open

- Offset curves as passes: the table cuts them as it cuts straight lines, but a curve's pieces can
  be many (a boundary curve's laps); to be seen in S2.
- The wide turn as a candidate: it follows the edge of the allowed area between two arcs, so it is
  built from step 1's polygons, not from the turn line walked point by point.
- The manual turn starts at the tractor and cannot be moved: one candidate, checked, refused with
  its reason.
- How long the spike takes is not known before S1 and S2 are done; they are the first report.
- The order as an optimisation (issue #19) is not part of this: the orders stay as they are.

## The spike's report (2026-12-03)

**In short.** A search planner in the app, behind a switch, works 39 % more of the test fields than
today's method (187,508 pieces of pass against 135,094, in 6,528 offline walks), plans no turn that
leaves the field or is tighter than the radius, and never ends a pass on AutoSteer with nothing
said. On a Raspberry Pi 4B it does its searching off the GPS cycle with no cycle over 100 ms. It is
spike code: one simplified rig, no offset or trailed implement, no manual turn. What it shows is
that the method works; what it does not give is the code.

### What was built, and how the design changed

- **S1, the scorer and the walker.** The real `GpsPipelineService` driven offline by a bicycle
  model at 9 km/h, whole fields, every turn scored by rules that do not depend on who planned it
  (leaves the field, tighter than the radius, implement over a hard fence, lands off the pass or
  without 20 m of room, and more).
- **S2, the pass table.** Every pass cut once into the stretches that can be worked. Against
  `PassEnds.Find` it agrees within 1 m in 6,805 of 6,820 soft-fence cases on the farm fields; the
  15 that differ were not looked at one by one. Straight passes cost under 1 ms a track; with
  curves (a pass is a line of any shape, walked every 0.25 m against a grid of distances to the
  fence) the table and its grid take 20 to 53 ms on the development machine and up to 1.7 s on the
  Pi, once per field and setting.
- **S3 as proposed did not hold.** Six Dubins shapes at a few set-backs, then one check, needed a
  rule added for each thing the check let through (long diagonals, hooks), and beside a hard fence
  it needed the shapes today's code has. The maintainer's question settled it: the shapes beside a
  hard fence are new rules to fit a case, and the cases are unbounded. So the design became **what
  is true of every turn, a cost, and a search**.
- **The search** is Hybrid A* (Dolgov and others, 2008): poses expanded by 1.5 m straights and
  arcs at the U-turn radius, the direct Dubins curve onto the next pass tried from each. True of
  every turn: forward only, no tighter than the radius, the tractor the U-turn distance from fence
  and obstacles, and beside a hard fence or an obstacle the whole implement too. The cost is
  length, with ground in the body of the field counted three times. It knows no turn shape and no
  kind of field; an obstacle is only ground the rig may not be on.
- **In the app** (`AGOPENWEB_UTURN_PLANNER=search`): `YouTurnCreationService` asks the planner for
  the path, and the state machine asks it where the pass ends, whether a pass can be landed on and
  why not. Searches run on a worker thread, asked for ahead while the pass is driven.

### The comparison

Five sets of fields: the five farm fields of the job harness (704 walks), 36 generated fields with
bays, necks, tips and slanted ends (2,304), 18 with obstacles (1,152), and curved tracks on the farm
(64) and generated fields (2,304). Four rigs (3 m, 6 m, 12 m and 21 m implements), soft and hard
fence, the four modes, both sides. A "piece" is one stretch of one pass.

| Pieces worked | Today | Planner in the app | Search alone, offline |
|---|---|---|---|
| Farm | 19,712 | 24,340 | 24,207 |
| Generated | 49,048 | 63,236 | 62,641 |
| Obstacles | 13,067 | 33,854 | 33,735 |
| Farm, curves | 1,688 | 2,001 | 2,002 |
| Generated, curves | 51,579 | 64,077 | 62,736 |
| All | 135,094 | 187,508 | 185,321 |

In snake mode, which sets out to work every pass, the planner works 85.7 % of the pieces in the
fields. Looking turns ahead is its own section below; the 243,448 pieces it worked offline early
on (a third more) were skip mode being sent onto the passes it skips, and are not a gain.

| In 6,528 walks | Today | Planner in the app |
|---|---|---|
| Planned turns that leave the field | 230 | 0 |
| Planned turns tighter than the radius | 1,157 | 0 |
| Turns driven more than 1 m outside the fence | 112 | 0 |
| Walks that ended 30 m outside the field | 37 | 0 |
| Walks that ended with nothing said | 764 | 0 |
| Tractor in an obstacle with nothing said | 702 | 0 |
| Scorer flags on the planner's turns | | 0 in 180,984 turns |

Read with care: the scorer checks what the search is built to respect, with the same rig model,
and the walker is the spike's own referee. Today's figures are what the walker saw of today's
code, not verified one by one; most of the silent ends and all the obstacle entries are on the
obstacle fields, which today's turns were not built for.

### Against AgOpenGPS itself: a first look

"Today" in the tables above is AgOpenWeb's method, which follows AgOpenGPS's with about 90 fixes of
its own. To see which of its faults are AgOpenGPS's, twelve of the test fields were written as
AgOpenGPS field folders (`Spike/AogExportSpike.cs`: test code; the app still never writes
AgOpenGPS's formats; each folder is read back with the app's importers and held against its field)
and three were driven by hand in AgOpenGPS's simulator on 4 Dec, by the maintainer, read from
screenshots. AgOpenGPS has no walker and no scorer, so this is three drives, not a table of thousands.
The first:
Baetas, the line "1 Principal AB 8 deg", 3 m tool, 6 m radius, 2.8 m from the boundary, normal
mode, turning left. The fields opened as written.

| On this side of the field (31 passes) | Passes worked | At the end |
|---|---|---|
| AgOpenWeb today | 16 | No turn onto 16L: "18 m in, it runs 2.5 m from the boundary, 2.8 m needed" |
| AgOpenGPS | 29 | No turn at 28L: beeps and a red border, no reason given |
| Search planner | 31 | No turn at 30L: the next pass is 250 m away at its nearest |

- **AgOpenWeb's stop at 15L is its own.** Its rule wants 20 m of the next pass clear to land on
  and found 18 (the boundary juts in near that end, then the pass is clear for the rest of the
  field). AgOpenGPS has no such rule and turns onto the pass; so does the planner.
- **AgOpenGPS put no turn outside the boundary** on this line, and warned when it had none. The
  turns that leave the field and the ends where nothing is said, counted against "today" above,
  were not seen in AgOpenGPS here. That is one line; the line on this field where AgOpenWeb's
  turns do leave the field (the Norte line, skip worked passes) was not driven.
- **How AgOpenGPS turns.** It keeps the job going before anything else: in a narrowing corner it
  starts each turn earlier along the pass until the loop fits inside the turn line, leaving the
  end of the pass unworked, and its loop bulges to both sides, over ground already worked. It
  uses the turn line exactly as a limit: the loop is drawn out to it and no further.
- **How the planner differs.** It carries the pass to the turn line and puts the whole loop on
  the inside. That is how it makes the two turns AgOpenGPS cannot (28L onto 29L, in the corner,
  3.0 m from the boundary at its nearest), and it means more of the loop over worked ground than
  AgOpenGPS's. The planner's cost charges extra only for the body of the field; in the strip by
  the edge, where these loops are, driving over worked ground costs it nothing. For a job where
  that matters (a growing crop) neither avoids it on this rig.
- **At the end with no turn** AgOpenGPS warns early on the pass, drives on with AutoSteer
  engaged, and warns again as it leaves the field. AgOpenWeb, with either method, says so once,
  with the reason, drives on the same way, and says nothing more at the boundary. The second
  warning is noted for the warnings work.

**A field with obstacles** (I01 blob: two obstacles near the line; 3 m tool, normal mode; 158
pieces of pass in the field), driven the same day:

| | Passes worked | What goes wrong |
|---|---|---|
| AgOpenWeb today | 1 | The tractor reaches an obstacle and AutoSteer drops, with nothing said |
| AgOpenGPS | 2 | A turn refused beside the obstacle, then none at the end of that pass: it drives out |
| Search planner, normal mode | 65 | One side of the field worked, then "End of field reached" |
| Search planner, snake | 155 | Both obstacles worked round |

- **AgOpenGPS does see an obstacle.** It draws a turn line round an inner boundary and takes a
  pass that crosses it as ended there. Its second pass only clipped that turn line, 3 m from the
  obstacle itself and clear to drive: it built a turn there, refused it (drawn in red), warned
  with beeps and a red border, and drove on. Having failed once on that pass it planned no turn
  for the pass's real end, and left the field with AutoSteer on, the red border still showing and
  a second beep at the boundary.
- **Neither it nor AgOpenWeb's present method can work a field with an obstacle near the line.**
  They fail differently (AgOpenGPS warns, AgOpenWeb says nothing), and both stop within two
  passes. The planner ends a pass at an obstacle only where the rig would come within the U-turn
  distance of it, and works a pass cut in two as two stretches.
- AgOpenWeb's walk and this drive may not have started on the same pass (its record has the
  tractor 0.1 m inside an obstacle on its first pass), so "1" against "2" means nothing.

**A bay in the side of the field, with a wide tool** (G04 sidebay; 21 m tool, 8 m radius, 10.5 m
from the boundary, normal mode), the third drive:

| | The first turn near the bay | Then |
|---|---|---|
| AgOpenWeb today | A turn about 500 m long, up to 26 m outside the boundary | Carries on: 9 of 20 passes |
| AgOpenGPS | A clean wide turn inside the turn line | The pass it lands on leaves the field after a few metres: the tractor drives across the bay, outside the boundary, and comes back in on the far side; from there it turns normally |
| Search planner | A 46 m turn, 10.5 m from the boundary | Carries on: 9 of 20 passes, never outside |

- **This is what AgOpenWeb's landing rule is for.** AgOpenGPS turns onto a pass whatever the pass
  does next. On Baetas that worked in its favour; here it takes the tractor out of the field.
  AgOpenWeb's rule (20 m of the next pass clear) stops this and also stopped the job at Baetas's
  pinch, where the pass was fine.
- **AgOpenWeb's 500 m turn is its own.** It is the wide turn walking the turn line the long way
  round, not something AgOpenGPS did here.
- **The planner has neither fault**, because the next pass is cut into the stretches that are
  inside the field and it lands only where there is room to drive on.
- On its next pass AgOpenGPS met the bay's turn line first and turned there, as at any end; the
  part of that pass beyond the bay is left.

The walks and the drive did not start on the same pass, so these are the same place and hazard,
not the same turn.

**What the three drives come to.** AgOpenGPS is better than AgOpenWeb's present method on all
three, and the faults counted against "today" in the tables above are mostly AgOpenWeb's own:
turns that leave the field, ends with nothing said, a job stopped for want of two metres of
landing. AgOpenGPS's own weaknesses are fewer and plainer: no check on where a turn lands, one
refused turn ending the planning for a pass, obstacles it cannot work round, and no reason given
with its warnings. The planner did better than both on each drive.

Not done: the other nine fields, the other rigs and modes, and AgOpenGPS's 6.8 release (the
file layout was taken from its current source).

### Looking turns ahead: the middle ground

One of the spike's starting ideas was a planner between one turn at a time and the whole field
planned: look two or three turns on. It was tested three ways. None is in use; each is behind a
setting that is off.

**1. After a refusal, another pass** (normal, skip and alternate modes; `SPIKE_AHEAD`). When the
mode's pass has no turn the walk does not end: the nearest pass still to do within three that has
a turn, and a turn on from it, is turned onto, and the operator is told which. On 316 walks:

| Pieces worked | Off | Any pass within three | Only passes the mode works |
|---|---|---|---|
| Normal | 1,827 | 1,827 | 1,827 |
| Skip one pass | 959 | 3,580 | 1,002 |
| Alternate | 2,217 | 2,270 | 2,270 |
| All, with the snake | 9,512 | 12,186 | 9,608 |

The 28 % was skip mode working back through the passes it had skipped. Those are the operator's
decision (ground not to be worked) and a planner does not override it. Kept to the passes the mode
works, the gain is 1 %: in normal mode there is no pass still to do within reach when the next one
is refused, and over half the turns it does make have no turn after them.

**2. The snake's next pass chosen by cost** (offline; `search2`, `SPIKE_DEPTH`). Each pass the
snake could turn onto is played on by the snake's own rule, and the one whose turns cost the
fewest metres for the pass they reach is taken. On 82 snake walks: 4,426 pieces with none, 3,838
looking one turn on, 4,170 at three, 4,190 at five. Worse at every depth. Over a few turns the
pass next door nearly always looks cheaper, and the price of leaving the snake's pattern (a pass
orphaned across the field) is paid far later than the horizon reaches. It fails by its own
measure too: turning per piece worked goes up, 36.8 m to 39.3 m.

**3. The snake guarded against dead ends** (`SPIKE_DEPTH_RULE`, `SPIKE_SNAKE_AHEAD`). The
order's pass is kept unless playing it on runs out of turns with passes left and a pass beside it
does not.

| 82 snake walks | Pieces worked | Searches per turn |
|---|---|---|
| Offline, none | 4,426 | 1.1 |
| Offline, every pass played, 3 turns | 4,537 | 6.4 |
| Offline, played only when the order's pass runs out, 3 turns | 4,537 | 2.4 |
| In the app, none | 4,509 | 9.8 |
| In the app, 3 turns | 4,522 | 10.0 |
| In the app at the Pi's speed, none / 3 turns | 4,515 / 4,506 | 9.8 / 10.0 |

Offline it gains 2.5 %, and played only when needed it costs no search time (the turns it asks
for are needed a few ends later anyway). Three turns is enough; six is no better. In the app it
gains 13 pieces, and at the Pi's speed it loses 9, with 5 answers late. The app's snake already
recovers from most dead ends: it plans its order again from where a turn lands and goes back for
stretches left behind, and starts from 88.4 % where the offline snake starts from 86.8 %. That
reading is from the totals, not from walks traced.

**What it comes to.** For this planner in this app a horizon of two or three turns does not pay.
It is a workable guard against a dead end and a poor chooser of routes, and the one-turn planner
with the app's recovery already has nearly all a short horizon can see. The ground still unworked
in snake mode (about 12 % of the pieces) is out of reach, or lost to the shape of the order over
the whole field, which is the other end of the range and was not tried.

Also tried in the snake and dropped: the pass next door when the turn onto the order's pass is
far longer than a plain turn (under "What it costs").

### What it costs

- **A search:** 12 ms on average on the development machine, the slowest about 2 s; about 6 per
  turn (the turn itself and the passes it may be asked for next).
- **The GPS cycle:** no search runs in it. In the full run 18 cycles were over 100 ms, all within
  a walk's first 20 cycles (start-up, the table being made).
- **Raspberry Pi 4B** (about 12 times slower), 33 walks on the device itself, the app's service
  and the Hat daemon running beside them:

  | | Before the savings below | With the 1,000-pose stop | As the planner stands |
  |---|---|---|---|
  | Worker time per turn (generated / obstacles / curves) | 1.4 / 3.0 / 1.8 s | 0.8 / 1.8 / 1.0 s | 0.5 / 1.3 / 0.5 s |
  | An answer waited for, per turn | 0.2 / 0.3 / 0.2 s | 0.15 / 0.2 / 0.1 s | 0.07 / 0.18 / 0.05 s |
  | Slowest single search | 6.7 s | 6.9 s | 7.0 s |
  | Slowest GPS cycle | 99 ms | 77 ms | 79 ms |
  | Searches in the GPS cycle | 6 | 6 | 0 |

  No cycle over 100 ms and no answer late in any of the three; 76 °C, not throttled. Snake mode
  costs the most: 0.9 to 4.2 s of worker time per turn now, on the obstacle fields the high end.
  The slowest single search has not moved: it is a search that finds a long turn and keeps
  improving it. The ground worked is the same except one obstacle walk (15 pieces to 9), one of
  the walks the priced way is known to cost. The Pi's 10 ms control loop was never more than
  300 µs late during any of these runs, the last included (the latest tick seen 288 µs; the
  maintainer's measurement, RT kernel).
- **What made it cheaper**, each on the same 316 walks with the same ground worked or more:

  | Change | Search time |
  |---|---|
  | A search stops when its best turn has not improved for 1,000 poses | 44 % less |
  | A search gets 0.7 of the time left on its stretch of pass | late answers 7 to 0 at the Pi's speed |
  | A landing in ground the tractor cannot reach from here is refused unsearched | 1,034 s to 918 s |
  | With no turn after 300 poses: can anything arrive at the landing, driven backwards from it? | to 884 s |
  | With no turn after 100 poses: the priced way to the landing as the search's sense of distance | to 823 s, and 60 pieces more |
  | A landing further in a straight line than the longest turn taken is refused unsearched | to 691 s |
  | The longest turn taken held to inside the search, not checked on the turn found | to 624 s |

  The last five are 40 % off the search time between them, on the sample. On the full run they
  add 1,553 pieces (185,955 to 187,508), but not evenly: 139 walks work more (1,934 pieces, most of
  it the far side of a neck in snake mode) and 66 work less (381 pieces). The two refusals are
  exact and lose nothing. The priced way is the cause of most of the losses (43 of 45 walks traced,
  the sample of 316 walks showed one), and why it costs those walks is not known. Search times
  from the full runs are not compared: each ran on a different instance type.
- **What was tried and dropped:** giving up after 2,000 poses with no turn (no gain, ground
  lost); a fixed 250 m on a turn's length, then the plain turn plus 100 or 75 m (2 to 3.5 % of the
  ground lost; plus 225 m is kept); refusing a landing 75 m short of the longest turn (7 % more
  time for a second, hidden limit on length). A limit on length always buys time with ground.
  In the snake, taking the pass next door when the turn onto the order's pass is far longer than
  a plain turn (tried at 25, 50, 100 and 150 m over plain on all 1,632 snake walks): it loses
  ground at every value, 818 pieces of 83,397 at the mildest.
- **What is still slow:** searches that find nothing are about 215 s of the 691 s, most of them
  for a landing within reach that the rig cannot get to (a neck the tractor fits through and the
  implement does not; a landing behind the tractor past worked ground). Distance cannot tell them
  apart, and none of the checks above sees them.
- **Not measured:** the hot-path budgets (`WorkCounters`). Allocation in the search loop is
  heavy; it is on the worker thread, not in the cycle.

### `Docs/UTURN.md`'s rules in the new design

| Rule today | Becomes |
|---|---|
| The turn line, not the headland | A constraint of the search (the U-turn distance from the fence) |
| One end of a pass; driven through beside the fence; the rig beside a hard fence | The pass table's cutting |
| 20 m of room on the next pass | The table, and where the search may land |
| The wide turn, its walk of the turn line, rounded corners, the acute tip | Nothing: the search finds the turn |
| The loop moved in; the retry with the line moved in; `PassSeatWall` | Nothing: the search starts the turn where it fits |
| The fallback semicircle and `LeavesField` | Nothing: no fallback; no turn found is said |
| Hard fence: the implement's sweep, the setback loop | A constraint (the rig as a shape at every pose) |
| The open curve's ends as a boundary; `TurnLanding` | Not done: curves are cut as the app extends them |
| The snake's order, the nearest open pass, the arrow, the 1.5 s retry | Stay in the state machine; "nearest open pass" still builds turns to see |
| First turn's side, the trigger, the alarm, the hand-back at 4 m, the pass shown | Stay, unchanged |
| The manual turn | Not done (today's code) |
| "Headland too narrow" | Not done |

New with the planner, not in today's rules: a pass in stretches is worked stretch by stretch
(bays, necks, obstacles); the longest turn is the plain turn plus 225 m; a far stretch is driven
to only when the turn is no longer than the ground it opens; and a last word, so that the end of a
pass is never reached on AutoSteer with no turn and nothing said.

### What was harder than expected

- **The referee.** The walker and the scorer had faults that looked like findings (re-plans
  counted as turns, AutoSteer on too early, passes never marked worked, the implement measured on
  the straight legs). Every large number had to be traced once before it could be believed.
- **Time, once in the app.** The search alone was easy; asking for it early enough, for the right
  passes, without searching in the cycle and without answers arriving late, took as long as the
  search did.
- **The snake.** The order belongs to today's code and is thrown away whenever a turn lands off
  it. The planner makes turns today's method refuses, so the order is re-planned often, and its
  behaviour on a field in pieces is not well understood (one field's result changes by half with a
  rule that should not touch it).
- **Limits are judgement, not data alone.** How long a turn may be, when a far stretch is worth
  the drive, when to give up: each was tried two or three ways, and each first try lost ground.
- **Why a search fails.** Three guesses at the slow failures were wrong before a trace showed the
  cause (not failing searches in general, not the loop at the fence, but landings far from the
  end of the pass). The search log had to record more before the question could be put to data.

### What the spike did not do

- The tests that touch the U-turn were not sorted into those that assert an outcome and those that
  assert the method. With the switch off the app's 652 U-turn tests pass.
- Offset and trailed implements, closed tracks, pivots and the manual turn use today's code. The
  rig is a 1 m hitch and a symmetric bar.
- The harness's J, C, P, T and U fields and the testers' fields were not walked, only the farm
  fields and the generated ones.
- A turn's path is the search's arcs and straights, not smoothed.

### Open and unexplained

- The walks that lose ground to the search's later changes were traced: the search now finds a
  long turn onto the snake's next pass where it found none before, and the snake takes it (269 m
  where it used to fall back to the pass next door at 57 m). The search is right each time; the
  walk as a whole comes out worse, because the order is planned again from wherever the turn
  lands. Preferring the pass next door was tried and is worse overall (above). What would help
  is an order that knows the whole field's shape: a few turns ahead does not see it (above).
- A walk's result depends a little on the machine's load: a search has a share of the time left
  on its pass, and a slower machine cuts it short. One walk gave 19 pieces alone and 1 under load.
- Normal and alternate modes on the obstacle fields lost 0.8 % between two planner runs (7,460 to
  7,400 and 7,187 to 7,134); the change that did it was not found.
- 342 turns over 250 m remain (5 over 350 m, the longest 384 m), most within the mode's normal step: the long way round a neck or an
  obstacle to the next pass. Whether an operator wants them was not asked.
- A stretch counts as worked when the tractor enters it; an operator who takes over part-way loses
  the rest of it.
- The test fields are too small for a 21 m implement skipping 10 passes.
- An outside review of the spike code (3 Dec) listed more of this kind: failed searches kept for
  an end, a stale plan searched again in the cycle, the cap on finding the nearest curve pass.
  Real, and not seen in the runs.

### The scenario harnesses with the switch on (2026-12-04)

One full round on spot, the spike's last commit with `AGOPENWEB_UTURN_PLANNER=search` against the
commit of `develop` it branched from. All 18 comparisons ran; **24 new findings, none gone**, in
seven of them (the five job groups, the settings sweep, the web client). Not traced; grouped by the
harness's own words:

| Finding | Where |
|---|---|
| Before the first turn the arrow points at the edge the operator started from, onto a pass with no ground | 39 jobs |
| One turn in 16 still "executing" 40 s (100 m) after the tractor is on its pass | 24 jobs |
| The manual turn starts no turn in 2 of 3 taps; its settings change nothing; in one job the tractor then ran 25 m out of the field unwarned (Safety) | 3 harnesses |
| "The end of this pass is behind" said 4 s into a job, nothing sprayed; in another, two turns missed | 2 jobs |
| A turn refused with 78 % of the field left; two jobs end with 49 % unworked, where `develop`'s worst is 6 % | 3 jobs |
| With a tool 2.5 m to one side a turn ends with the implement 3 m beside its pass | 1 job |
| Look-ahead and turn-off delay show no effect on the sections | Settings sweep |
| A page script error (`editDragIdx is not defined`); the spike changed no page code | Web client |

What it shows: none of these is a turn that leaves the field or cuts inside the radius, which is
what the search answers for. They are where the planner meets the rest of the U-turn code, and in
what the spike's walker could not see: it chose the first turn's side itself, never pressed the
manual button, and never walked the harness's own fields. This report said the manual turn and the
offset tool use today's code untouched with the switch on; the round shows the spike broke both.
The offline figures above stand for the search; they do not stand for the spike's wiring.

### What the full work would be

Written again, not merged: the spike's planner is 1,440 lines in `YouTurn/Planner/` with statics
and settings read from the environment. By this report's estimate, which is not measured:

- **Kept as it is:** following a turn, the trigger and alarm, the arrow, the modes' orders, the
  messages' path to the operator, the settings and the wire.
- **Replaced:** building the turn (`YouTurnCreationService`, 3,050 lines with its orchestration),
  `PassEnds`, `PassSeatWall`, `TurnLanding` and the landing checks in the pathing service.
- **To be built that the spike has not:** the rig from `RigGeometry` (hitch, offset, trailed),
  the manual turn as one checked candidate, open and closed curves, smoothing, the table kept per
  field and rebuilt only for what changed, the worker as a service with its thread stated, the
  hot-path budgets, and the U-turn tests sorted and carried over.
- **Separate work it feeds:** the warnings before the end of a pass (50 % and 20 % left, the
  length of a long turn at a high skip), for which the planner supplies the data.

### This report's recommendation

Go ahead with the search planner, as its own work after this spike, on the evidence above: the
gain is large on every set, the faults it removes are the ones the fix history is made of, and the
cost fits the slowest device tried. Two things the walks here cannot show: the planner on the
scenario harnesses (since run, above: the search held, the spike's wiring did not), and a tester's
judgement of the turns themselves (their shape, their length, where they start), since every
figure in this report counts ground and rule breaks, not whether an operator would accept the turn.
