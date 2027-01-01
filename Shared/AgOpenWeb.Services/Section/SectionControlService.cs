// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Coverage;
using AgOpenWeb.Models.Headland;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Section;

/// <summary>
/// Manages automatic section on/off based on coverage, boundaries, headlands,
/// and look-ahead calculations.
///
/// Based on AgOpenGPS section control logic from Sections.Designer.cs and CSection.cs.
/// </summary>
public class SectionControlService : ISectionControlService
{
    private readonly IToolPositionService _toolPositionService;
    private readonly ICoverageMapService _coverageMapService;
    // The field facts the 100 Hz control-loop tick reads (boundary, headland line, field
    // open, headland on). Published whole by the UI thread through SetFieldContext; read
    // once per helper call, never the UI-bound State.Field mirror.
    private AgOpenWeb.Models.Sections.SectionFieldContext _field = AgOpenWeb.Models.Sections.SectionFieldContext.None;
    private readonly ConfigurationStore _configStore;

    private readonly SectionControlState[] _sectionStates;
    private SectionMasterState _masterState = SectionMasterState.Off;

    // Timing in seconds. The state machine honors *only* what the user
    // configures via Tool.LookAheadOnSetting / LookAheadOffSetting — no
    // built-in floors. Per-tick math is rate-independent via TickHz.
    //
    // MAPPING_ON_DELAY_SECONDS = 0: the section's own LookAheadOn timing
    //   (configured by the user) already gates the IsOn flip; an extra
    //   mapping-side debounce would just leave an unsprayed gap.
    // MAPPING_OFF_DELAY_SECONDS: kept non-zero so a brief shouldBeOff /
    //   shouldBeOn flicker doesn't tear the strip — UpdateMapping continues
    //   painting through the debounce since IsMappingOn is still true.
    private const double MAPPING_ON_DELAY_SECONDS = 0.0;
    private const double MAPPING_OFF_DELAY_SECONDS = 0.2;

    /// <summary>
    /// Rate at which <see cref="Update"/> is being called. Defaults to
    /// 10 Hz (legacy GPS-cycle cadence). The host control loop (#313)
    /// sets this to 100 Hz for sub-frame section control. Used to convert
    /// seconds-based delays into integer tick thresholds.
    /// </summary>
    public double TickHz { get; set; } = 10.0;

    // Section ON/OFF phase ticks are derived from turnOnPhaseSec /
    // turnOffPhaseSec (which already include the SECTION_ON_DELAY_SECONDS /
    // 0.1 s minimum floors for debounce); see UpdateSection. Mapping
    // delays are separate concerns.
    private int MappingOnDelayTicks => (int)Math.Round(MAPPING_ON_DELAY_SECONDS * TickHz);
    private int MappingOffDelayTicks => (int)Math.Round(MAPPING_OFF_DELAY_SECONDS * TickHz);

    // Default coverage overlap threshold (used if MinCoverage is 0)
    private const double DEFAULT_COVERAGE_THRESHOLD = 0.70; // 70%

    // OFF threshold: section stays on until its swath is essentially fully
    // covered, so a pass over a partly-painted strip fills the holes instead
    // of turning the section off as soon as it reads "mostly covered". A
    // section-wide threshold tied to MinCoverage caused #348 (gaps don't
    // fill on subsequent passes); decoupling the OFF decision from
    // MinCoverage and pinning it near full coverage is the principled fix.
    // 0.99 (with 0.01 tolerance for FP / pixel noise around 100 %) keeps the
    // section on through any meaningful gap. MarkCellCovered is already
    // idempotent so over-painting covered cells is a no-op.
    private const double COVERAGE_OFF_THRESHOLD = 0.99;

    // Floor on the forward distance from section center to the look-on /
    // look-off sample points. lookAheadDistance = speed × LookAheadSetting,
    // so at slow speed and/or LookAheadSetting=0 (the default) it goes to
    // zero — the look-on/off check then samples cells at the section center,
    // i.e. inside the section's own freshly-painted swath. shouldBeOff fires
    // off the section's own coverage, IsOn flips off, paint stops; the next
    // tick the section has crept past its own paint slightly, shouldBeOn
    // fires, IsOn flips back on. This is the slow-speed flicker in #345.
    // 0.3 m (3 detection cells) is enough to clear the painted swath
    // longitudinally without changing behavior at normal speeds, where
    // speed × time already exceeds it.
    private const double MIN_LOOKAHEAD_FORWARD_DISTANCE_METERS = 0.3;

    // Minimum distance (squared) between coverage points to reduce edge jaggedness
    // At 10Hz and 10 kph (2.78 m/s), vehicle moves ~0.28m per update
    // Using 0.12m threshold ensures we add points frequently enough for accuracy
    // but filter out GPS jitter that causes jagged edges
    private const double MIN_COVERAGE_POINT_DISTANCE_SQ = 0.12 * 0.12; // 0.0144 m²

    // Last coverage point position per zone (for minimum distance filtering)
    private readonly Dictionary<int, Vec2> _lastCoveragePosition = new();

    // Yaw rate tracking for curve-following coverage margin
    private double _previousHeading = double.NaN;
    private double _previousVehicleHeading = double.NaN;
    private double _yawRate = 0; // smoothed yaw rate of the tool in rad/s (positive = turning right)
    private double _instantYawRate = 0; // the same, unsmoothed
    private double _vehicleYawRate = 0; // vehicle (tractor) yaw rate
    private double _toolVehicleHeadingDiff = 0; // difference between tool and vehicle heading (for trailed implements)
    private const double YAW_RATE_SMOOTHING = 0.3; // Smoothing factor of a tenth of a second (0-1, lower = smoother)
    private const double MAX_YAW_RATE = 1.5; // rad/s: a tractor at 10 km/h on a 4 m circle turns at 0.7

    // Performance timing (exposed for consolidated logging)
    private static readonly Stopwatch _sectionSw = new();
    private static double _totalBoundaryMs;
    private static double _totalHeadlandMs;
    private static double _totalCoverageMs;
    private static int _sectionUpdateCounter;

    // Public accessors for timing (read from MainViewModel)
    public static double LastBoundaryMs => _totalBoundaryMs;
    public static double LastHeadlandMs => _totalHeadlandMs;
    public static double LastCoverageCheckMs => _totalCoverageMs;

    public IReadOnlyList<SectionControlState> SectionStates => _sectionStates;
    public SectionMasterState MasterState
    {
        get => _masterState;
        set
        {
            if (_masterState != value)
            {
                _masterState = value;
                if (value == SectionMasterState.Off)
                {
                    TurnAllOff();
                }
            }
        }
    }

