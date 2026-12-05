# Fix against base

Base: `/data/rounds/1204-1602-171d42ff/jobs-careful/base/field-job-scenarios-report.md`  
Fix: `/data/rounds/1204-1602-171d42ff/jobs-careful/fix/field-job-scenarios-report.md`

5 new, 0 gone, 1 in both.

## New with the fix

- `FIRST-TURN-TOWARD-EDGE` **Bug** ×4: before the first U-turn AgOpenWeb's arrow pointed at the edge the operator started from: pass -7, with only 0 m of line inside the cultivated area (any 5 m sample inside counts as a pass); left alone, AgOpenWeb turns onto it and then reports the end of the field with the whole field undone. The operator tapped the arrow the other way. (seen in: J1; J2; J6; J7)
- `JOB-NEVER-TURNED` **Bug** ×1: the job never got past its first pass: the operator took over before any U-turn (the operator took over at AgOpenWeb's warning at 4 s: "Status: No U-turn can be made from here: the end of this pass is behind. Take over manually."), with 0.0 % of the cultivated area sprayed. (seen in: J5)
- `TURN-MISSED` **Bug** ×1: 2 U-turn(s) were missed after the tractor had driven 10 m of its pass with AutoSteer on, room to plan the turn: 4.0 s: Status: No U-turn can be made from here: the end of this pass is behind. Take over manually. (seen in: J5)
- `TURN-REFUSED` **Bug** ×1: 805.0 s: AgOpenWeb refused the U-turn at the end of pass -16 and asked the operator to take over ("Status: No U-turn is planned for the end of this pass. Take over manually."); 80620 m² (78.0 %) of the cultivated area left to work (seen in: J6)
- `TURN-ENDS-LATE` **Improvement** ×3: in 1 of 16 U-turns AgOpenWeb kept the turn 'executing' long after the tractor was back on the next pass inside the cultivated area: turn 10 ended 40 s (100 m at 9 km/h) after the tractor was on the pass; until then no next turn can be planned and the screen says the turn is still on. (seen in: J1; J2; J6)

## Gone with the fix

None.

## In both

- `END-OF-FIELD-FIELD-LEFT`
  - base: **Improvement** ×1: the job ended where AgOpenWeb had no room for a U-turn on the next pass, with 6.3 % of the cultivated area unsprayed (the operator drove pass 13 to its end and took over there at 6095 s, as AgOpenWeb's warning at 6009 s asked: "Status: No U-turn onto the next pass: none of it is in the field at this end - take over manually at the end of this pass"). (seen in: J6)
  - fix:  **Improvement** ×2: the job ended where AgOpenWeb had no room for a U-turn on the next pass, with 48.9 % of the cultivated area unsprayed (the operator took over at AgOpenWeb's warning at 1081 s (the pass was at its end): "Status: No U-turn onto the next pass: room on the next pass - take over manually at the end of this pass"). (seen in: J2; J3)
