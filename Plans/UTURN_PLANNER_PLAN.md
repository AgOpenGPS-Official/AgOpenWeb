# U-turns: a planner that builds turns and checks them, in place of a rule per field shape

**Status:** proposed 2026-12-02. A spike **before Release 1**, to gather the data for a decision
made afterwards: the maintainer's exception to Release 1's "defects only". Nothing is built.
`develop` and the present U-turn code are untouched by the spike.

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