    public bool IsAnySectionOn
    {
        get
        {
            for (int i = 0; i < NumSections; i++)
            {
                if (_sectionStates[i].IsOn) return true;
            }
            return false;
        }
    }

    public int NumSections => _configStore.NumSections;

    public event EventHandler<SectionStateChangedEventArgs>? SectionStateChanged;

    public SectionControlService(
        IToolPositionService toolPositionService,
        ICoverageMapService coverageMapService,
        ConfigurationStore configStore)
    {
        _toolPositionService = toolPositionService;
        _coverageMapService = coverageMapService;
        _configStore = configStore;

        // Initialize section states
        _sectionStates = new SectionControlState[ToolConfig.MaxSections];
        for (int i = 0; i < _sectionStates.Length; i++)
        {
            _sectionStates[i] = new SectionControlState { Index = i };
        }

        // Calculate initial section positions
        RecalculateSectionPositions();

        // Listen for configuration changes to recalculate section positions
        _configStore.PropertyChanged += (sender, e) =>
        {
            if (e.PropertyName == nameof(ConfigurationStore.NumSections) ||
                e.PropertyName == nameof(ConfigurationStore.Tool))
            {
                RecalculateSectionPositions();
            }
        };

        // Also listen for ToolConfig changes (section width changes don't trigger store-level event)
        _configStore.Tool.PropertyChanged += (sender, e) =>
        {
            if (e.PropertyName == nameof(ToolConfig.SectionWidths) ||
                e.PropertyName == nameof(ToolConfig.TotalSectionWidth) ||
                e.PropertyName == nameof(ToolConfig.Offset))
            {
                RecalculateSectionPositions();
            }
        };
    }

    // Written by the GPS pipeline thread, read by the control loop.
    private volatile bool _isReversing;
    public bool IsReversing { get => _isReversing; set => _isReversing = value; }

    private volatile bool _holdPainting;
    /// <inheritdoc/>
    public bool HoldPainting { get => _holdPainting; set => _holdPainting = value; }

    // The ISOBUS task controller, joined once before the control loop starts (WebBackend.WireCrossServices);
    // its status is read on the control loop's thread, at the start of each Update.
    private IIsobusTaskControllerService? _taskController;
    // This Update's: the implement reports its sections (#1102), and which are on, section 1 in bit 0.
    private bool _implementReports;
    private ulong _implementOn;

    /// <summary>
    /// Paint the coverage from the sections the ISOBUS implement reports, as AgOpenGPS does (#1102):
    /// while the task controller is heard and reports an implement with sections, a section paints
    /// only when the implement has it on, matched by index, whatever its own state here. A section in
    /// manual mode on the implement's terminal, or one the implement shut by itself, is what was
    /// applied. With no task controller, or one with no implement, nothing changes.
    /// </summary>
    public void SetTaskController(IIsobusTaskControllerService taskController) => _taskController = taskController;

    // The implement's state of a section this Update: true on, false off, null not reported (#1102).
    private bool? ImplementHas(int index) =>
        _implementReports ? index < 64 && (_implementOn & (1UL << index)) != 0 : null;

    public void SetFieldContext(AgOpenWeb.Models.Sections.SectionFieldContext context) => Volatile.Write(ref _field, context);

    // The headland line's strip index for the per-tick headland test.
    private readonly PolygonIndexCache _headlandIndex = new();

    public void Update(Vec3 toolPosition, double toolHeading, double vehicleHeading, double speed)
    {
        var tool = _configStore.Tool;
        int numSections = NumSections;
        if (_taskController?.Status is { IsAlive: true, SectionCount: > 0 } implement)
        {
            _implementReports = true;
            // Bits past the implement's count are not its sections: those are off (AgOpenGPS IsSectionOn).
            _implementOn = implement.SectionCount >= 64
                ? implement.ReportedSections
                : implement.ReportedSections & ((1UL << implement.SectionCount) - 1);
        }
        else
            _implementReports = false;

        // Calculate tool vs vehicle heading difference (for trailed implements)
        // When tool is "catching up" after a turn, this difference is large
        double headingDiff = toolHeading - vehicleHeading;
        // Handle wrap-around at ±π
        if (headingDiff > Math.PI)
            headingDiff -= 2 * Math.PI;
        else if (headingDiff < -Math.PI)
            headingDiff += 2 * Math.PI;
        _toolVehicleHeadingDiff = headingDiff;

        // Calculate vehicle yaw rate (to distinguish turns from catch-up)
        if (!double.IsNaN(_previousVehicleHeading))
        {
            double vehicleHeadingDelta = vehicleHeading - _previousVehicleHeading;
            if (vehicleHeadingDelta > Math.PI)
                vehicleHeadingDelta -= 2 * Math.PI;
            else if (vehicleHeadingDelta < -Math.PI)
                vehicleHeadingDelta += 2 * Math.PI;
            _vehicleYawRate = vehicleHeadingDelta;
        }
        _previousVehicleHeading = vehicleHeading;

        // Calculate yaw rate (both instantaneous and smoothed)
        // Instantaneous is used for threshold checks (especially for trailed implements)
        // Smoothed is used for curve-following adjustments
        if (!double.IsNaN(_previousHeading))
        {
            double headingDelta = toolHeading - _previousHeading;
            // Handle wrap-around at ±π
            if (headingDelta > Math.PI)
                headingDelta -= 2 * Math.PI;
            else if (headingDelta < -Math.PI)
                headingDelta += 2 * Math.PI;

            // In rad/s, whatever the loop's rate: taken for 10 updates a second when the loop runs at 100 Hz, the
            // look-ahead below bent a tenth of what the tool turns (#1331).
            // Never more than a tool can turn: a heading put right in one tick (the implement swung back, the tractor
            // turned round on the screen) had the look-ahead on a tight arc for a second or two.
            _instantYawRate = Math.Clamp(headingDelta * TickHz, -MAX_YAW_RATE, MAX_YAW_RATE);

            // Exponential smoothing for curve-following: new = old * (1-α) + measured * α, as slow at any rate (at a
            // fix the heading is put right in one tick)
            double alpha = 1 - Math.Pow(1 - YAW_RATE_SMOOTHING, 10.0 / TickHz);
            _yawRate = _yawRate * (1 - alpha) + _instantYawRate * alpha;
        }
        _previousHeading = toolHeading;

        // Check if speed is below cutoff - turn off AUTO sections but keep
        // MANUAL ON sections active so coverage doesn't gap on stop/restart.
        // SlowSpeedCutoff is stored in km/h (matching the UI); speed is m/s.
        double slowSpeedCutoffMps = tool.SlowSpeedCutoff / 3.6;
        // Reversing cuts Auto sections the same way (#173). Speed is always positive and the
        // heading is already flipped in reverse, so the look-ahead would point at the strip
        // the tool just painted and the sections would flicker off/on/off while backing up.
        // AgOpenGPS forces Auto sections off when they move backwards (speedPixels < 0).
        bool isSlowSpeedCutoff = speed < slowSpeedCutoffMps || _isReversing;
        if (isSlowSpeedCutoff)
        {
            for (int i = 0; i < numSections; i++)
            {
                if (_sectionStates[i].ButtonState != SectionButtonState.On)
                    UpdateSectionOff(i);
            }
            _yawRate = 0; // Reset when stopped
            _instantYawRate = 0;
            _vehicleYawRate = 0;
            // Don't return early - manual sections still need UpdateSectionOn
        }

        // Reset timing accumulators
        _totalBoundaryMs = 0;
        _totalHeadlandMs = 0;
        _totalCoverageMs = 0;

        // Update each section. During slow-speed cutoff, Auto sections were
        // already cleared above; skip them here so UpdateSection's look-ahead
        // doesn't re-arm SectionOnRequest at speed=0 (lookOnDist collapses to
        // the section center, which evaluates as shouldBeOn inside the
        // boundary, leaving the section pinned in TURNING_ON forever).
        for (int i = 0; i < numSections; i++)
        {
            if (isSlowSpeedCutoff && _sectionStates[i].ButtonState == SectionButtonState.Auto)
                continue;
            UpdateSection(i, toolPosition, toolHeading, speed);
        }

        // A section the implement has on paints whatever its state here (#1102): one off here was
        // not painted by the loop above (its strip is kept, see StopMapping).
        if (_implementReports)
            for (int i = 0; i < numSections; i++)
                if (!_sectionStates[i].IsOn && ImplementHas(i) == true)
                {
                    var (left, right) = GetSectionWorldPosition(i, toolPosition, toolHeading);
                    UpdateMapping(i, left, right, toolHeading);
                }

        // Flush coverage updates after all sections processed (fires event once, not 16 times)
        _coverageMapService.FlushCoverageUpdate();

        // Timing logged from MainViewModel
        _sectionUpdateCounter++;

        // Fire state changed event
        SectionStateChanged?.Invoke(this, new SectionStateChangedEventArgs
        {
            SectionIndex = -1, // All sections
            IsOn = IsAnySectionOn,
            IsMappingOn = IsAnyMappingOn(),
            SectionBits = GetSectionBits()
        });
    }

