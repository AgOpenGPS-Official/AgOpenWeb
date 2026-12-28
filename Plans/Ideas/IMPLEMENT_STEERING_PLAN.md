# Implement steering: a GPS on the implement, the tractor steered for it

**Status:** research written up 2026-12-24, from the full papers and the code of three
forks; the first proving step (real logs, steering nothing) run 2026-12-26 to 28 on five days of
logs from the renatorgr fork (four of slope tests, one of real sowing), and the design changed in
five places from it. Nothing agreed, nothing built. An enhancement: no code before Release 1.
**Scope:** passive steering (the tractor is steered so a trailed implement stays on the line), with
the place active steering (the implement has its own actuator) would take later.
**Prompted by:** the tool-steer slot left in the GPS cycle (`GpsPipelineService.ProcessCycle`, after
`GuidanceStep`), and two forks of AgOpenWeb that already try it.

## The problem

A trailed implement leaves the line for two reasons, and the sources solve them apart:

- **Off-tracking on curves.** Geometry: the implement runs inside the tractor's path. It needs the
  lengths, not a second receiver.
- **Drift on slopes and under uneven draft.** Not in the lengths. The implement must be measured.

Three facts set what any passive correction can do. All three are measured, not assumed:

- **The implement is slow.** Its heading follows the tractor's with a time constant of the
  hitch-to-axle length over the speed (Karkee: 3.72 m gives 3.7 s at 1 m/s, 0.8 s at 4.5 m/s). A
  free-trailing implement 4.2 m behind the hitch took 14 m to settle a 1 m step (Werner). Trimble's
  simulation of a 10 m boom at 2 m/s: the tractor settles in 40 m, the implement in 90 m.
- **It first moves the wrong way.** The hitch is behind the rear axle, so steering swings it
  opposite before the implement follows (a right-half-plane zero at speed over axle-to-hitch
  length; Werner, Karkee). Werner: "a challenge for classical PID control".
- **Tractor and implement cannot both be on the line.** On a slope or a curve one of them is off it
  (Werner: "zero steady-state error can only be achieved for one controlled output"). With the
  implement on a 20 m circle the tractor ran 28 cm outside; on a 20° slope, 25 cm uphill.

## What is published

### Papers, read in full

| Source | Implement | Sensors | Control | Tested | Implement error |
|---|---|---|---|---|---|
| Werner 2015 (dissertation), "variant 4" | Unsteered, tractor's front wheels only | Two RTK per body, 10 Hz | LQR as static feedback on four errors, integral on the implement's lateral error, tractor curvature feed-forward | JD 6210R, 3 m/s, level loam; slopes in simulation only | 20 m circle: 0 mean, 3.1 cm SD. Clothoids: about 7 cm SD (R 57 m), about 20 cm (R 19 m), no better than trailing. 1 m step: "very long time to settle" |
| Werner 2015, steered implement | Steerable wheels and drawbar | as above | The same with the implement's actuators | as above | 2 to 3 cm SD, curves included |
| Wang et al. 2024 | Unsteered | One RTK per body, 10 Hz, no hitch sensor | Backstepping on the trailer's lateral, heading and hitch-angle errors, fuzzy gain; replaces the steering law | Small electric car and trailer, 1 m/s, level soil | Whole U-turn run: mean 1.0 cm, max 9.0 cm; a tractor-only Stanley 8.7 and 25.9 cm |
| Cariou et al. 2010 | Unsteered | RTK on the vehicle only, a hitch-angle potentiometer | Slip angles from an observer; a cascade through the hitch angle; replaces the steering law | 650 kg robot, 1.4 m/s; a side slope to 25 % | Within ±10 cm, 20 cm overshoots at each change of curvature; 15 cm steady on circles without the slips |
| Bevly 2001 (Stanford thesis) | Unsteered 7.9 m chisel plough | One RTK antenna at the implement's rear, four on the tractor, 5 Hz | LQR on the implement's error, the hitch angle and the tractor's heading error; no weight on the tractor's position, no integral, no curvature feed-forward; 0.5 rad/s bandwidth | JD 8400, about 2 m/s, flat ground only | Straight: 1.4 cm mean, 6.5 cm SD over four runs. 17.5 m arc: 2.5 cm mean, 3.5 SD, the tractor about 1 m outside. A steady offset near 10 cm on the flat, left unexplained |
| Karkee 2009 (thesis) | Unsteered grain cart | Two RTK per body, 5 Hz | Open-loop model study; LQR in simulation, the implement's position not in it | JD 7930, 1 to 4.5 m/s | Not reported |
| Kayacan et al. 2014–15 | Steered trailer | One RTK per body, 5 Hz, angle sensors | NMPC with a moving-horizon slip estimator, about 7 ms a solve | Small tractor, 1 m/s | Straights 3 to 5 cm mean; curves 29 to 76 cm |
| Backman, Oksanen, Visala 2012 | Steered drawbar | No implement GNSS; a laser to the last pass's furrow | NMPC, 100 ms, 1 to 3 s horizon | Valtra T190 and a seed drill, 8 to 12 km/h | Straight −0.4 cm mean, 1.4 SD; curved −3.7 mean, 10.8 SD |
| Murillo et al. 2022 | Unsteered, behind an articulated tractor | None (simulator state) | NMPC | Gazebo only | Under 1 cm on rows, under 12 cm in 5 m turns; 3.8 m when only the tractor is tracked |

