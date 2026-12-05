# Fix against base

Base: `/data/rounds/1204-1602-171d42ff/jobs-rig/base/rig-job-scenarios-report.md`  
Fix: `/data/rounds/1204-1602-171d42ff/jobs-rig/fix/rig-job-scenarios-report.md`

3 new, 0 gone, 2 in both.

## New with the fix

- `FIRST-TURN-TOWARD-EDGE` **Bug** ×5: before the first U-turn AgOpenWeb's arrow pointed at the edge the operator started from: pass -23, with only 0 m of line inside the cultivated area (any 5 m sample inside counts as a pass); left alone, AgOpenWeb turns onto it and then reports the end of the field with the whole field undone. The operator tapped the arrow the other way. (seen in: J10; J13; J15; J16; J19)
- `TURN-EXIT-OFF-PASS` **Bug** ×1: 1 of 34 U-turns ended with the implement more than 1 m beside the pass it then worked, so AutoSteer pulled it across in the headland: turns 38 (right, -3.0 m); the worst 3.0 m (turn 38, pass 21 -> 23, implement offset +2.5 m, 3 m wide). (seen in: J8)
- `OFF-ITS-PASS` **Inconsistency** ×1: on the AB line's passes the implement ran 0.00 m from its pass on average and 3.05 m at worst (pass 23 at (3,-204)): the line AgOpenWeb steers is not the reference offset by whole widths there. (seen in: J8)

## Gone with the fix

None.

## In both

- `DOUBLE-SPRAYED`
  - base: **Improvement** ×1: 0.2 % of the cultivated area was sprayed twice (widest overlap between passes 1.06 m, 0.00 m asked for). (seen in: J13)
  - fix:  **Improvement** ×1: 1.3 % of the cultivated area was sprayed twice (widest overlap between passes 3.00 m, 0.00 m asked for). (seen in: J8)
- `REVERSIBLE-PLOUGH-NO-SETTING`
  - base: **Improvement** ×1: a reversible plough works 0.9 m to the same side of the field whichever way it is driven; AgOpenWeb's tool offset is to one side of the tractor and changes side with it at every turn, so the offset stays at 0 and AgOpenWeb shows the plough 0.90 m across from where it works on every pass (its map and section timing with it). The passes still meet (2.1 % of the cultivated area left). A 'reversible' setting (the offset kept to one side of the field) would put it right. (seen in: J19)
  - fix:  **Improvement** ×1: a reversible plough works 0.9 m to the same side of the field whichever way it is driven; AgOpenWeb's tool offset is to one side of the tractor and changes side with it at every turn, so the offset stays at 0 and AgOpenWeb shows the plough 0.90 m across from where it works on every pass (its map and section timing with it). The passes still meet (1.5 % of the cultivated area left). A 'reversible' setting (the offset kept to one side of the field) would put it right. (seen in: J19)
