# Fix against base

Base: `/data/rounds/1204-1602-171d42ff/MachineModule/base/machine-module-scenarios-report.md`  
Fix: `/data/rounds/1204-1602-171d42ff/MachineModule/fix/machine-module-scenarios-report.md`

0 new, 0 gone, 1 in both.

## New with the fix

None.

## Gone with the fix

None.

## In both

- `PGN235-16-WIDTHS` unchanged: **Improvement** ×1: PGN 235 says 19 sections but holds 16 widths: a module that adds them up (the sprayer's L/ha) gets 6.72 m of a 7.98 m tool. It is the protocol's size (AgOpenGPS's PGN 235 has 16); a module must not trust the count beyond 16, and AgOpenWeb could say so where the widths are typed. (seen in: K8)