    /// <summary>
    /// Update a single section's state
    /// </summary>
    private void UpdateSection(int index, Vec3 toolPosition, double toolHeading, double speed)
    {
        var section = _sectionStates[index];
        var tool = _configStore.Tool;

        // Get section world position
        var (leftEdge, rightEdge) = GetSectionWorldPosition(index, toolPosition, toolHeading);
        var sectionCenter = new Vec2(
            (leftEdge.Easting + rightEdge.Easting) / 2,
            (leftEdge.Northing + rightEdge.Northing) / 2
        );

        // How far right of the tool's middle: in a bend the section goes round it on a circle of its own.
        double across = (sectionCenter.Easting - toolPosition.Easting) * Math.Cos(toolHeading)
            - (sectionCenter.Northing - toolPosition.Northing) * Math.Sin(toolHeading);

        // Check manual override states
        if (section.ButtonState == SectionButtonState.Off)
        {
            UpdateSectionOff(index);
            return;
        }

        if (section.ButtonState == SectionButtonState.On)
        {
            UpdateSectionOn(index, leftEdge, rightEdge, toolHeading);
            return;
        }

        // Auto mode - check boundary/overlap conditions.
        // Look-ahead distances and TURNING_ON / TURNING_OFF phase durations
        // come straight from user config. The phase delay exactly cancels the
        // projection, so IsOn (the map) flips on the boundary edge; the module
        // is told at the start of the phase (IsCommandedOn), the look-ahead
        // ahead of the edge, so the valve acts there too (#707).
        // With both settings at 0, no anticipation and no wait — section
        // flips on the first tick that shouldBe(On|Off) becomes true.
        double turnOnPhaseSec = tool.LookAheadOnSetting;
        double turnOffPhaseSec = tool.LookAheadOffSetting;
        // Floor the FORWARD distance only (the time-based phase debounce above
        // stays at user config). This keeps the sample point past the section's
        // own swath at slow speed; at normal speeds speed × time exceeds the
        // floor and the user's anticipation is preserved exactly. See the
        // MIN_LOOKAHEAD_FORWARD_DISTANCE_METERS comment for the full reason.
        double lookAheadOnDist = Math.Max(speed * turnOnPhaseSec, MIN_LOOKAHEAD_FORWARD_DISTANCE_METERS);
        double lookAheadOffDist = Math.Max(speed * turnOffPhaseSec, MIN_LOOKAHEAD_FORWARD_DISTANCE_METERS);
        // The least is a distance, not a time: there each section looks as far ahead as the tool's middle, in a bend too.
        double acrossOn = speed * turnOnPhaseSec < MIN_LOOKAHEAD_FORWARD_DISTANCE_METERS ? 0 : across;
        double acrossOff = speed * turnOffPhaseSec < MIN_LOOKAHEAD_FORWARD_DISTANCE_METERS ? 0 : across;

        // Calculate section half-width for segment-based checks
        double halfWidth = (section.PositionRight - section.PositionLeft) / 2.0;

        // Include coverage margin in boundary check - coverage is recorded at expanded positions,
        // so we must check the ACTUAL coverage area, not just the section width
        double coverageMargin = tool.CoverageMarginMeters > 0 ? tool.CoverageMarginMeters : 0;
        double halfWidthWithMargin = halfWidth + coverageMargin;

        // Project forward for ON check - use curved projection to "look around the corner"
        var (onCheckPoint, onCheckHeading) = ProjectForwardCurved(sectionCenter, toolHeading, lookAheadOnDist, speed, acrossOn);

        // Project forward for OFF check - use curved projection
        var (offCheckPoint, offCheckHeading) = ProjectForwardCurved(sectionCenter, toolHeading, lookAheadOffDist, speed, acrossOff);

        // Check boundary conditions using segment-based detection
        _sectionSw.Restart();
        bool isInBoundary, lookOnInBoundary, lookOffInBoundary;
        if (tool.IsSectionOffWhenOut)
        {
            // "Off outside boundary" (AgOpenGPS tool.isSectionOffWhenOut): a section is out as
            // soon as it isn't (all but) fully inside the field and clear of obstacles. One rule
            // (SectionIsIn) for where the section is now and for where it is about to be, so the
            // valve, told the look-ahead time early, closes at the edge. The look-ahead used to
            // be judged by a weaker rule (50 %, no edge points) on a single line: an obstacle that
            // only touched a section's edge, or one shorter than the look-ahead distance that the
            // line had already passed, was found only on arrival, and the valve sprayed into it
            // for its closing time (field job J2/J6). Off: the whole band from here to the look-off
            // point. On: the look-on point. The section's real width, not the map's coverage
            // margin: the valve sprays the section, and with the margin in the test a first lap
            // with the boom's end on the boundary never opened its outer section (path job
            // scenarios EDGE-NOT-SPRAYED, a 1 m strip round the field).
            isInBoundary = SectionIsIn(sectionCenter, toolHeading, halfWidth);
            lookOnInBoundary = SectionIsIn(onCheckPoint, onCheckHeading, halfWidth);
            lookOffInBoundary = isInBoundary && BandIsIn(sectionCenter, toolHeading, lookAheadOffDist, speed, acrossOff, halfWidth);
        }
        else
        {
            // Off: a section counts as in while any part of it is inside, i.e. either edge in
            // (#110); the look-ahead anticipates with half the section inside.
            const double BOUNDARY_THRESHOLD_LOOKAHEAD = 0.50;
            isInBoundary = GetSegmentBoundaryStatus(sectionCenter, toolHeading, halfWidthWithMargin).InsidePercent > 0;
            lookOnInBoundary = GetSegmentBoundaryStatus(onCheckPoint, onCheckHeading, halfWidth).InsidePercent >= BOUNDARY_THRESHOLD_LOOKAHEAD;
            lookOffInBoundary = GetSegmentBoundaryStatus(offCheckPoint, offCheckHeading, halfWidth).InsidePercent >= BOUNDARY_THRESHOLD_LOOKAHEAD;
        }
        _totalBoundaryMs += _sectionSw.Elapsed.TotalMilliseconds;

        // Check headland conditions
        // Use speed-dependent look-ahead so coverage edges land exactly on
        // the headland line. The look-ahead distance must cancel the wait
        // time between shouldBeOn/Off and the actual IsOn flip:
        //   ON:  lookahead = speed * turnOnPhaseSec  (cancels TURNING_ON wait)
        //   OFF: lookahead = speed * turnOffPhaseSec (cancels TURNING_OFF wait)
        // With MAPPING_ON_DELAY = 0, the TURNING phases are the only wait,
        // so a section's ends switch at the line when all timings are 0.
        // A section is in the headland only with both its ends in it (AgOpenGPS
        // WhereAreToolCorners / WhereAreToolLookOnPoints): where a pass meets the
        // line at an angle the section stays on until its last end crosses, and
        // comes on as its first end leaves, so nothing inside the line is left
        // unsprayed; the rest of the section lands in the headland, which its
        // laps work anyway.
        double headlandOnLookAhead = speed * turnOnPhaseSec;
        double headlandOffLookAhead = speed * turnOffPhaseSec;
        var (headlandOnCheckPoint, headlandOnHeading) = ProjectForwardCurved(sectionCenter, toolHeading, headlandOnLookAhead, speed, across);
        var (headlandOffCheckPoint, headlandOffHeading) = ProjectForwardCurved(sectionCenter, toolHeading, headlandOffLookAhead, speed, across);

        _sectionSw.Restart();
        bool isInHeadland = SectionInHeadland(sectionCenter, toolHeading, halfWidth);
        bool lookOnInHeadland = SectionInHeadland(headlandOnCheckPoint, headlandOnHeading, halfWidth);
        bool lookOffInHeadland = SectionInHeadland(headlandOffCheckPoint, headlandOffHeading, halfWidth);
        _totalHeadlandMs += _sectionSw.Elapsed.TotalMilliseconds;

        // Bitmap-based coverage check is O(width / cellSize) bit reads per section
        // (~80 reads for an 8 m boom at 10 cm cells). Cheap enough to run every tick;
        // the prior 150 ms throttle was a holdover from polygon-based coverage and
        // produced 15 ticks of stale-cache lag at 100 Hz, leaving a visible gap when
        // exiting previously-covered area (section stays cached-OFF past the edge).
        _sectionSw.Restart();
        var (currentCoverage, lookOnCoverage, lookOffCoverage) = _coverageMapService.GetSegmentCoverageMulti(
            sectionCenter,
            toolHeading,
            halfWidth,
            (onCheckPoint, onCheckHeading),
            (offCheckPoint, offCheckHeading));
        _totalCoverageMs += _sectionSw.Elapsed.TotalMilliseconds;

        // The ON and OFF decisions use different thresholds — by design, not
        // for noise hysteresis (the #345 explicit margin is gone, replaced
        // by the natural separation below).
        //   ON threshold = MinCoverage. User's "I want X % overlap" setting
        //     gates turning the section on: don't bother firing if the look-
        //     ahead area is already at or above the user's accepted overlap.
        //   OFF threshold = COVERAGE_OFF_THRESHOLD (≈ 1.0). Section stays on
        //     while ANY meaningful cell in its swath is uncovered, so a pass
        //     over a partly-painted strip fills the gaps (#348). Per-cell
        //     idempotency in MarkCellCovered handles the already-covered
        //     cells without over-paint. The natural separation between this
        //     and the ON threshold (≈ 30 points at default MinCoverage) is
        //     the hysteresis that prevents slow-speed flicker (#345).
        double coverageOnThreshold = tool.MinCoverage > 0
            ? tool.MinCoverage / 100.0
            : DEFAULT_COVERAGE_THRESHOLD;
        double coverageOffThreshold = COVERAGE_OFF_THRESHOLD;
        bool lookOnCovered = lookOnCoverage.CoveragePercent >= coverageOnThreshold;
        bool lookOffCovered = lookOffCoverage.CoveragePercent >= coverageOffThreshold;

        // Store coverage percentage for potential UI display
        section.CoveragePercent = currentCoverage.CoveragePercent;

        // Update section state tracking
        section.IsInBoundary = isInBoundary;
        section.IsInHeadland = isInHeadland;
        section.IsLookOnInHeadland = lookOnInHeadland;

        // CRITICAL: If current position is outside boundary, section must be OFF immediately.
        // This prevents spraying outside the field when trailing implements swing out during turns.
        // Look-ahead is for anticipating boundaries, not overriding physical position.
        if (!isInBoundary)
        {
            UpdateSectionOff(index);
            return;
        }

        // Determine if section should be on.
        // The actuator-delay compensation built into lookOnDist means the valve receives
        // the OPEN command exactly the actuator's open-time before reaching clear ground.
        // The SECTION_ON_DELAY debounce inside the state machine protects against brief
        // false positives — by the time it expires, the section has moved enough that
        // a transient blip cannot reach IsOn=true unless lookOnCovered stays false.
        bool shouldBeOn = !lookOnCovered      // Not already covered at look-ON point
                       && lookOnInBoundary    // Inside boundary at look-ahead
                       && !lookOnInHeadland;  // Not in headland

        // Determine if section should be off
        bool shouldBeOff = lookOffCovered     // Already covered
                        || !lookOffInBoundary // Outside boundary at look-ahead
                        || lookOffInHeadland; // In headland

        // Apply state transitions with timing
        if (shouldBeOn && !section.IsOn)
        {
            section.SectionOnRequest = true;
            section.SectionOffRequest = false;
            section.SectionOnTimer++;
            section.SectionOffTimer = 0;

            // TURNING_ON phase: duration must match the look-ahead anticipation
            // (turnOnPhaseSec, in seconds, computed above) so the projection
            // exactly cancels the phase delay and the physical IsOn flip lands
            // on the boundary edge. Derive ticks from the same seconds value
            // — *not* from LookAheadOnSetting alone — otherwise the floor
            // (SECTION_ON_DELAY_SECONDS) doesn't carry into the wait time.
            // Use >= so the flip happens on the tick that completes the
            // debounce; > would add one extra tick of wait (visible as a
            // tick-period of late spray at any tick rate).
            int turnOnPhaseTicks = Math.Max(1, (int)Math.Round(turnOnPhaseSec * TickHz));

            if (section.SectionOnTimer >= turnOnPhaseTicks)
            {
                section.IsOn = true;
                section.SectionOnRequest = false;
                StartMapping(index, leftEdge, rightEdge, toolHeading);
            }
        }
        // An off request runs its phase until the section should be on again, not until the first
        // tick that does not read "off": a reading at its threshold (a section half in a headland
        // whose line runs nearly along the pass, a band just at full coverage) flickers, and each
        // such tick cancelled the request, told the module on again and started the phase over,
        // so the valve chattered and the section never went off on the screen (#1146, field job
        // J3: the relay on and off every 0.3–0.6 s for 5 s).
        else if (section.IsOn && (shouldBeOff || (section.SectionOffRequest && !shouldBeOn)))
        {
            section.SectionOffRequest = true;
            section.SectionOnRequest = false;
            section.SectionOffTimer++;
            section.SectionOnTimer = 0;

            // TURNING_OFF phase models the valve close time. Section is still
            // physically applying spray during this transition, so keep updating
            // coverage. The phase duration matches LookAheadOffSetting (the
            // user-configured actuator close time) so the projection's
            // anticipation is exactly cancelled by the phase delay — physical
            // spray stops at the intended position.
            UpdateMapping(index, leftEdge, rightEdge, toolHeading);

            // Same as ON: derive ticks from turnOffPhaseSec and use >= so the
            // OFF flip lands at the intended position instead of one tick past.
            // Turn-off delay (AgOpenGPS tool.turnOffDelay): with no look-ahead off, the
            // section stays on this many seconds after it's asked to go off — a plain
            // overrun, no anticipation. AgOpenGPS ignores it once look-ahead off is set (#110).
            double offWaitSec = turnOffPhaseSec > 0 ? turnOffPhaseSec : Math.Max(0, tool.TurnOffDelay);
            int turnOffPhaseTicks = Math.Max(1, (int)Math.Round(offWaitSec * TickHz));

            if (section.SectionOffTimer >= turnOffPhaseTicks)
            {
                section.IsOn = false;
                section.SectionOffRequest = false;
                StopMapping(index);
            }
        }
        else if (section.IsOn)
        {
            // Section is on and should stay on - update mapping.
            // Clear any stale request flags from a prior tick so the section
            // doesn't render as "Turning OFF" (cyan, code 3) after a transient
            // shouldBeOff flicker that didn't accumulate enough timer ticks
            // to actually flip IsOn. Without this, SectionOffRequest sticks
            // true forever and the UI shows code 3 indefinitely.
            section.SectionOnTimer = 0;
            section.SectionOffTimer = 0;
            section.SectionOnRequest = false;
            section.SectionOffRequest = false;
            UpdateMapping(index, leftEdge, rightEdge, toolHeading);
        }
        else
        {
            // Section is off and should stay off. Same reasoning as the
            // steady-on branch: clear any stale SectionOnRequest from a
            // transient shouldBeOn flicker so the section doesn't render
            // as "Turning ON" (orange, code 4) indefinitely.
            section.SectionOnTimer = 0;
            section.SectionOffTimer = 0;
            section.SectionOnRequest = false;
            section.SectionOffRequest = false;

            // Keep ticking the StopMapping debounce while mapping is still
            // active — same reasoning as UpdateSectionOff. The shouldBeOff
            // branch above only calls StopMapping the cycle IsOn flips;
            // without this, IsMappingOn stays true forever once the state
            // settles into "off, stay off".
            if (section.IsMappingOn)
            {
                StopMapping(index);
            }
        }
    }

