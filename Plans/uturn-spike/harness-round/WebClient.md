# Fix against base

Base: `/data/rounds/1204-1602-171d42ff/WebClient/base/web-client-scenarios-report.md`  
Fix: `/data/rounds/1204-1602-171d42ff/WebClient/fix/web-client-scenarios-report.md`

2 new, 0 gone, 5 in both.

## New with the fix

- `MANUAL-TURN-NOT-STARTED` **Bug** ×1: U-turn right with skip 1: started False, ended False (seen in: U4)
- `PAGE-SCRIPT-ERROR` **Bug** ×1: cab tablet: page error: ReferenceError: editDragIdx is not defined (seen in: F4)

## Gone with the fix

None.

## In both

- `CAB-SCREEN-LOCKED-OUT` unchanged: **Improvement** ×2: the cab tablet comes back as "Observer" (connected): the second tablet keeps control and the tablet has no way to take it back while the second tablet's page stays open (by design, #397: no take-over from a live screen) (seen in: O5, C11)
- `FIELD-NAME-EMPTY-SILENT` unchanged: **Improvement** ×1: Create Field with no name: nothing happens and nothing is said (the panel stays) (seen in: F8)
- `HEADLAND-ZERO-SILENT` unchanged: **Improvement** ×1: 0 typed as the headland width: a 16.0 m headland was made without a word (seen in: B8)
- `LATLON-FAR-AWAY-ACCEPTED` unchanged: **Improvement** ×1: latitude and longitude swapped: a line 5208 km from the field was made ('A+ 0°'), and the operator was told nothing (seen in: T6)
- `TRACK-NAME-SAYS-360` unchanged: **Improvement** ×1: Drive AB: a line a hair west of north is named 'AB_360.0 …' (0° in the other names) (seen in: T3)