What they agree on:

- **A kinematic model is enough at working speeds.** It matches the dynamic model's main behaviour to
  about 4.5 m/s and steering no faster than about 1 rad/s (Karkee, Werner). But a feedback designed
  on it went unstable at 4.5 m/s against a model with tyre relaxation length (Karkee): a design is
  tested against such a model, not only its own.
- **The tractor's error stays in the objective.** With the implement weighted as the tractor, the
  system oscillated or was unstable (Kayacan: the trailer weighted 100 times less; Backman: 20 times).
- **An integral beats a slip estimator for the drift.** Werner tried both: the integral is simpler and
  removes any constant disturbance; his EKF took sensor offsets for slip and, in the field, gave the
  implement's slip the opposite sign to the physics, with two antennas per body.
- **Curve transitions are the hard part.** Werner's tractor-only control was no better there than
  letting the implement trail; Cariou and Kayacan show the same. All put it down to no look-ahead.
- **For an unsteered implement, plan the tractor's path.** Werner's own advice: "planning a separate
  tractor path accounting for the required offsets", as John Deere iGuide (Kormann and Thacher 2008):
  the tractor's controller fed lateral and heading offsets worked out from the slope angle, the path
  and the implement's measured position. Backman describes iGuide as an offset in proportion to roll.
- **Take the line on the tractor first.** Werner: acquire by the tractor's error, then switch to the
  implement's.
- **None tested a side slope with a real tractor and a passive implement.** Cariou's robot is the
  only slope run. Bevly: "no conclusions can be drawn at this time as to the controller's
  effectiveness as trajectories become more demanding and slope angles increase".
- **The implement's turning point moves with its depth.** Bevly's plough turned about a point 4.42 m
  behind the pin in the ground and 5.63 m lifted (5.0 and 5.8 m by the tape): a length from the
  profile is 3 to 12 % out, and "quite dependent on implement depth".
- **The hitch angle from the two positions is good to about 1°** (Bevly, no hitch sensor), and the
  linear model to 20 to 30° of it.
- **A mounted tool in the ground changes the tractor's own steering.** A ripper at 30 cm gave 32 %
  less yaw per degree of steer, and gains set for the wrong load or speed were slow or unstable
  (Gartley 2005). A trailed implement changed it little (Bevly).

Corrections to what is often cited: the "Lombard et al. 2026" paper is about a single vehicle; Ou et
al. 2023 is a tractor alone in simulation; Oksanen and Backman's "Implement guidance model for
ISO 11783 standard" is IFAC-PapersOnLine 49(16), 2016, not 2013; Wang's abstract swaps its two
figures (65 % is the maximum, about 88 % the mean).

### John Deere iGuide: what the product does

From its Operator's Manual (OMPFP10808, 2011, read in full). Kormann and Thacher's paper on it
(AgEng 2008, Crete) is not online; the control law inside is not published.

- **Two numbers to tune.** *Slope compensation*, in cm per degree of the tractor's roll ("on a 5
  degree slope with a value of 2.54 cm/degree this will move the machine 12.7 cm up the hill"; "a
  look-ahead for the vehicle"), and *sensitivity*, one gain on the implement's measured error
  ("a reactive system and can only respond to implement errors"; too high and it oscillates).
- **The slope value is learned by a calibration the operator starts and accepts**: the implement's
  error over the roll angle. Not under 2° of roll, not on tight curves, not where the roll may change
  side, not while taking the line. Usual values 1.3 to 8.9 cm per degree, rising with the slope; one
  found at 2 to 5° "may not be ideal for larger roll angles".
- **Curves by the lengths, trimmed through one of them**: "If the implement consistently tracks inside
  curve, increase control point offset."
- **Limits it states**: pull-type implements only (no 3-point, no tow-between cart, no reverse); "may
  not perform as well in tight turns or end turns ... especially on severe slopes"; degraded when the
  tractor crabs. RTK on both receivers; the implement's receiver over 2 m behind the connection point
  and as near the control point as it can be.
- **Coming out of a turn**: engaged late it weaves ("S-ing"); the manual has the operator resume
  during the turn.
- **The one figure**: "up to a 60% improvement" in seed within ±5 cm. No slope angles, no curves.
- Others on it: "only efficient once in steady-state" (Cariou); "intended to be used mainly on
  straight driving lines" (Backman).

### The curve geometry

The trailed model's steady curve, as Deere published it (Rekow, US 7,509,199, 2006; two forms put
right: the source prints the first radius with a length added to a length squared, and the
iteration step as `e / b`). No implement sensor is in it, and no slope:

