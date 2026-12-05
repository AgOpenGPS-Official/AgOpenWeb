# Fix against base

Base: `/data/rounds/1204-1602-171d42ff/jobs-imperial/base/imperial-job-scenarios-report.md`  
Fix: `/data/rounds/1204-1602-171d42ff/jobs-imperial/fix/imperial-job-scenarios-report.md`

2 new, 0 gone, 2 in both.

## New with the fix

- `FIRST-TURN-TOWARD-EDGE` **Bug** ×3: before the first U-turn AgOpenWeb's arrow pointed at the edge the operator started from: pass -7, with only 0 m of line inside the cultivated area (any 5 m sample inside counts as a pass); left alone, AgOpenWeb turns onto it and then reports the end of the field with the whole field undone. The operator tapped the arrow the other way. (seen in: U0; U1; U2)
- `TURN-ENDS-LATE` **Improvement** ×2: in 1 of 16 U-turns AgOpenWeb kept the turn 'executing' long after the tractor was back on the next pass inside the cultivated area: turn 10 ended 40 s (100 m at 9 km/h) after the tractor was on the pass; until then no next turn can be planned and the screen says the turn is still on. (seen in: U0; U1)

## Gone with the fix

None.

## In both

- `END-OF-FIELD-FIELD-LEFT`
  - base: **Improvement** ×1: the job ended where AgOpenWeb had no room for a U-turn on the next pass, with 63.8 % of the cultivated area unsprayed (the operator drove pass 3 to its end and took over there at 553 s, as AgOpenWeb's warning at 548 s asked: "Status: No U-turn onto the next pass: only 7 m of it at this end, 20 m needed - take over manually at the end of this pass"). (seen in: U2)
  - fix:  **Improvement** ×1: the job ended where AgOpenWeb had no room for a U-turn on the next pass, with 63.5 % of the cultivated area unsprayed (the operator drove pass 3 to its end and took over there at 652 s, as AgOpenWeb's warning at 645 s asked: "Status: No U-turn onto the next pass: room on the next pass - take over manually at the end of this pass"). (seen in: U2)
- `WRONG-UNIT-ACCEPTED` unchanged: **Improvement** ×1: centimetres typed into the inch boxes (100 for a 1 m section) went in as 254 cm a section: the 8 m boom became 20.32 m, the machine module got 254 cm a section, and nothing on the screen questioned a boom 2.5 times as wide as the profile's. Operator error; a check on a width that jumps (or the unit shown beside the number in the box) is an enhancement. (seen in: U2)