    /// <summary>
    /// Turn a section off. IsOn flips immediately; mapping tear-down has its
    /// own debounce (MAPPING_OFF_DELAY = 2 cycles) inside StopMapping, so we
    /// must keep calling StopMapping every cycle while IsMappingOn is still
    /// true — even after IsOn has already flipped — so the debounce timer
    /// accumulates and the coverage paint actually stops.
    /// </summary>
    private void UpdateSectionOff(int index)
    {
        var section = _sectionStates[index];
        if (section.IsOn)
        {
            section.IsOn = false;
        }
        if (section.IsMappingOn)
        {
            StopMapping(index);
        }
        section.SectionOnTimer = 0;
        section.SectionOffTimer = 0;
        section.SectionOnRequest = false;
        section.SectionOffRequest = false;
    }

    /// <summary>
    /// Force a section on (manual override)
    /// </summary>
    private void UpdateSectionOn(int index, Vec2 leftEdge, Vec2 rightEdge, double toolHeading)
    {
        var section = _sectionStates[index];
        if (!section.IsOn)
        {
            section.IsOn = true;
            StartMapping(index, leftEdge, rightEdge, toolHeading);
        }
        else
        {
            UpdateMapping(index, leftEdge, rightEdge, toolHeading);
        }
        // Clear timers AND request flags. Without clearing the requests,
        // a section that switches Auto -> Manual On while a SectionOffRequest
        // was pending would carry that flag forever; the ButtonState=On
        // path of GetSectionColorCode masks it as code 1 (yellow), but the
        // dirty state shows up the moment the user flips back to Auto.
        section.SectionOnTimer = 0;
        section.SectionOffTimer = 0;
        section.SectionOnRequest = false;
        section.SectionOffRequest = false;
    }

