# Fix against base

Base: `/data/rounds/1204-1602-171d42ff/Isobus/base/isobus-scenarios-report.md`  
Fix: `/data/rounds/1204-1602-171d42ff/Isobus/fix/isobus-scenarios-report.md`

0 new, 0 gone, 2 in both.

## New with the fix

None.

## Gone with the fix

None.

## In both

- `ISOBUS-REQUEST-REFUSED-SILENT` unchanged: **Improvement** ×1: the implement did not take automatic section control and AgOpenWeb said nothing: the button just stays on manual, as if the tap had not registered (AgOpenGPS does the same) (seen in: K2)
- `ISOBUS-SECTION-COUNT-MISMATCH-SILENT` unchanged: **Improvement** ×1: the tool has 20 sections and the implement reports 12; AgOpenWeb paints 20 and says nothing: sections 13-20 show as worked on the map but no implement has them (the heartbeat carries the implement's count, so a one-line warning is possible) (seen in: K7)
