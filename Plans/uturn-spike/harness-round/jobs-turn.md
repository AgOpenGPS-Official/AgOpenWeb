# Fix against base

Base: `/data/rounds/1204-1602-171d42ff/jobs-turn/base/turn-intervention-scenarios-report.md`  
Fix: `/data/rounds/1204-1602-171d42ff/jobs-turn/fix/turn-intervention-scenarios-report.md`

5 new, 0 gone, 2 in both.

## New with the fix

- `RAN-OFF` **Safety** ×1: 260.6 s: the tractor ran 25 m out of the field on pass -2 with no warning from AgOpenWeb to take over (seen in: T11)
- `FIRST-TURN-TOWARD-EDGE` **Bug** ×11: before the first U-turn AgOpenWeb's arrow pointed at the edge the operator started from: pass -7, with only 0 m of line inside the cultivated area (any 5 m sample inside counts as a pass); left alone, AgOpenWeb turns onto it and then reports the end of the field with the whole field undone. The operator tapped the arrow the other way. (seen in: T1; T2; T3; T4; T5; T6; T7; T8; T9; T10; T12)
- `MANUAL-TURN-REFUSED` **Bug** ×1: 2 of 3 taps on the manual U-turn button started no turn:  (seen in: T11)
- `TURN-MISSED` **Bug** ×1: 2 U-turn(s) were missed after the tractor had driven 17 m of its pass with AutoSteer on, room to plan the turn: 259.0 s: Status: No U-turn can be made from here: the end of this pass is behind. Take over manually. (seen in: T8)
- `TURN-ENDS-LATE` **Improvement** ×7: in 1 of 16 U-turns AgOpenWeb kept the turn 'executing' long after the tractor was back on the next pass inside the cultivated area: turn 10 ended 41 s (103 m at 9 km/h) after the tractor was on the pass; until then no next turn can be planned and the screen says the turn is still on. (seen in: T1; T3; T4; T6; T7; T9; T12)

## Gone with the fix

None.

## In both

- `DOUBLE-SPRAYED`
  - base: **Improvement** ×1: 0.3 % of the cultivated area was sprayed twice (widest overlap between passes 0.78 m, 0.00 m asked for). (seen in: T11)
  - fix:  **Improvement** ×1: 0.0 % of the cultivated area was sprayed twice (widest overlap between passes 8.01 m, 0.00 m asked for). (seen in: T11)
- `END-OF-FIELD-FIELD-LEFT`
  - base: **Improvement** ×1: the job ended where AgOpenWeb had no room for a U-turn on the next pass, with 12.5 % of the cultivated area unsprayed (the operator took over at AgOpenWeb's warning at 1442 s (the pass was at its end): "Status: No U-turn onto the next pass: only 5 m of it at this end, 20 m needed - take over manually at the end of this pass"). (seen in: T12)
  - fix:  **Improvement** ×1: the job ended where AgOpenWeb had no room for a U-turn on the next pass, with 12.9 % of the cultivated area unsprayed (the operator took over at AgOpenWeb's warning at 1646 s (the pass was at its end): "Status: No U-turn onto the next pass: room on the next pass - take over manually at the end of this pass"). (seen in: T12)
