# The U-turn planner spike: its figures

What the spike of December 2026 measured, kept so that the report in
[../UTURN_PLANNER_PLAN.md](../UTURN_PLANNER_PLAN.md) can be checked and the work of
[../UTURN_PLANNER_BUILD_PLAN.md](../UTURN_PLANNER_BUILD_PLAN.md) held against it. The spike's code is
on the branch `spike/uturn-planner` until the planner has replaced the present method. The raw
results (every walk's turns, the search logs, the harness round's dumps; about 5 GB) are kept by the
maintainer, not here.

| File | What it is |
|---|---|
| [final-run-walks.csv](final-run-walks.csv) | The last full run, walk by walk: 6,528 walks (a field, a track, a rig, the fence soft or hard, a mode, the first turn left or right), each with what the present method and the search planner worked and how their turns scored |
| [harness-round/](harness-round/) | The scenario harnesses with the spike's planner switched on (4 Dec 2026): each comparison's report, the spike's last commit against the commit of `develop` it branched from. The build plan's section "The round, traced" says what each new finding turned out to be |

## The last full run

The present method and the search planner on the same 6,528 walks, driven offline by the spike's
walker (the real GPS pipeline, a bicycle model at 9 km/h). A piece is a stretch of a pass: a pass
cut by a neck, a bay or an obstacle is several. A turn breaks a rule when the spike's scorer finds
it leaving the field, tighter than the radius, the implement over a hard fence, or landing off its
pass or without 20 m of room.

| Set | Mode | Walks | Pieces of pass in the fields | Worked today | Worked by the planner | Change | Turns today | Turns by the planner | Turns breaking a rule today | By the planner | Planner turns over 250 m |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Farm fields, AB lines | normal | 176 | 13,452 | 4,952 | 5,535 | +12 % | 4,765 | 5,353 | 8 | 0 | 4 |
| Farm fields, AB lines | skip1 | 176 | 13,452 | 2,538 | 2,828 | +11 % | 2,361 | 2,647 | 17 | 0 | 1 |
| Farm fields, AB lines | alt1 | 176 | 13,452 | 5,025 | 5,481 | +9 % | 4,846 | 5,297 | 33 | 0 | 8 |
| Farm fields, AB lines | snake1 | 176 | 13,452 | 7,197 | 10,496 | +46 % | 7,019 | 10,320 | 62 | 0 | 20 |
| Farm fields, AB lines | all | 704 | 53,808 | 19,712 | 24,340 | +23 % | 18,991 | 23,617 | 120 | 0 | 33 |
| Farm fields, curves | normal | 16 | 1,002 | 428 | 444 | +4 % | 409 | 428 | 1 | 0 | 1 |
| Farm fields, curves | skip1 | 16 | 1,002 | 221 | 230 | +4 % | 203 | 214 | 0 | 0 | 1 |
| Farm fields, curves | alt1 | 16 | 1,002 | 415 | 429 | +3 % | 397 | 412 | 2 | 0 | 0 |
| Farm fields, curves | snake1 | 16 | 1,002 | 624 | 898 | +44 % | 605 | 882 | 4 | 0 | 14 |
| Farm fields, curves | all | 64 | 4,008 | 1,688 | 2,001 | +19 % | 1,614 | 1,936 | 7 | 0 | 16 |
| Generated fields, AB lines | normal | 576 | 32,630 | 13,336 | 14,014 | +5 % | 12,751 | 13,435 | 62 | 0 | 7 |
| Generated fields, AB lines | skip1 | 576 | 32,630 | 6,844 | 7,149 | +4 % | 6,269 | 6,573 | 82 | 0 | 12 |
| Generated fields, AB lines | alt1 | 576 | 32,630 | 12,890 | 13,712 | +6 % | 12,312 | 13,135 | 141 | 0 | 13 |
| Generated fields, AB lines | snake1 | 576 | 32,630 | 15,978 | 28,361 | +78 % | 15,399 | 27,829 | 271 | 0 | 80 |
| Generated fields, AB lines | all | 2,304 | 130,520 | 49,048 | 63,236 | +29 % | 46,731 | 60,972 | 556 | 0 | 112 |
| Generated fields, curves | normal | 576 | 31,800 | 13,312 | 14,452 | +9 % | 12,747 | 13,876 | 71 | 0 | 4 |
| Generated fields, curves | skip1 | 576 | 31,800 | 6,897 | 7,313 | +6 % | 6,336 | 6,737 | 78 | 0 | 3 |
| Generated fields, curves | alt1 | 576 | 31,800 | 12,896 | 14,176 | +10 % | 12,333 | 13,601 | 165 | 0 | 11 |
| Generated fields, curves | snake1 | 576 | 31,800 | 18,474 | 28,136 | +52 % | 17,931 | 27,563 | 351 | 0 | 42 |
| Generated fields, curves | all | 2,304 | 127,200 | 51,579 | 64,077 | +24 % | 49,347 | 61,777 | 665 | 0 | 60 |
| Generated fields with obstacles | normal | 288 | 18,456 | 3,788 | 7,395 | +95 % | 3,363 | 7,100 | 32 | 0 | 7 |
| Generated fields with obstacles | skip1 | 288 | 18,456 | 2,238 | 3,799 | +70 % | 1,860 | 3,507 | 33 | 0 | 18 |
| Generated fields with obstacles | alt1 | 288 | 18,456 | 3,699 | 7,154 | +93 % | 3,279 | 6,860 | 47 | 0 | 15 |
| Generated fields with obstacles | snake1 | 288 | 18,456 | 3,342 | 15,506 | +364 % | 2,869 | 15,215 | 82 | 0 | 81 |
| Generated fields with obstacles | all | 1,152 | 73,824 | 13,067 | 33,854 | +159 % | 11,371 | 32,682 | 194 | 0 | 121 |
| **All** | normal | 1,632 | 97,340 | 35,816 | 41,840 | +17 % | 34,035 | 40,192 | 174 | 0 | 23 |
| **All** | skip1 | 1,632 | 97,340 | 18,738 | 21,319 | +14 % | 17,029 | 19,678 | 210 | 0 | 35 |
| **All** | alt1 | 1,632 | 97,340 | 34,925 | 40,952 | +17 % | 33,167 | 39,305 | 388 | 0 | 47 |
| **All** | snake1 | 1,632 | 97,340 | 45,615 | 83,397 | +83 % | 43,823 | 81,809 | 770 | 0 | 237 |
| **All** | all | 6,528 | 389,360 | 135,094 | 187,508 | +39 % | 128,054 | 180,984 | 1,542 | 0 | 342 |

How to read it:

- **The walker stops at the first "take over manually"**, so a turn refused counts as everything
  after it unworked. An operator would drive on by hand and switch AutoSteer on again; the build
  plan's plain walk does. The figures compare the two methods under the same rule; they are not
  what an operator would leave unworked.
- **The farm fields were walked without their obstacles** (the spike read their fences only). The
  harness round drove them with obstacles, and found what the build plan settles as "a pass that
  meets an obstacle is driven round it".
- **The rigs are simple**: a mounted tool a metre behind the axle, none to one side, none trailed.
- "Today" is the present method at the commit the spike branched from.

The columns of `final-run-walks.csv`: the set (`farm`, `farmcurve`, `gen`, `gencurve`, `isl`), the
field, the track, the rig (tool width and U-turn radius), the fence, the mode (`snake1` is skip
worked passes), the first turn's side, the pieces of pass in the field, the pieces each method
worked, the turns each made, the turns of each that break a rule, and the planner's longest turn in
metres (with the 16 m of pass at its two ends that the spike's paths carry).
