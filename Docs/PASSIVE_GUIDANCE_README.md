# Passive Implement Guidance

**Active branch** · [D-T25/AgOpenWeb · feature/passive-guidance](https://github.com/D-T25/AgOpenWeb/tree/feature/passive-guidance)

Passive guidance keeps the selected pass fixed. It moves the tractor's steering target
sideways as needed to bring a trailing implement back onto the pass. The controller does
not steer the implement directly.

> **Experimental.** Field validation is pending. Live guidance uses Twol feedback on
> straight AB passes and supported saved curves. Predictive Curve Compensation,
> hillside trim and two-sided calibration run only in software simulation.

## Quick start

1. [Enable passive guidance](#enable-passive-guidance) before starting the host. Correction starts off.
2. Open **Tool Configuration → Passive**. Check the implement geometry, antenna measurements and maximum correction under **Antenna and correction limits**.
3. For a software trial, open the [drill simulator](#drill-simulator) with steering hardware disconnected. For receiver setup, see [GPS connection](#gps-connection). The implement uses UDP **9990**.
4. Check the [conditions for correction](#when-correction-runs). On the display holding control, tap the **T wheel** below AutoSteer to toggle Passive. Hold it for about half a second to adjust aggressiveness.
5. Watch the [implement lightbar](#lightbars) to see where the drill is relative to the pass. The antenna globe can appear with Passive off. It shows position availability, not RTK quality.

**If the implement loses its fix**, Passive disengages. Tractor guidance can continue
on its normal target while its own requirements are met. Once the implement signal
is healthy, check the drill position and tap the T wheel to re-engage. Signal
recovery alone leaves Passive off.

## Guidance diagnostics and simulator checks

Open **Tool Configuration → Passive → Guidance diagnostics** to inspect the tractor and implement errors, Twol feedback, predictive correction, final tractor offset, GPS age, roll and processing time. The final offset includes any damping and limits. It changes the tractor target while the pass stays fixed.

With the simulator disconnected from steering hardware, open **Drill → Simulated GPS**. Select a normal fix, up to 2 cm of lateral noise, a 300 ms delay, or signal loss. The receiver selection is locked during calibration. Loss disengages Passive. Restore Normal and tap the T wheel to engage again. These controls affect the simulated observation only.

For developer details, see [how the GPS worker and host divide responsibility](ARCHITECTURE.md#passive-implement-guidance).

On AB lines with Normal simulated GPS, a virtual trailing tool uses an extra correction between Twol updates. It estimates lateral slip from tool motion relative to the drawbar from the tool to the hitch. It scales slip by drawbar length and combines it with filtered cross-track error and error rate. A change in slip adds a temporary correction. The prediction period shortens with drawbar length and increasing speed, up to 1.2 seconds. The correction also accounts for tractor motion across the line. The trim subtracts any correction Twol already supplies in the same direction. The extra offset is limited to 24 cm and changes at up to 35 cm/s. Disengagement and invalid fixes clear the trim immediately. Calibration, injected delay or noise, live GPS and simulator output to steering hardware bypass the trim. The guidance line stays fixed.

## Enable passive guidance

Passive guidance is off by default. To try it on Windows, close AgOpenWeb and
start the host from PowerShell in the folder containing the executable.

```powershell
$env:AGOPENWEB_FEATURES = "passive"
.\AgOpenWeb.Desktop.exe
```

If you use other features, add `passive` to their comma-separated list. The
development option `all` includes passive guidance. Restart without `passive`
or `all` to disable it. The host leaves saved tool settings in place, keeps
the implement GPS listener closed and refuses passive commands when disabled.

With the feature available, the T wheel, Passive tab, implement lightbar and
drill simulator are available together. Curve Compensation stays a per-tool
simulator option. The globe can appear with the T wheel disengaged when the
simulator has a tool pose or the receiver has a fresh position. A no-fix
message or more than 1.25 seconds without a new fix clears the live globe.

## What it does

The controller compares the implement working point against the selected pass,
including the pass offset and nudge on saved curves. It adjusts only the tractor
target. The T wheel and the Passive switch in Tool Configuration control the same
setting. Enabling the feature at startup leaves correction disengaged.

## Drill simulator

With the passive feature enabled, `DrillMotionSource` creates a fresh drift model
each time SIM starts. The tool writer samples it once per update. The working point,
sections and simulated GPS use that displacement, and the map applies the same sample
when projecting from the latest hitch. The drawbar geometry stays independent of drift.
Stopping SIM invalidates the last sample immediately, even before the next tool update.

The virtual receiver uses the displayed section centre, drawbar heading and antenna offsets.
Level ground adds zero drift. A bend can still pull the trailing drill inside the tractor path.
The magenta pass stays fixed while the tractor follows a separate steering target.

With SIM enabled and hardware steering disabled, open **Drill**. Select Level, Left, Right
or Rolling, then **Apply drift**. Positive drift is implement-right. Variation adds a sine
wave with one cycle per selected travel distance. Response is the time to reach about 63%
of a step in drift. These are simulated lateral displacements, not a soil or force model.
The injected displacement affects section coverage. Use a test field. Level clears the
disturbance immediately. Switching off simulation clears the settings.

Engage AutoSteer and Passive and drive above 0.7 m/s. The 30-second graph plots signed
implement error with right above zero. RMS uses only valid samples while the panel is open.
Clear the graph between runs. Stopping clears passive correction. Live operation requires
a separate UDP receiver and never reads a virtual fix.

### Passive tab and driving controls

Open **Tool Configuration → Passive**. Tap the T wheel to toggle Passive. Hold it for
about half a second to adjust Aggressiveness without toggling guidance. The popup closes
after six seconds or a tap outside. Both sets of − and + buttons adjust the same tool
setting in 5-point steps from 50% to 150%. At 100% Twol uses the original tuning.
The adjustment scales tracking gain and the rate limits for correction and release.
The maximum correction and antenna measurements are under **Antenna and correction limits**.

**Curve Compensation** is off by default. In software simulation it adds geometry-based
prediction to Twol on bends. Off leaves ordinary Twol feedback active on curves. Live
steering does not use this prediction or the simulator calibration. The initial response
estimate is 1.2 seconds.

With Curve Compensation enabled the software simulator adds up to 5 cm of outward
tractor correction for slowly changing inside error, limited to 25% of the geometric
offset. It fades as the bend ends. On AB straights, simulated drawbar guidance opposes
lateral drill motion within 10 cm of center by up to 2 cm, except during calibration.
Both adjustments respect the total offset limit and leave the reference pass fixed.

To measure the delay, select a trailing implement with hitch-to-wheel distance above
0.5 m. Disable simulator control of real steering. Apply Level in SIM → Drill and drive
a straight AB pass at steady working speed with AutoSteer and Passive engaged. When centered,
tap **Calibrate Implement** on the Passive tab. The simulator briefly introduces 25 cm of
right drift, clears it, waits for two seconds of centered travel, then applies 25 cm of
left drift. Hold steady speed throughout. Each test times tractor motion opposite the
drift to 63% of the first correction of at least 2 cm. Both must succeed. Curve preview
uses the mean delay. The host saves both times for comparison.

### Calibration storage

Select the tractor and implement profiles before starting calibration. The host keeps
both response times and their mean in `Calibrations/passive.json` under the tools
directory. Each pair has a separate record. For example, calibrating Tractor B with
the drill leaves Tractor A's drill calibration intact.

- **Not calibrated** means the selected pair has no saved result.
- **Recalibration recommended** means the current steering method, response settings
  or measured geometry differ from the saved values. Curve prediction uses the
  1.2-second default until a matching result is available. Recalibrate after changing
  tractor steering response. Adjusting Passive aggressiveness alone is fine.
- **Single side** identifies an older result. Repeat the test to measure both directions.

Aggressiveness and Curve Compensation stay in the tool profile. A legacy calibration
embedded there keeps its original tractor association and moves to separate storage
on the next save. Back up the calibration file alongside the profiles when moving to
another display. Exporting the tool profile alone excludes the new records.

### Curve prediction

The predictor samples curvature along the fixed implement pass. The sample spacing uses
the current tractor goal look-ahead and the hitch-to-wheel length. The response distance
uses speed times delay, bounded by the tractor look-ahead plus drawbar length. An empirical
0.65 drawbar-length setback estimates the part of the bend loading the trailer. The
circular-path estimate adds an outward tractor correction in bends and releases it on
straights. The sum with Twol is bounded by Maximum tractor correction. Sharp transitions,
articulation and soil dynamics can differ materially from this model.

The automated S-course comparison uses a 55 m radius, a 1.2 s first-order tractor model
and a constrained trailer. Its exit RMS covers 10 seconds per exit. These results are
model tests and do not establish real tractor performance.

## GPS connection

With Passive Guidance enabled, Data quality lists the implement GPS separately from the tractor. It checks arrival gaps, position rate, fix timestamps and rejected sentences on UDP 9990. Both receivers use the configured GPS update rate. A slower implement receiver can therefore trigger a rate warning. The shared monitor reports faults in the status frame, log and diagnostic dump. These live checks are idle in simulation.

Warnings alone do not disengage steering. The separate signal safety check drops Passive on loss of a usable implement fix. Tractor guidance remains available. Once the signal recovers, tap the T wheel to resume Passive.

The implement receiver has its own UDP listener on port **9990**. On the drill-side AiO,
select **Module role → Implement**, save, and restart; Renato's [v4.5 AiO Teensy firmware](https://github.com/renatorgr/Boards/tree/main/Firmware/v4.5_AiO_WEB)
sends the implement receiver's GPS to UDP 9990. For Passive with a dual UM982,
use the matched drill firmware with the `D0/D1` attitude flag described below. The tractor AiO remains in Tractor role and
continues to send tractor GPS to its normal port. Standard GGA/GNS + VTG + HPR streams can
also be sent directly to UDP 9990.

This uses Renato's firmware as a separately licensed hardware component; its source is
not copied into this AgOpenWeb branch. The separate-port arrangement follows the approach in
[Renato's AgOpenWeb PR 484](https://github.com/renatorgr/AgOpenWeb/pull/484), with independent
GPS receive/routing code here.

If the UM982 stream is sent directly to the AgOpenWeb computer, target UDP 9990. The
tractor's ordinary GPS stream alone does not supply implement position.

### RTK corrections for both receivers

The tractor receiver and drill UM982 both need RTK corrections. On a shared two-AiO subnet,
open **Network IO → Broadcast corrections** so RTCM is sent to the subnet broadcast address
on UDP 2233 and both AiO boards can forward it to their attached receivers. With this option
off, AgOpenWeb normally unicasts RTCM to the most recent tractor GPS source; that would not
feed both receivers. Confirm both AiO boards are configured to accept and forward RTCM on
UDP 2233.

The receiver accepts these formats:

| Receiver output | Expected sentence(s) | Behavior |
|---|---|---|
| AiO single antenna and IMU | `$PANDA` | Position, speed, fix quality, IMU heading and roll; no dual heading |
| AiO dual GNSS | `$PAOGI` | Position, speed, fix quality, dual heading and roll, and a required `D1` attitude flag |
| UM982 / Bynav dual GNSS | `$KSXT` | Single sentence containing position, speed, fix and dual heading; roll is used when heading quality is fixed |
| UM982 standard output | `$GGA` or `$GNS` + `$VTG` + `$HPR` | Joined by UTC epoch; HPR provides dual heading and fixed-solution roll |

The standard set can arrive in one datagram or as separate whole-line datagrams. All
sentences need valid checksums. An incomplete standard set does not produce a fresh fix.
The implement listener does not currently decode UM981 `INSPVAX` logs, raw serial data,
RTCM, or arbitrary proprietary outputs.

For a direct UM982 feed, send native `KSXT` or the standard `GGA` + `VTG` + `HPR`
set to UDP 9990, never to the tractor's GPS input. The receiver must have a valid RTK
correction source. See [GPS receiver setup](GPS_RECEIVERS.md) for heading offset and
bridge details.

In Implement mode the modified v4.5 AiO appends work switch, GPS and attitude
ages in milliseconds, then the attitude flag. Examples are `W1,G10,A20,D1`
for PAOGI and `W0,G10,A5,I1` for PANDA. The age fields must both be under
300 ms. D1 requires raw fixed dual heading and usable roll. I1 requires fresh,
unfrozen IMU data and usable heading. Check alignment manually before enabling tilt.

Live loss of implement RTK, stale packets (over 1.25 s), D0, I0, or unusable
required attitude switches Passive off. Check the drill and tap the T wheel once
the signal is healthy. Loading a profile leaves Passive off. Normal tractor
guidance continues on the original pass if its own steering checks pass.
The tractor may steer back toward the pass as soon as its offset clears.

Legacy drill firmware that sends `$PAOGI` without the flag needs an update before
Passive can use that feed. This requirement is limited to the implement listener;
tractor GPS firmware and input are unchanged.

## Measuring offsets

With the implement straight and level, identify the midpoint of the working width.
Measure right and left while facing the direction of travel.

| Setting | How to measure it | Example |
|---|---|---|
| Physical tool offset | From the tractor centerline to the working center when aligned | 6 in right |
| Passive antenna offset | From the working center to the antenna | 12 in right |
| Maximum tractor correction | Limit on the additional correction Passive may request | Choose a limit appropriate for the available clearance |

If the working center is on the pass, the antenna in this example is 12 inches right of
the pass. The tractor would normally be 6 inches left. If steady drift carries the drill
another 4 inches right on a straight pass, the ideal tractor position is 10 inches left.
The antenna measurement tells the software where the working center is. Adding it again
to the tractor target would put the drill off the pass.

Enter the actual geometry once. Leave hillside drift out of the physical offset.
Turning off Passive restores ordinary tractor guidance with the configured tool offset.

## Settings

Open **Tool Config → Passive**:

| Setting | Meaning | Default / range |
|---|---|---|
| Passive implement guidance | Engage or disengage correction, also controlled by the T wheel | Off by default |
| Aggressiveness | Strength of implement correction | 100% by default, 50% to 150% in whole percentages |
| Antenna forward / rearward | Signed distance from implement working point to antenna; forward is positive | −20 m to +20 m |
| Antenna right / left | Signed distance; right is positive | −10 m to +10 m |
| Height above working point | Vertical distance from working point to antenna; set to zero to disable tilt projection | 0 m to 10 m; default 0 |
| Maximum tractor correction | Maximum additional tractor steering offset | Default 1.0 m; 0.1 m to 3.0 m |

Enter antenna offsets from the implement's working point, not from the hitch. Measure with
the tool level. A nonzero height requires heading and roll from the same fix. By default
only dual-GNSS attitude qualifies (`$PAOGI`, `$KSXT`, or fixed `$HPR`).

For a single implement antenna, **Tool Config → Passive → Antenna and correction limits → Use calibrated PANDA IMU for tilt**
allows `$PANDA` heading and roll for that implement profile. This option defaults off.
Verify the IMU reports true heading in both directions and positive roll when the antenna
leans right. Raw yaw relative to startup is unsuitable. Some boards send zeros when the
IMU is missing. Legacy PANDA without the I flag cannot distinguish those from a level implement pointing north.
Leave the option off if the source cannot guarantee calibrated attitude and signal loss
with missing or invalid values. The option does not override dual receiver validity flags.
Changing tilt source clears learned correction.

## Lightbars

The normal, wider lightbar reports tractor cross-track error. When Passive is enabled and
a fresh implement GPS error is available, a second, narrower nine-segment bar appears just
below the pass label. The lower bar shows the implement working point's error from the selected pass;
it is not derived from the tractor GPS or the modeled hitch/tool position. It uses the
configured lightbar centimetres-per-cell setting, with the same left/right steering
direction convention as the main bar. The lower bar is hidden when Passive is off or the
implement fix is unavailable or stale. Both bars follow the existing Guidance Bar and
Light Bar display settings.

## When correction runs

Correction is applied only when all of these are true:

- The feature is enabled and autosteer is engaged.
- The tractor is moving forward on an AB line or supported saved curve.
- The tractor and implement are moving at least 0.7 m/s.
- In live operation the tractor must be RTK fixed and pass its configured GPS quality checks.
- The implement fix is quality 4 (RTK fixed) and was received within 1.25 seconds.
- The implement working point can be projected from the antenna position using the
  configured lever arm and available heading/roll.
- Tractor and implement positions are within 100 m of one another.
- The pipeline is not in reverse or a headland/YouTurn.

Reverse, turns, pass changes, stale or invalid GPS, disabled correction, and unsupported
tracks clear the learned correction. Tractor guidance continues using its normal target line
when passive correction is unavailable.

## Controller behavior

The controller adapts Twol's filtered-error and interval-based feedback. It normally waits
up to four seconds between corrections, but can correct sooner when the implement crosses,
moves away from, or stops improving relative to the pass. Predicted overshoot releases an
existing offset at a bounded rate. At 100% the adaptation uses Twol's default tuning: zero preview,
four-second interval, unity tracking/motion/acquire/strength gains, and early correction on.
The maximum additional tractor correction is adjustable in Tool Configuration.

The implement GPS is projected from antenna position to the working point using the
heading-based forward/right lever arm. If antenna height is nonzero, roll also projects that
height laterally. Positive roll follows the implement-right convention used by the receiver
protocol. Confirm heading direction, antenna offsets, and roll sign before field use.

## Tests and current validation

The [local regression checks](TESTING.md#passive-guidance-checks) exercise signal loss,
offsets, profile storage and operation with Passive disabled. The complete upstream
harness comparison and field validation remain outstanding.

### Combined offset test

The simulated planter was 6 inches right of center with its antenna another 12 inches
right. A 6 m drawbar followed a tractor moving at 2 m/s with a modeled 1.2 s response.
The table shows mean working-center error during the final 30 seconds with 4 inches
of right drift. Left and right are relative to travel.

| Course | Passive off | Passive on |
|---|---:|---:|
| Straight, either direction | 4.00 in right | 0.40 in right |
| 100 m radius arc, A to B | 11.31 in right | 0.72 in right |
| Same arc, B to A | 3.33 in left | 0.64 in right |

Moving the simulated antenna to the center and updating its setting produced the same
mean errors to six decimal places. The test uses production feedback and models the
tractor response. It does not exercise a steering motor. The remaining straight error
and the difference between turns are open tuning questions.

### Simulated hillside results

The simulator met the provisional RMS tracking goals in 16 of 19 scenarios. The three motor models missed the one-inch goal during an abrupt reversal. Each used a 6 m drawbar at 2 m/s. Times below measure how long the drill took to return within one inch and stay there.

| Simulated steering | Reversal RMS (in) | Peak (in) | After reversal (s) | After load removal (s) |
|---|---:|---:|---:|---:|
| Keya | 1.73 | 6.31 | 7.0 | 4.4 |
| Cytron | 1.74 | 6.35 | 7.0 | 4.4 |
| Danfoss | 1.75 | 6.42 | 6.9 | 4.4 |

### Reproduce the checks

Run the focused draft compensation and disabled-feature tests from the repository root.
`DisabledPassiveTests` drives the synchronous GPS pipeline twice with the master switch off.
The second drive leaves Passive armed in the configuration with simulated drift, a lost
receiver and an offset antenna. Each pair must produce identical steering, tractor and
tool positions, pass selection, displayed track points, goal points and section states.
The six cases cover AB and curved passes with physical offsets of zero and six inches
in either direction. These are simulated northbound drives with a trailing tool.

```bash
dotnet test Tests/AgOpenWeb.Services.Tests/AgOpenWeb.Services.Tests.csproj \
  --filter 'FullyQualifiedName~DraftCompensation|FullyQualifiedName~DisabledPassiveTests'
```

Run the [Vehicle and Tool passive course](../Tests/AgOpenWeb.VehicleToolScenarios.Tests/README.md#passive-guidance-course) to compare tracking with and without Passive. Check the findings as well as the test exit code. The motor trials model wheel response and hitch motion on AB lines with a separate pure pursuit test driver. They do not establish live performance or validate steering hardware. The virtual straight-pass trim is excluded when receiver faults are injected, so those cases exercise fallback feedback.

These checks use generated fixes, captured field definitions, and simulated paths. They do
not verify your specific UM982 configuration, bridge/Teensy wiring, radio/network delivery,
field sign conventions, or actual tractor/drill response. No on-tractor test has been
reported for this implementation.

## Licensing notes

The AgOpenWeb repository's [LICENSE.md](../LICENSE.md) is Apache-2.0, which GitHub uses to
display the repository license. The passive feedback controller is adapted from Brian
Tischler's Twol project, commit
[`cce4944`](https://github.com/D-T25/Twol/commit/cce4944fd60676525e8b802750510c757520c188),
with the licensing history described in the repository notice. Written confirmation
for upstream review remains pending. Attribution and the source-license discrepancy are
recorded in the repository [NOTICE](../NOTICE). The controller source also keeps its
attribution. The implement GPS receiver,
working-point projection, curve handling, and AgOpenWeb integration are maintained in this
repository under its Apache-2.0 license. Renato's separate firmware remains separately licensed
and is not copied into this repository.