```
dγ/ds = ρ(1 + (a/b)·cos γ) − sin γ / b            the hitch angle along a path of curvature ρ
e     = (1 + (a/b)·cos γ) / R_t − sin γ / b       its residual; γ ← γ + e·b until settled
R_i   = R_t·cos γ + a·sin γ                        the implement's radius for the tractor's R_t
R_t   = √(R_i² + b² − a²)                          exact; the first guess
Δy_ss = (R_t − R_i) + R_t(1 − cos(l_GPS / R_t))    the tractor's steady offset
dΔy/dt = (V / 2b)(Δy_ss − Δy)                      through a transition
```

Geometry tells too much: 36 cm of cut-in at 20 m radius for Werner's rig, 28 cm measured.

## What exists near AgOpenWeb

Read from the code (clones of 2026-12-24); nothing built or run.

| | Twol (`farmerbriantee/Twol`) | `renatorgr/AgOpenWeb` | `customfordfan/Claudesteer` |
|---|---|---|---|
| What is changed | The Pure Pursuit goal point, moved sideways | The vehicle position given to guidance, moved sideways | The wheel angle, from its own Pure Pursuit on a planned path; the app's output replaced |
| Stanley | Nothing steered | Works (pivot and steer axle both moved) | Refused |
| Slope drift | An integrator: `−error × gain` (0.2 to 0.6, by the error) every 2 cycles, ±1 m | Unity gain on the mean slip over 10 m, 2 cm per metre, ±20 cm | Slip angles from roll, pitch and curvature plus EKF biases, learned per pair |
| Curves | `curvatureGain / R` metres (default 5: 10 cm at 50 m), no lengths | Not measured past 10° of hitch; a learned slip per degree of roll | The chain model rolled out 25 m ahead |
| Lag, wrong-way start | Not handled | Through the mean and the rate, the same for every length | In the model |
| Implement fix | Latest heard, no pairing in time, no staleness check; dual antenna only | Paired by GNSS time (2 cs), RTK fixed both | Each on its own clock in the EKF, RTK fixed both |
| In a turn | Reset | Eased back; no slip for 15 m after | Biases held, and for 30 m after |
| Implement fix lost | Old one reused | Eases back to the pass after 10 m | AutoSteer off after 0.3 s |
| Size | A branch of `CGuidance.cs` | About 1,500 lines with the receiver | About 12,200 lines, 7,350 of tests |
| Evidence | None in the repo | Field figures in comments; four days of logs (below) | Simulator only |

### renatorgr: the field figures (code comments; the logs of 23 to 27 Dec are read below)

- 3 Dec 2026, 72 min of straight passes: the drill 5.1 cm left on average, over 10 cm off 15.5 % of the
  time. Replayed with the shift: 0.5 cm, 3.8 %.
- Slip per degree of the tractor's roll: 0.83, 0.89 and 0.82 cm on three days, with 2 to 4 cm left of
  the model on level ground.
- 24 Dec, a slope test: the option made it worse, the drill 20 cm off for 15 m where it was 4 cm
  with it off. The swing out of the turn had been taken for slip. The fix (15 m to settle, the roll
  for the start of a pass) is replayed, "Not driven yet".
- A drill that lost RTK was drawn 1.5 m aside and 36° turned: an implement not RTK fixed gets no pose.

### Claudesteer: what its simulator runs found

- A U-turn spoils a plain estimator: the unexplained error went into the receivers' wander, "the drill
  31 cm off its line there, where tractor-only was 8". Hence the hold through a turn and 30 m after.
- Level, straight ground is handed back: the whole plan scaled to nothing there, since a flat pass was
  slightly worse than tractor-only (p95 2.96 cm against 2.87).
- A stop for "the error keeps growing" was built and taken out: it took AutoSteer off round ordinary bends.
- Its model is fitted to its own first simulator; on the second, written apart, targets were missed
  (tow-between on a side hill 6.7 to 7.2 cm against 5; a 3-point on a terrace curve 14 to 20 against 10).
- A solve grew from under 2 ms to about 5 ms on a PC; nothing measured on a Pi or tablet.
- Its simulator gives about 1.8 cm of slip per degree of roll; renatorgr measured half that on a drill.
- "An integral trim on the line" is listed as tried and not kept, with no reason or figures left.

### Shared practice in the two AgOpenWeb forks

- One `$PANDA` or `$PAOGI` per fix to UDP 9990 from an AiO board in an "Implement" role
  (`renatorgr/Boards`); nothing of it on 9999. The board's WORK input is a last field, `W1` / `W0`.
- The implement's own roll, with its own zero (on level ground, or by turning round).
- The working point is the model's pin, minus the model's length, along the line from the antenna to
  the pin: a wrong hitch or tool length reads as a steady slip.
- No slip is taken with the implement lifted; without a WORK input nothing is corrected.

### Active steering in Twol

The app sends the tool's cross-track error in PGN 233 (millimetres, with the tool's speed and a manual
PWM); a Teensy drives the actuator by P and D on that error. The actuator's position sensor is an end
stop and a display, there is no integral, and no gate in a U-turn. Settings are PGN 232 and the
module's source id 226: the Tool Steer section of `Docs/PGN.md` (231, id 122), which no code here
uses, does not match and is to be put right from Twol.

