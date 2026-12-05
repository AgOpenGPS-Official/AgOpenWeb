# Fix against base

Base: `/data/rounds/1204-1602-171d42ff/Field/base/field-scenarios-report.md`  
Fix: `/data/rounds/1204-1602-171d42ff/Field/fix/field-scenarios-report.md`

0 new, 0 gone, 10 in both.

## New with the fix

None.

## Gone with the fix

None.

## In both

- `CHECK` unchanged: **Improvement** ×1: offset 0 was turned into 16.0 m without saying so
- `SILENT` unchanged: **Improvement** ×1: wrong input ignored without any message: From Existing: too few parts
- `TRAM-WIDTH-SMALL` unchanged: **Improvement** ×1: tram system 'Tram 1 (AB 0°)' width 0.1 m is less than half the tool (8 m)
- `BND-DEGENERATE` unchanged: **Robustness** ×1: outer boundary kept with 1 distinct points
- `BND-FAR` unchanged: **Robustness** ×1: outer boundary has a point more than 50 km from the field origin
- `BND-SELFX` unchanged: **Robustness** ×2: outer boundary crosses itself (edges 0 and 2, near 50.0,50.0); area and inside/outside tests are wrong for it
- `BND-TINY` unchanged: **Robustness** ×3: outer boundary kept with an area of 0.0 m²
- `INNER-CROSSES-OUTER` unchanged: **Robustness** ×1: inner boundary 2 sticks out of the outer boundary (13 of 17 points outside)
- `INNER-OUTSIDE` unchanged: **Robustness** ×1: inner boundary 1 lies completely outside the outer boundary
- `TRK-FAR` unchanged: **Robustness** ×1: track 'AB 230.1°' has a point more than 50 km from the field origin