    /// <summary>
    /// Start coverage mapping for a section
    /// </summary>
    private void StartMapping(int index, Vec2 leftEdge, Vec2 rightEdge, double toolHeading)
    {
        var section = _sectionStates[index];
        if (_holdPainting || ImplementHas(index) == false)
        {
            // The module is not answering, or the implement has the section off (#1102): no strip
            // starts. Its start-up wait begins again when it answers, as for a section just switched on.
            section.MappingOnTimer = 0;
            return;
        }
        section.MappingOnTimer++;

        if (section.MappingOnTimer > MappingOnDelayTicks && !section.IsMappingOn)
        {
            section.IsMappingOn = true;
            section.MappingOnTimer = 0;

            // Each section paints its own strip, zones or not (see StopMapping).
            _coverageMapService.StartMapping(index, leftEdge, rightEdge);

            // Record initial position for minimum distance filtering
            var center = new Vec2(
                (leftEdge.Easting + rightEdge.Easting) / 2,
                (leftEdge.Northing + rightEdge.Northing) / 2);
            _lastCoveragePosition[index] = center;
        }
    }

    /// <summary>
    /// Update coverage mapping point. Paints unconditionally each cycle so
    /// adjacent triangle pairs in the strip are guaranteed continuous —
    /// any per-cycle skip leaves a visible hole because this is the sole
    /// writer of coverage points. The legacy yaw-rate and min-distance
    /// filters were removed for that reason; the resulting renderer-side
    /// near-degenerate triangles in fast turns or near-stationary motion
    /// are visually preferable to gaps.
    /// </summary>
    private void UpdateMapping(int index, Vec2 leftEdge, Vec2 rightEdge, double toolHeading)
    {
        var section = _sectionStates[index];

        if (!section.IsMappingOn)
        {
            // Mapping hasn't started yet - continue the startup timer
            StartMapping(index, leftEdge, rightEdge, toolHeading);
            return;
        }

        if (_holdPainting || ImplementHas(index) == false)
        {
            // The module is not answering, or the implement has the section off (#1102): the strip
            // ends here (after StopMapping's own debounce, painting nothing meanwhile) and starts
            // again when it answers.
            StopMapping(index);
            return;
        }

        // The section's own edges: the coverage service paints them widened by the coverage
        // margin (no hairline seams between sections or quads) and counts the worked area
        // without it, as AgOpenGPS's patches do.
        _coverageMapService.AddCoveragePoint(index, leftEdge, rightEdge);

        // Update last position for this section (kept for any downstream readers
        // even though it's no longer used as a skip threshold).
        _lastCoveragePosition[index] = new Vec2(
            (leftEdge.Easting + rightEdge.Easting) / 2,
            (leftEdge.Northing + rightEdge.Northing) / 2);
    }