## What real logs say

Step 1 of "Proving it", run 2026-12-26 and 27. The logs are Renato's (`renatorgr`), from his slope
tests of 23, 24, 26 and 27 December 2026: one row per implement fix at 10 Hz, 69 passes in three
fields on straight lines, a contour curve and S-curves (to 45 m radius, on 27 December to 30 m), the
tractor's roll to 9° either way, about 7 km/h. Each strip of 24 December was driven with his option
off and on; 27 December has option-off and option-on passes on fresh ground, and the measured wheel
angle. 28 December is a day's sowing, not a test ("A day's sowing"). Not in the repo. The passes
were cut again here from the raw rows and the field's tracks, not taken from his tables.

**The rig.** Case IH Maxxum 135 (wheelbase 2.65 m, pin 1.70 m behind the axle) and a trailed 4.1 t
no-till drill: two rows of discs 2.00 and 3.05 m behind the pin, wheels at 4.15 m (off the ground at
work). Two antennas per body, the drill's 3.7 m behind the pin and 2.14 m high, RTK fixed on both.

### The plan's three questions

- **Is the implement's error steady on a slope? Yes.** Along a pass the slip (the drill against the
  trailed model) varies by 2 to 3 cm (SD); under 1 cm of that changes faster than 10 m. It is slow
  enough for an integral.
- **Does it follow the roll? Yes, by a value that changes with the field.** 0.83 cm per degree on
  24 December (r 0.75 over 5 m pieces), 1.39 on 26 December in another field (r 0.94) and 1.19 on
  27 December in a third (r 0.95, against a model turning at 3.3 m), the same rig.
  Along a pass it moves with the roll at about the same rate. On 26 December it was steeper past
  1° either way (1.7 to 1.85) than overall: rising with the slope, as iGuide's manual says.
- **What does a turn do? The swing reads as slip.** In the first 15 m with the discs down the largest
  "slip" was 12 to 14 cm (median of the passes; worst 58 cm). The drill's first 25 m are 15 to 19 cm
  RMS off its line whatever correction is replayed. Renato's own settling tables: 9 of 12 passes
  within 10 cm in 10 m or less, the others 21 to 35 m. His option of 24 December, with no wait, made
  some starts worse; his next build waits 15 m.

### What was not expected

