# Fix against base

Base: `/data/rounds/1204-1602-171d42ff/vt-sweep/base/vehicle-tool-scenarios-report.md`  
Fix: `/data/rounds/1204-1602-171d42ff/vt-sweep/fix/vehicle-tool-scenarios-report.md`

5 new, 0 gone, 1 in both.

## New with the fix

- `SETTING-NO-EFFECT autosteer.manualTurnsEnabled` **Bug** ×1: Manual turns speed limit on: 0 → 1 changed nothing in the steer angle on the ManualTurn probe (seen in: autosteer.manualTurnsEnabled 0 → 1, ManualTurn (autosteer.manualTurnsSpeed:5))
- `SETTING-NO-EFFECT autosteer.manualTurnsSpeed` **Bug** ×1: Manual turns speed limit, km/h: 20 → 5 changed nothing in the steer angle on the ManualTurn probe (seen in: autosteer.manualTurnsSpeed 20 → 5, ManualTurn (autosteer.manualTurnsEnabled:1))
- `SETTING-NO-EFFECT tool.lookAheadOn` **Bug** ×1: Look-ahead on, s: 0 → 2 changed nothing in the sections on the Sections probe (seen in: tool.lookAheadOn 0 → 2, Sections)
- `SETTING-NO-EFFECT tool.turnOffDelay` **Bug** ×1: Turn-off delay, s: 0 → 2 changed nothing in the sections on the Sections probe (seen in: tool.turnOffDelay 0 → 2, Sections)
- `SETTING-UNEXPECTED-EFFECT tool.isSectionsNotZones` **Inconsistency** ×1: Sections, not zones (buttons and map colour only): a display setting changed what AgOpenWeb sends (sections switch differently (14 fixes)) (seen in: tool.isSectionsNotZones 1 → 0, Sections)

## Gone with the fix

None.

## In both

- `SWEEP-BASELINE-DRIFT`
  - base: **Improvement** ×1: the Sections probe on the base settings gave a different result after the group's rows than before (sections switch up to 4.7 m apart (36 fixes)): a setting was not put back, or the app kept state (harness artifact until shown otherwise) (seen in: Sections)
  - fix:  **Improvement** ×1: the Sections probe on the base settings gave a different result after the group's rows than before (sections switch differently (39 fixes)): a setting was not put back, or the app kept state (harness artifact until shown otherwise) (seen in: Sections)