    /// <summary>
    /// Stop coverage mapping for a section
    /// </summary>
    private void StopMapping(int index)
    {
        var section = _sectionStates[index];
        if (!_holdPainting && ImplementHas(index) == true)
        {
            // Off here, on on the implement (#1102): the strip goes on, painted at the end of Update.
            section.MappingOffTimer = 0;
            return;
        }
        section.MappingOffTimer++;

        if (section.MappingOffTimer > MappingOffDelayTicks && section.IsMappingOn)
        {
            section.IsMappingOn = false;
            section.MappingOffTimer = 0;

            _coverageMapService.StopMapping(index);

            // Clear last position so next patch starts fresh
            _lastCoveragePosition.Remove(index);
        }
    }

    // The coverage stream is always the section's own index. Zones group the section buttons
    // only; they don't change what is painted. AgOpenGPS paints each run of mapping sections
    // from its first section's left point to its last one's right point, zones or not
    // (OpenGL.Designer triStrip loop, CPatches.AddMappingPoint). Keyed by zone, the sections of
    // one zone shared one stream: each section's edges replaced the last one's, so the quads ran
    // across the tool between neighbouring sections and a strip worked with every section on
    // painted about a quarter of its width; what the next pass then found painted depended on
    // where those slivers fell, which made its switching differ from run to run.

    /// <summary>
    /// Project a point forward along a heading (straight line)
    /// </summary>
    private Vec2 ProjectForward(Vec2 point, double heading, double distance)
    {
        return new Vec2(
            point.Easting + Math.Sin(heading) * distance,
            point.Northing + Math.Cos(heading) * distance
        );
    }

    /// <summary>
    /// Project a point forward along a curved path using yaw rate.
    /// This "looks around the corner" by predicting where we'll actually be
    /// based on our current turn rate, rather than projecting straight ahead.
    /// </summary>
    /// <param name="point">Starting point</param>
    /// <param name="heading">Current heading in radians</param>
    /// <param name="distance">Distance to project forward</param>
    /// <param name="speed">Current speed in m/s</param>
    /// <param name="across">How far right of the tool's middle the point is, metres: the outer end of a boom goes further round
    /// a bend than its middle, the inner end less</param>
    /// <returns>Projected point along the curved path, and the heading the tool has there</returns>
    private (Vec2 Point, double Heading) ProjectForwardCurved(Vec2 point, double heading, double distance, double speed, double across)
    {
        // For very slow speeds or no turn (under 0.6°/s), use straight projection
        if (speed < 0.1 || Math.Abs(_yawRate) < 0.01)
        {
            return (ProjectForward(point, heading, distance), heading);
        }

        // How much the heading changes over the look-ahead distance: the rate by the time it takes
        double headingChange = _yawRate * distance / speed;
        // The middle goes round the bend; the point stays as far across from it, turned with the tool.
        point = new Vec2(point.Easting + across * (Math.Cos(heading + headingChange) - Math.Cos(heading)),
            point.Northing - across * (Math.Sin(heading + headingChange) - Math.Sin(heading)));

        // For small heading changes, project along the average heading
        // This is a good approximation for typical lookahead distances
        if (Math.Abs(headingChange) < 0.5) // Less than ~30 degrees
        {
            return (ProjectForward(point, heading + headingChange * 0.5, distance), heading + headingChange);
        }

        // For larger turns, use proper arc math
        // Turn radius: R = speed / angular velocity
        double turnRadius = speed / Math.Abs(_yawRate);

        // Arc endpoint calculation
        // The center of the turn circle is perpendicular to heading at distance R
        double turnSign = Math.Sign(_yawRate);
        double centerHeading = heading + turnSign * Math.PI / 2.0;
        double centerEasting = point.Easting + Math.Sin(centerHeading) * turnRadius;
        double centerNorthing = point.Northing + Math.Cos(centerHeading) * turnRadius;

        // Final heading after traveling the arc
        double finalHeading = heading + headingChange;

        // Position on arc at final heading (opposite side from center)
        double finalCenterHeading = finalHeading + turnSign * Math.PI / 2.0;
        return (new Vec2(
            centerEasting - Math.Sin(finalCenterHeading) * turnRadius,
            centerNorthing - Math.Cos(finalCenterHeading) * turnRadius
        ), finalHeading);
    }

