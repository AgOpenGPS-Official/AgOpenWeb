# Experimental Passive guidance on straight and curved passes

> **Historical experiment.** For current receiver requirements, T-wheel operation and
> recovery after signal loss, use the [Passive guidance guide](PASSIVE_GUIDANCE_README.md).
> Earlier tuning and test results below describe the experimental build.

Use **Tool Config → Passive** in the web UI. Continuous correction is off by default.
It requires engaged autosteer, forward travel on a supported pass, and a recent implement
RTK-fixed fix (UDP 9990). Supported inputs are AiO `$PANDA`/`$PAOGI` and UM982/Bynav
`$KSXT` or `$GGA`/`$GNS` + `$VTG` + `$HPR`. It is not active in reverse, during headland
turns, or in live Contour mode.

Enter the antenna's forward/right offsets measured from the implement's working point.
For tilt compensation, also enter the vertical difference between the antenna and that
working point with the implement level. A height of zero leaves tilt correction off and
preserves compatibility with older tool profiles. A nonzero height requires valid heading
and roll from one dual-GNSS fix or an explicitly enabled [calibrated PANDA IMU](PASSIVE_GUIDANCE_README.md). If unavailable,
Passive correction pauses and clears the learned offset; tractor guidance itself is not
switched off. Verify mount
orientation and the receiver's roll sign before any field use.

The controller softens feedback near the noise floor and increases its retained
counter-draft learning gain on a persistent same-sign error. This does not raise the
configured offset cap or the per-second slew limit. The controller and tilt geometry
are independent of the older Passive code. Straight-line tests are simulated;
there has been no tractor test. The rewritten passive source files are marked Apache-2.0;
see [PASSIVE_GUIDANCE_README.md](PASSIVE_GUIDANCE_README.md) for licensing details.

## Simulation comparison

Matched runs compared the preceding experimental branch, this revision, and the old
continuous controller on the same modeled tractor, implement and GNSS input. Across
13 straight scenarios and 10 seeds (390 trajectories including the two references),
this revision reduced mean working-point RMS versus the preceding experiment in
12 of 13 scenarios. Illustrative ten-seed results here are not field targets:

| Scenario | Preceding experiment | This revision |
|---|---:|---:|
| 3° sidehill | 14.36 cm | 8.02 cm |
| 3° sidehill, final 30 s | 8.99 cm | 0.53 cm |
| Steady draft on level ground | 3.97 cm | 1.69 cm |
| Sidehill with GNSS dropout | 21.00 cm | 16.15 cm |
| Alternating draft on level ground | 12.43 cm | 12.69 cm |

Full-window RMS uses seconds 30–180; the dropout check also verified return to
zero correction with stale fixes. The simulation adapter runs the production
controller and tilt projection, not a real GNSS receiver or live steering hardware.

## Alternating draft refinement

When the residual and learned offset point the same way, the old offset is
contributing to the error. With persistent evidence, the controller now backs
that offset out faster. It retains steady correction near the line and reduces
the extra response for slow GNSS fixes. Offset and slew caps are unchanged.

In a matched 20-scenario, 10-seed comparison with the prior tilt-enabled version
(400 trajectories), standard alternating-draft RMS improved from 12.73 to 9.22 cm
in all 10 pairs. The seven additional alternating-draft cases also improved,
including faster/slower travel, shorter/longer patches, a sidehill and delayed
2 Hz fixes. The standard steady-draft case was essentially unchanged
(1.70 vs. 1.69 cm). Some non-alternating cases increased slightly; the largest
increase was 0.42 cm in the slower constant-slope case. These are simulation
results, not an on-tractor validation. Very short patches still produce more
error because the tractor and implement take time to respond.

## Saved curved passes

The same Passive toggle also enables correction on saved curves, boundary curves
and pivots. The working point is compared with the selected, uncorrected parallel
pass, including its nudge, instead of the original recorded line or the already
shifted steering line. The signed correction works in either travel direction.
The straight AB controller, settings and projection are unchanged.

Passive falls back to ordinary tractor guidance if the curve projection is
ambiguous, the tractor and implement match widely separated parts of the same
curve, or an inward offset makes the curve fold back on itself. A turn, reverse,
pass change or invalid GPS clears retained correction, just as on straight passes.
This is an experimental, offline-tested feature; no tractor validation yet.