- **5 cm to the left on level ground**, on every day and both ways (fits: −4.3, −5.2, −5.3 cm
  at zero roll; −3.7 on 27 December, with the drill's roll zero set another way: 0.4° is 1.5 cm).
  The drill's own heading is 1.1° off its track there, so it is the drill and not a measure: its two disc rows are angled opposite ways. Bevly's unexplained 10 cm on the flat may be
  the same. A tool offset had hidden most of it.
- **The turning point moves 1.2 m with the discs.** The trailed model run from the pin's path fits the
  drill's heading best at 3.2 to 3.6 m behind the pin with the discs down and 4.5 to 4.7 m on its
  wheels (Renato: 3.1 to 3.65 and 4.5 to 4.6). Neither is a length on the drawing: the discs' middle
  is at 2.55 m, the wheels at 4.15 m. The 30 m bends of 27 December settle it: a trailer turning at
  3.3 m leaves 1.8 cm (SD, after the slip by roll), one at 4.15 m leaves 6.3 cm; a straight line and
  a 100 m curve cannot tell the two apart. The sowing of 28 December, with bends to 10 m, gives 3.2 m.
- **The two rolls differ.** Drill and tractor by 1.0 to 1.3° (SD over 5 m pieces): 4 to 5 cm at the
  drill's antenna height.
- **Pairing by GNSS time works.** 99.4 to 99.9 % of the drill's fixes paired on 24, 26 and
  27 December, one gap a day in its stream.

### The integral replayed

On the passes driven with the option off, the correction worked out row by row and the drill's place
moved as it would have been: a moved line taken by the tractor over 2 m and by the drill 3.3 m after
that, the slip unchanged. A replay, not a drive. Checked on 24 December's pairs: the option-on
passes with their logged shift taken back out came within 1.4 cm (SD 1.4) of the same strip driven
off. Drill off its own line after the first 25 m, RMS and the share of the way over 5 cm off:

| | 24 Dec, 19 passes | 26 Dec, 9 passes | 27 Dec, 6 passes |
|---|---|---|---|
| As driven | 4.2 cm, 24.5 % | 7.9 cm, 48.3 % | 4.8 cm, 23.8 % |
| The roll alone, another day's values | 4.2 cm, 24.8 % | 5.1 cm, 27.4 % | 3.8 cm, 16.6 % |
| Integral on the drill's error, 11 m response | 3.0 cm, 9.7 % | 4.4 cm, 12.2 % | 4.2 cm, 16.8 % |
| Roll start and integral, held 15 m | 3.1 cm, 11.1 % | 4.0 cm, 11.4 % | 3.9 cm, 17.2 % |
| Measured, the fork's option on | 3.7 cm, 13.5 % | not a test (a wrong roll zero that day) | 3.8 cm, 17.4 % (other passes) |

The passes as driven had a tool offset of 4 cm in them, which made up for most of the drill's 5 cm at
level; the level part of a stored value is counted against it.

- **Neither part does it alone; together they are the best, or within 0.1 cm of it, each day.** The
  roll alone is as good as its stored numbers: nothing gained on 24 December with a level value 2 cm
  out, 5.1 cm on 26 December where that day's own values would have given 4.1. The integral alone
  made a good pass worse on 27 December's 100 m curve (3.0 to 4.0 cm), where there was little to
  correct; with the roll start it was 2.5.
- **The gain is not delicate.** A response over 7 to 16 m (2 to 5 of the drill's turning lengths)
  gives the same; over 4 m is worse.
- **The tractor pays little.** 95 % of the way it is within 12 cm of its pass as driven, 13 to 14 cm
  with the correction (24 and 26 December).
- **Curved passes gain as much as straight ones** down to 45 m radius (26 December: 10.2 to 4.0 cm
  RMS). **In 30 m bends less**: 6.5 cm as driven, 5.2 to 5.5 with any of the corrections.
- The measured figure depends on where a pass is taken to start: the fork's option on is 4.5 cm RMS
  on 24 December counted from 15 m after the turn, 3.7 from 25 m, 3.2 from 40 m. Renato's own count
  (from the line's start, two passes with an obstacle left out) is 4.4 cm off, 2.9 on.

### The option measured on fresh ground

27 December: twelve passes on ground not driven before, the drill's roll zero right all day, two
passes with the fork's option off and two with it on for each line. Drill off its own line from 45 m
after the turn, RMS (Renato's count is the same within 0.2 cm):

| | Option off | Option on |
|---|---|---|
| Straight across the slope | 3.8 cm | 2.3 cm |
| Curve of 100 m radius | 2.6 cm | 2.2 cm |
| S-curve of 30 m radius | 6.9 cm | 5.1 cm |
| All, and the share over 5 cm off | 5.1 cm, 25.7 % | 3.6 cm, 15.1 % |

- **The option does not change the slip.** On the option-on passes what the roll leaves of the slip
  does not follow how far the line was moved (−0.04 cm per cm, r −0.09). The −0.28 of 24 December
  was the first drive's slots under the second: the loop's gain is 1.

### Tighter curves and the wheel angle

From 27 December, the option-off passes.

- **In a bend the tractor is not on its line.** At 30 m radius it ran 14.5 cm to the outside, both
  ways round, and the drill 2.7 cm to the outside. The lengths alone put the drill 12.4 cm inside
  the axle's path there: on this rig the tractor's own error is as large as the geometry and takes
  it out. The lengths' curve term added on top made the replay worse (9.5 cm RMS in the 30 m bends
  against 5.4 without it).
- **The tractor turns less than its wheels say.** Its yaw rate is 0.82 of speed × tan(wheel angle) /
  wheelbase (r 0.98), and a curve takes 14 % more wheel angle than the bicycle model gives.
- **The wheels do what is asked**, 0.3 s later: within 0.13° (SD) of the asked angle once that delay
  is taken out, 0.1° apart on average.
- **No crab on these slopes.** Neither the wheel angle nor the heading against the axle's course
  changes with the roll (0.00 and 0.01° per degree, the roll to 8°).
- What is left in the 30 m S-curve is in the bends and is the tractor's: it moves 13 to 14 cm (SD)
  about its line along such a pass, the drill 4 to 6 cm.

### A day's sowing: bends to 10 m, mud, the WORK switch

28 December: 2.2 ha sown in a fourth field (no boundary), every strip once, about 7 km/h, the fork's
option on all day. 8.3 km with the discs down, the roll to 6° either way; AutoSteer on 56 % of the
metres, the bends driven by hand. So the bends show how the drill follows the tractor, not what
guidance does in a bend, and no pass has the option off. Read here from the raw rows with a trailer
model written apart from Renato's; his tables agree except in the length.

Drill off the trailed model, after the slip by roll and climb, by the length the model turns at
(RMS, and the share of the way over 5 cm off):

| Radius of the bend | Metres sown | 3.2 m | 4.15 m (the wheels) |
|---|---|---|---|
| Over 200 m | 2403 | 1.8 cm, 2 % | 3.4 cm, 7 % |
| 60 to 200 m | 2668 | 2.0 cm, 2 % | 4.3 cm, 11 % |
| 30 to 60 m | 915 | 2.6 cm, 5 % | 7.4 cm, 28 % |
| 20 to 30 m | 358 | 3.3 cm, 9 % | 9.5 cm, 44 % |
| 10 to 20 m | 542 | 3.5 cm, 12 % | 11.8 cm, 60 % |
| Under 10 m | 278 | 3.7 cm, 17 % | 11.8 cm, 63 % |

- **One length holds from the straights to under 10 m radius: 3.19 m.** The same for left and right
  bends (3.17 and 3.14 m) and for each half of the day (3.19). In the first 5 m after a bend it
  leaves 2.7 cm where the wheels' length leaves 7.1; from 15 m on the two are the same (1.5 cm).
- **A stepped model is out by half its step.** Renato's fit gave 3.31 m and the first one here
  3.07 m, on the same rows: both step every 0.25 m, one moving the axle along its old heading, the
  other putting it behind the new pin. The hitch equation with mid-point steps gives 3.19 m at
  0.25, 0.1 and 0.05 m, and the two others close on it as the step shrinks. The app's model steps
  every control tick (2 cm at 7 km/h), so 1 cm there; a fit of logs at 10 Hz must take it out.
  27 December's 3.3 m was such a fit, by the second rule: about 3.4 m.
- **The slip by roll in a fourth field: 0.93 cm per degree, 3.5 cm left at level** (1481 m of
  straights). With the slope along the pass in the fit: 0.83 cm per degree, and 0.27 cm further left
  for each 1 % of climb. The climb is not settled: Renato finds the tractor's roll changing with
  it too, as a roll sensor turned in its mount would do.
- **This mud made no difference that can be seen.** On 288 m of straights in the four places the
  driver marked, at 6.5 km/h, the model leaves 2.8 cm RMS, against 1.8 in the rest of the field and
  2.3 in the rest of that part of it; what changes within 10 m is 1.35 cm against 1.20 and 1.50.
  A small sample, of mud that could be sown at 6 to 7 km/h.
- **A rock slab level with the ground did**: 4.3 cm RMS over 54 m of four slow crossings, 2.2 cm
  on the 323 m either side, to no fixed side.
- **The option on the straights** (1198 m by AutoSteer): the line moved 3.4 cm on average (−3.8 to
  11.0), and what it left of the slip is 1.6 cm RMS, 1 % of the way over 5 cm.
- **The tractor ran 3.6 cm to one side of the line it was given**, both ways (3.9 and 3.2 cm; SD
  2.5). Not the option: the pieces with no shift read the same (3.3 cm), and it does not follow the
  shift (−0.12 cm per cm, r −0.18). Renato's count for 23 to 27 December is 0.3 to 1.4 cm. Not
  explained; the measured wheel angle averaged 0.32° on these straights. The field file has no
  tracks, so the drill against its own pass could not be counted this day.
- **The WORK switch dropped out 1062 times**, 930 of them for under 3 s. With those bridged it was
  off for 719 of the 8285 m in work (8.7 %): 0.21 ha sown and not painted. It follows the drill's
  roll: 0.4 % of the time with the left side down over 4°, 5 to 7 % near level, 17 % at 3 to 4°
  right side down, 34 % over 6°. A switch, not the app; but the design leans on this input (the
  hold, the change of turning length, the sections in the fork).
- **The tractor's yaw rate is 0.85 to 0.87 of what its wheels say** down to under 10 m radius and
  29° of wheel angle (0.82 on 27 December).
- The drill was RTK fixed on 97.6 % of the rows in work, the tractor on all. The trailer model
  here, at the app's 4.15 m, is within 0.14 cm (SD) of the app's own once 20 m into a stretch.

### Limits

One tractor, one drill, four fields. Mud in one of them, a little. Bends under 30 m radius only
driven by hand: the drill behind the tractor is known there, guidance in such a bend is not. Six
option-off passes on 27 December, two for each line. A 22.5 m S-curve was started and not finished
(the planner ended the pass in its first bend, #1237). The 26 December option-on passes are not a
test. The integral has not steered anything yet.

## The design proposed

Keep the steering there is; change the path it follows. The tractor's offset is a planned one for the
curve ahead plus a slow integral for the drift.

### Rules

1. **The implement's working point is what is kept on the line, within a limit on how far the
   tractor leaves it.** The tractor's own error stays in the control.
2. **The steering law is not changed.** The vehicle position given to guidance is moved, as the
   renatorgr fork does, so Pure Pursuit and Stanley both work and the operator's tuning stays.
3. **Drift is taken out by a slow integral on the implement's measured error**, started from two
   numbers of the implement: its offset on level ground (centimetres; the drill of the logs runs 5 cm
   to one side) and centimetres per degree of the tractor's roll. Both measured from the implement's
   error, shown to the operator and theirs to trim (as iGuide); the roll value not learned under 2°
   of roll or on a curve. They are a start only: the roll value was 0.83, 1.39 and 1.19 in three
   fields. In the replay neither the start nor the integral did it alone, and the two together were
   the best or within 0.1 cm of it each day. No slip estimator in the first design.
4. **Curves come from the lengths and from where the tractor itself runs in a bend, looked at
   ahead.** Deere's kinematics on the curvature ahead of the implement, less the tractor's own error
   in the bend, which is measured and not taken as zero (the logs' tractor ran 14.5 cm outside at
   30 m radius, as much as the lengths ask for), with the integral closing what is left. No curvature
   gain for the operator; two lengths to trim, the implement's turning point in work and lifted (3.2 m
   and 4.5 to 4.7 m on the drill of the logs; in work it held from the straights to bends under 10 m),
   changed over by the work input.
5. **The response is set by the implement's length and the speed**, not by fixed metres: nothing asked
   of the implement faster than it can follow. In the replay 2 to 5 turning lengths gave the same
   result, and faster was worse.
6. **The line is taken on the tractor first**; the correction comes in once the implement follows.
   No overshoot to bring it on sooner.
7. **Held through a turn** and until the implement has followed the tractor again (some 15 m in the
   logs: the swing behind the tractor reads as slip). **Not handed back on level ground**: an
   implement may run to one side there too, and the level offset is part of the correction.
8. **Faulty input is reported, not smoothed.** The implement's stream gets the data-quality sensors
   the tractor's has.

### Parts

1. **The implement's fix.** A second receiver on a port of its own, each fix paired with the
   tractor's of the same GNSS instant, both RTK fixed, the antenna brought to the ground with the
   implement's own roll (the tractor's differed from it by 1.0 to 1.3° in the logs). Sensors for
   arrival, fix time and refused sentences (`IDataSensor`).
2. **The implement's error.** The working point's distance from the pass, and what the trailed model
   in `ToolPositionService` would give: the difference is what the model cannot know. Torriem's
   algorithm there is the stepped form of Deere's hitch equation.
3. **The planned offset.** From the curvature ahead of the tractor and of the implement (taken apart,
   a short time ahead of each, as Werner) and the lengths: the tractor's lateral and heading offset,
   shaped through transitions over the implement's length.
4. **The drift integral.** On the implement's error, its rate tied to length over speed. Werner's
   rules against wind-up: held when the steering is at its limit or the error large, its rate limited,
   its total bounded. Held when lifted, reversing, in a turn, under 2 km/h, or with no fresh RTK pair.
5. **Limits.** The total offset bounded; the tractor's heading not asked to be zero on a slope (Werner's
   crabbed 2 to 3° on 20°; the logs' tractor did not, to 8°). The operator sees both numbers: the
   implement's error and how far the tractor is off the line.

### What to expect

- Straight passes on a slope: the implement within a few centimetres once settled (Werner 3 cm SD;
  the replay on the logs 3 to 4.4 cm RMS; measured with the fork's option on fresh ground, 2.3 cm
  where it was 3.8), the tractor up to some 25 cm uphill.
- Steady curves: the same, the tractor outside.
- Into and out of curves: little better than a trailing implement unless the planned offset is good;
  this is where the work is, and where every source is weakest. The logs' 30 m S-curve: 5.1 cm RMS
  with the fork's option against 6.9 without, most of what is left the tractor's own path.
- After a turn: nothing for the first metres, by rule 7. The logs' first 25 m are 15 to 19 cm RMS
  with or without a correction: that is the turn's hand-over, not this design's to mend.

### Why not the others

- **A line shift from a mean** (renatorgr): the nearest to this, and its position offset is taken.
  It has no curves, one response for every length, and it is measured after the fact.
- **A goal-point integrator** (Twol): Pure Pursuit only, no account of the lag or of time.
- **A planner with learning** (Claudesteer): replaces the steering output and refuses Stanley, 12,000
  lines on simulator-fitted values, and on a real vehicle MPC did no better on curves (Kayacan).
- **Backstepping on the implement** (Wang) and **Cariou's cascade**: replace the steering law; tested
  at 1 to 1.4 m/s on small vehicles; Cariou's needs a hitch-angle sensor.

### Where it goes in AgOpenWeb

- A service for the implement's fix and one for the correction, registered in `BackendServices.cs`,
  each stating its thread; nothing added to `MainViewModel`.
- A step in the GPS cycle at the named slot; its offset is an input of the next cycle's guidance
  (100 ms late, against a lag of seconds).
- Settings with their rules in `SettingRules`; the receiver's measures in the tool profile.
- The 3-point placement of #547 is the base for mounted implements.
- Active steering later: the implement's error is what PGN 233 carries.

## Proving it

1. **Real logs first. Done 2026-12-27** ("What real logs say"): the error is steady on a slope, it
   follows the roll, a turn's swing reads as slip for some 15 m, and the roll start with the integral
   replayed takes the share of the way over 5 cm off from 25 to 11 %, from 48 to 11 % and from 24 to
   17 % on three days. It was **the decision point** for steering code; what it does not cover: a
   second rig, deep mud, guidance (not the driver) in curves under 30 m radius.
2. A unit test: the trailed model here against Deere's steady-curve geometry.
3. A simulator that slides, written apart from the controller's model and with tyre relaxation
   length, since a design good on a kinematic model went unstable against one (Karkee).
4. The loop closed: straight passes on a side slope, then steady curves, then transitions, then the
   way out of a turn.

## Not decided

1. The first scope: trailed implements only, as Deere, or mounted too?
2. The implement's fix lost: the correction eased out (renatorgr) or AutoSteer off (Claudesteer)?
   Proposed: held briefly, then AutoSteer off with the reason. No stop for the distance off the line.
3. Is the implement's own roll required? An antenna at 2.2 m on 7° is 27 cm; borrowed from the tractor
   it was 23 cm out on a terrace ridge (Claudesteer). The logs say yes: the two rolls differ by 1.0 to
   1.3° (SD), 4 to 5 cm at the drill's antenna.
4. Without a WORK input: refuse, or take the app's own section state? The logs make it needed for
   more than the hold: the turning length changes by 1.2 m with it, and putting the discs down moved
   the drill about 6 cm (Renato's count). And it has to be a good one: on the sowing day the fork's
   switch dropped out 1062 times, for 8.7 % of the way in work and a third of the time on a 6° lean.
   A WORK input that chatters is faulty input (rule 8): a sensor for it, not a bridge over the gaps?
5. The forks' port and sentence (UDP 9990, PANDA/PAOGI, `W1`/`W0`), so their boards work here?
   Anything on the network can send to it, and with the work-switch option that switches sections.
6. Do sections and coverage use the measured position? A switch of its own in the renatorgr fork.
7. A ceiling on the working speed: the kinematic model holds to about 4.5 m/s (16 km/h).
8. One antenna on the implement, or two? Twol needs two; Werner and Karkee used two for the heading.
9. The tractor's own error in a bend (14.5 cm outside at 30 m radius on the logs' rig, the tractor
   turning 0.82 of what its wheels say): the guidance's to put right first, or part of this correction?

## Not read

- Kormann and Thacher 2008, "Development of a passive implement guidance system" (AgEng 2008,
  Hersonissos; CABI record 20083323720): not online, a library request. The iGuide manual was read
  in its place.
- Bevly and Parkinson's ION GPS 2000 paper and their 2007 IEEE paper (paywalled; the thesis covers them).
- Werner's chapter 2 in full and his dynamic model's matrices; Karkee's chapters 1, 2, 4 and 6.
- Oksanen and Backman's 2016 paper itself (their 2015 working paper was read in its place).
- A real two-receiver log from a second rig (the one read is in "What real logs say").

## Sources

- Papers: [Werner 2015](https://web.archive.org/web/20240809061809id_/https://kluedo.ub.rptu.de/frontdoor/deliver/index/docId/4401/file/Wer15_Dissertation_Centimeter-Level_Accuracy_Path_Tracking_Control_of_Tractors_and_Actively_Steered_Implements.pdf),
  [Cariou et al. 2010](https://gcp-web.sjsu.edu/people/burford.furman/docs/me190/Path%20following%20of%20a%20vehicle-trailer%20system%20in%20presence%20of%20sliding.pdf) and [their headland paper](https://www.scitepress.org/Papers/2010/28755/28755.pdf),
  [Wang et al. 2024](https://www.frontiersin.org/journals/plant-science/articles/10.3389/fpls.2024.1513544/pdf),
  [Karkee 2009](https://dr.lib.iastate.edu/entities/publication/101b2891-f1e8-4b83-a970-b377a2ff0f9a),
  Kayacan et al. ([centralized](https://arxiv.org/pdf/2104.01728), [tube-based](https://arxiv.org/pdf/2104.02063), [distributed](https://arxiv.org/pdf/2104.09708)),
  Backman, Oksanen, Visala 2012 and 2013 (Comput. Electron. Agric. 82; Biosystems Eng. 114; reprints in Backman's Aalto thesis),
  Oksanen and Backman (Aalto working paper 2/2015; IFAC-PapersOnLine 49(16), DOI 10.1016/j.ifacol.2016.10.007),
  [Murillo et al. 2022](https://arxiv.org/pdf/2606.31889)
- [Bevly 2001](https://web.stanford.edu/group/scpnt/gpslab/pubs/theses/DavidBevlyThesis01.pdf), [Gartley 2005](https://etd.auburn.edu/handle/10415/354);
  John Deere iGuide Operator's Manual OMPFP10808 (2011)
- The curve geometry: [US 7,509,199](https://patents.google.com/patent/US7509199)
- Deere help: [Implement Guidance](https://displaysimulator.deere.com/onscreen_help/4640/current/en/autotrac_guidance/guidance_information_and_settings_implement_guidance.htm), [implement receiver profile](https://displaysimulator.deere.com/onscreen_help/4640/current/en/implement_profiles/implement_profile_implement_receiver.htm)
- Code: [farmerbriantee/Twol](https://github.com/farmerbriantee/Twol) (65b56e6), [renatorgr/AgOpenWeb](https://github.com/renatorgr/AgOpenWeb) (f034ead) and [renatorgr/Boards](https://github.com/renatorgr/Boards) (d42ea0d), [customfordfan/Claudesteer](https://github.com/customfordfan/Claudesteer) (a14b064)
- Field logs: Renato's (`renatorgr`) slope tests with a trailed drill, 23, 24, 26 and 27 December 2026, and a
  day's sowing with it, 28 December, with his tables and scripts; sent to the maintainers, not in the repo
- AgOpenGPS forum: [Tool Steering](https://discourse.agopengps.com/t/tool-steering/8629), [Control point on implement](https://discourse.agopengps.com/t/control-point-on-implement/9670)