    /// <summary>
    /// Check if a point is inside the field boundary
    /// </summary>
    /// <summary>
    /// With "Off outside boundary" on: is a section at <paramref name="center"/> in the field? At
    /// least 95 % of its width inside the field and out of the obstacles, and both its ends too
    /// (AgOpenGPS: <c>isLeftIn &amp;&amp; isRightIn</c>): the segment test can pass with an end over
    /// the edge, especially when the tool runs square to it. An end may be up to
    /// <see cref="EdgeLeewayM"/> over the line: a lap with the boom's end on the boundary keeps its
    /// outer section open through the receiver's centimetres of jitter. The one rule for where the
    /// section is and where it is about to be.
    /// </summary>
    private bool SectionIsIn(Vec2 center, double heading, double halfWidth)
    {
        const double BOUNDARY_THRESHOLD_STRICT = 0.95;
        double h = Math.Max(halfWidth - EdgeLeewayM, halfWidth / 2);
        if (GetSegmentBoundaryStatus(center, heading, h).InsidePercent < BOUNDARY_THRESHOLD_STRICT)
            return false;
        double perpHeading = heading + Math.PI / 2.0;
        double dE = Math.Sin(perpHeading) * h, dN = Math.Cos(perpHeading) * h;
        return IsPointInBoundary(new Vec2(center.Easting - dE, center.Northing - dN))
            && IsPointInBoundary(new Vec2(center.Easting + dE, center.Northing + dN));
    }

    /// <summary>
    /// The ground the section crosses from here to <paramref name="distance"/> ahead (the look-off
    /// distance), sampled every 0.5 m and at its end: all of it in (<see cref="SectionIsIn"/>)? An
    /// obstacle shorter than the look-ahead distance stays ahead until the section has crossed it.
    /// </summary>
    private bool BandIsIn(Vec2 center, double heading, double distance, double speed, double across, double halfWidth)
    {
        const double Step = 0.5;
        for (double d = Step; d < distance; d += Step)
            if (!IsInAt(d))
                return false;
        return IsInAt(distance);

        bool IsInAt(double ahead)
        {
            var (at, facing) = ProjectForwardCurved(center, heading, ahead, speed, across);
            return SectionIsIn(at, facing, halfWidth);
        }
    }

    /// <summary>How far a section's end may be over the boundary, or into an obstacle, before
    /// "Off outside boundary" closes it: the receiver's jitter on a lap run along the edge.</summary>
    public const double EdgeLeewayM = 0.05;

    private bool IsPointInBoundary(Vec2 point)
    {
        var boundary = Volatile.Read(ref _field).Boundary;
        if (boundary == null || !boundary.IsValid)
            return true; // No boundary = always in

        return boundary.IsPointInside(point.Easting, point.Northing);
    }

    /// <summary>
    /// Get segment-based boundary status for a section
    /// </summary>
    private BoundaryResult GetSegmentBoundaryStatus(Vec2 sectionCenter, double heading, double halfWidth)
    {
        var field = Volatile.Read(ref _field);
        var boundary = field.Boundary;
        if (boundary == null || !boundary.IsValid)
        {
            // No usable boundary. Two cases:
            //  • A field IS open but has no boundary yet (#419): Auto must
            //    still work — coverage drives on/off so sections turn off
            //    when crossing previously-applied area while free driving.
            //    Treat every section as fully inside so the boundary gate is
            //    a no-op and the coverage check is the only authority.
            //  • No field open at all (#347): spraying with no field defined
            //    is never intended (AiO firmware enforces the same), so treat
            //    every section as fully outside, which gates Auto off and
            //    forces IsOn=false via the strict isInBoundary check.
            return field.HasActiveField
                ? BoundaryResult.FullyInside
                : BoundaryResult.FullyOutside;
        }

        return boundary.GetSegmentBoundaryStatus(sectionCenter, heading, halfWidth);
    }

    /// <summary>
    /// A section is in the headland when both its ends are (AgOpenGPS: <c>isInHeadlandArea =
    /// !isLeftIn &amp;&amp; !isRightIn</c>). The left end first: away from the headland that one
    /// test settles it.
    /// </summary>
    private bool SectionInHeadland(Vec2 center, double heading, double halfWidth)
    {
        double perpHeading = heading + Math.PI / 2.0;
        double dE = Math.Sin(perpHeading) * halfWidth, dN = Math.Cos(perpHeading) * halfWidth;
        return IsPointInHeadland(new Vec2(center.Easting - dE, center.Northing - dN))
            && IsPointInHeadland(new Vec2(center.Easting + dE, center.Northing + dN));
    }

    /// <summary>
    /// Check if a point is in the headland area
    /// </summary>
    private bool IsPointInHeadland(Vec2 point)
    {
        var tool = _configStore.Tool;
        var field = Volatile.Read(ref _field);

        // Check if headland section control is enabled — and the headland itself is on
        // (AgOpenGPS: isHeadlandOn && isSectionControlledByHeadland, #106)
        if (!tool.IsHeadlandSectionControl || !field.IsHeadlandOn)
            return false; // Headland control disabled

        var headlandLine = field.HeadlandLine;
        if (headlandLine == null || headlandLine.Count < 3)
            return false; // No headland = never in headland

        // The headland is everything outside the headland line, like AgOpenGPS
        // (CHead: !IsPointInPolygon(hdLine)). It used to be "inside the boundary but
        // outside the line", which released the headland gate exactly where the tool
        // swings past the outer boundary in a U-turn: with "Off outside boundary" off a
        // section straddling the boundary still counts as in bounds, so the outer
        // sections painted a half-disc over the boundary at the turn's apex.
        return !_headlandIndex.Contains(headlandLine, point.Easting, point.Northing);
    }

    public (Vec2 left, Vec2 right) GetSectionWorldPosition(int sectionIndex, Vec3 toolPosition, double toolHeading)
    {
        if (sectionIndex < 0 || sectionIndex >= _sectionStates.Length)
            return (new Vec2(0, 0), new Vec2(0, 0));

        var section = _sectionStates[sectionIndex];

        // Perpendicular to tool heading (right is positive)
        double perpHeading = toolHeading + Math.PI / 2.0;

        var left = new Vec2(
            toolPosition.Easting + Math.Sin(perpHeading) * section.PositionLeft,
            toolPosition.Northing + Math.Cos(perpHeading) * section.PositionLeft
        );

        var right = new Vec2(
            toolPosition.Easting + Math.Sin(perpHeading) * section.PositionRight,
            toolPosition.Northing + Math.Cos(perpHeading) * section.PositionRight
        );

        return (left, right);
    }

