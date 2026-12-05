# Fix against base

Base: `/data/rounds/1204-1602-171d42ff/jobs-careless/base/field-job-scenarios-report.md`  
Fix: `/data/rounds/1204-1602-171d42ff/jobs-careless/fix/field-job-scenarios-report.md`

2 new, 0 gone, 1 in both.

## New with the fix

- `FIRST-TURN-TOWARD-EDGE` **Bug** ×16: before the first U-turn AgOpenWeb's arrow pointed at the edge the operator started from: pass -7, with only 0 m of line inside the cultivated area (any 5 m sample inside counts as a pass); left alone, AgOpenWeb turns onto it and then reports the end of the field with the whole field undone. The operator tapped the arrow the other way. (seen in: C1; C2; C3; C4; C5; C6; C7; C8; C9; C10; C11; C12; C13; C14; C15; C16)
- `TURN-ENDS-LATE` **Improvement** ×12: in 1 of 16 U-turns AgOpenWeb kept the turn 'executing' long after the tractor was back on the next pass inside the cultivated area: turn 10 ended 40 s (100 m at 9 km/h) after the tractor was on the pass; until then no next turn can be planned and the screen says the turn is still on. (seen in: C1; C2; C3; C4; C5; C6; C7; C8; C9; C10; C14; C16)

## Gone with the fix

None.

## In both

- `END-OF-FIELD-FIELD-LEFT`
  - base: **Improvement** ×2: the job ended where AgOpenWeb had no room for a U-turn on the next pass, with 25.4 % of the cultivated area unsprayed (the operator took over at AgOpenWeb's warning at 1588 s (the pass was at its end): "Status: No U-turn onto the next pass: only 5 m of it at this end, 20 m needed - take over manually at the end of this pass"). (seen in: C9; C11)
  - fix:  **Improvement** ×1: the job ended where AgOpenWeb had no room for a U-turn on the next pass, with 25.4 % of the cultivated area unsprayed (the operator took over at AgOpenWeb's warning at 1797 s (the pass was at its end): "Status: No U-turn onto the next pass: room on the next pass - take over manually at the end of this pass"). (seen in: C9)