    public void SetSectionState(int sectionIndex, SectionButtonState state)
    {
        if (sectionIndex < 0 || sectionIndex >= _sectionStates.Length) return;

        _sectionStates[sectionIndex].ButtonState = state;

        // For immediate UI feedback, sync IsOn / IsMappingOn for manual states.
        // Off must route through UpdateSectionOff so coverage mapping is torn
        // down (StopMapping clears IsMappingOn and notifies the coverage map
        // service) — otherwise the next Update() tick sees IsOn already false
        // and skips the StopMapping call, leaving coverage painting forever.
        // Auto is left for Update() to determine based on boundaries/coverage.
        // Only a configured section goes on (#317).
        if (state == SectionButtonState.On && sectionIndex < NumSections)
            _sectionStates[sectionIndex].IsOn = true;
        else if (state == SectionButtonState.Off)
            UpdateSectionOff(sectionIndex);

        SectionStateChanged?.Invoke(this, new SectionStateChangedEventArgs
        {
            SectionIndex = sectionIndex,
            IsOn = _sectionStates[sectionIndex].IsOn,
            IsMappingOn = _sectionStates[sectionIndex].IsMappingOn,
            SectionBits = GetSectionBits()
        });
    }

    public void SetAllSections(SectionButtonState state)
    {
        int numSections = NumSections;
        for (int i = 0; i < _sectionStates.Length; i++)
        {
            _sectionStates[i].ButtonState = state;

            // Mirror SetSectionState: sync IsOn / IsMappingOn for manual
            // states. Off must route through UpdateSectionOff so coverage
            // mapping is torn down. See SetSectionState for the why.
            // Every button takes the state, as in AgOpenGPS, but only the configured
            // sections go on: the rest must not reach the module as on bits (#317).
            if (state == SectionButtonState.On && i < numSections)
                _sectionStates[i].IsOn = true;
            else if (state == SectionButtonState.Off)
                UpdateSectionOff(i);
        }

        SectionStateChanged?.Invoke(this, new SectionStateChangedEventArgs
        {
            SectionIndex = -1,
            IsOn = IsAnySectionOn,
            IsMappingOn = IsAnyMappingOn(),
            SectionBits = GetSectionBits()
        });
    }

    public void TurnAllOff()
    {
        for (int i = 0; i < _sectionStates.Length; i++)
        {
            UpdateSectionOff(i);
        }

        // Clear all last coverage positions
        _lastCoveragePosition.Clear();

        SectionStateChanged?.Invoke(this, new SectionStateChangedEventArgs
        {
            SectionIndex = -1,
            IsOn = false,
            IsMappingOn = false,
            SectionBits = 0
        });
    }

    public void SetAllAuto()
    {
        SetAllSections(SectionButtonState.Auto);
        _masterState = SectionMasterState.Auto;
    }

    /// <summary>
    /// No-op since the per-tick cache was removed; coverage is now queried
    /// every Update directly. Kept for backwards compatibility with tests
    /// that explicitly invalidated the old cache between frames.
    /// </summary>
    public void InvalidateCoverageCache() { }

    public void RecalculateSectionPositions()
    {
        var tool = _configStore.Tool;
        int numSections = NumSections;

        // Calculate total width from section widths
        double totalWidth = 0;
        for (int i = 0; i < numSections; i++)
        {
            totalWidth += tool.GetSectionWidth(i) / 100.0; // Convert cm to meters
        }

        // Position sections from left to right, centered on tool
        double currentPos = -totalWidth / 2.0 + tool.Offset;

        for (int i = 0; i < numSections; i++)
        {
            double sectionWidth = tool.GetSectionWidth(i) / 100.0;
            _sectionStates[i].PositionLeft = currentPos;
            _sectionStates[i].PositionRight = currentPos + sectionWidth;
            currentPos += sectionWidth;
        }

        // Clear positions for unused sections, and switch them off: a section that was
        // on when the section count was reduced must not stay on in the PGNs (#317).
        for (int i = numSections; i < _sectionStates.Length; i++)
        {
            _sectionStates[i].PositionLeft = 0;
            _sectionStates[i].PositionRight = 0;
            if (_sectionStates[i].IsOn || _sectionStates[i].IsMappingOn)
                UpdateSectionOff(i);
        }
    }

    public ushort GetSectionBits()
    {
        // Configured sections only; unused bits stay 0 on the wire, as in AgOpenGPS (#317).
        ushort bits = 0;
        int count = Math.Min(16, NumSections);
        bool earlyOff = _configStore.Tool.LookAheadOffSetting > 0;
        for (int i = 0; i < count; i++)
        {
            if (IsCommandedOn(_sectionStates[i], earlyOff))
            {
                bits |= (ushort)(1 << i);
            }
        }
        return bits;
    }

    /// <summary>
    /// What the module is told for a section, as AgOpenGPS (OpenGL.Designer.cs, Section Control):
    /// its isSectionOn follows the look-ahead's on or off request at once, and only the map waits
    /// the look-ahead time (mappingOnTimer / mappingOffTimer), so the valve, which takes that long
    /// to act, opens and shuts at the edge while the coverage is painted where the product lands.
    /// Here <see cref="SectionControlState.IsOn"/> is the map's state (it flips after the TURNING_ON /
    /// TURNING_OFF phase); the module gets the request: on from the first tick of an on request,
    /// off from the first tick of an off request while look-ahead off is set. With look-ahead off
    /// at 0 the off wait is the turn-off delay, a plain overrun the valve follows too (#707).
    /// </summary>
    private static bool IsCommandedOn(SectionControlState s, bool earlyOff)
        => s.IsOn ? !(earlyOff && s.SectionOffRequest) : s.SectionOnRequest;

    /// <summary>
    /// Section on/off as a 64-bit mask (sections 1–64 in bits 0–63). The low
    /// 16 bits match <see cref="GetSectionBits"/>. Used to build PGN 229 when
    /// more than 16 sections are configured.
    /// </summary>
    public ulong GetSectionBits64()
    {
        ulong bits = 0;
        int count = Math.Min(Math.Min(_sectionStates.Length, ToolConfig.MaxSections), NumSections);
        bool earlyOff = _configStore.Tool.LookAheadOffSetting > 0;
        for (int i = 0; i < count; i++)
        {
            if (IsCommandedOn(_sectionStates[i], earlyOff))
            {
                bits |= 1UL << i;
            }
        }
        return bits;
    }

    private bool IsAnyMappingOn()
    {
        for (int i = 0; i < NumSections; i++)
        {
            if (_sectionStates[i].IsMappingOn) return true;
        }
        return false;
    }
}
