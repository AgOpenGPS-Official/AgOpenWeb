// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace AgOpenWeb.Models.Configuration;

/// <summary>The unit a setting is stored in, for the operator's message.</summary>
public enum SettingUnit { None, Metre, Centimetre, Degree, DegreePerSecond, Second, Hour, KmH, Percent, Hertz,
    /// <summary>A multiplier the operator sees as the percent change from 1 (U-turn compensation).</summary>
    ChangePercent }

/// <summary>
/// What a good value of one setting is: finite, in its range, a whole number or one of its choices.
/// <see cref="SettingRules"/> holds one for every setting of the <see cref="ConfigurationStore"/>.
/// </summary>
public sealed class SettingRule
{
    internal SettingRule(Type owner, string property, string? key, string name, double min, double max,
        SettingUnit unit, bool whole, Type? choices, int[]? oneOf)
    {
        Owner = owner; Property = property; Key = key; Name = name; Min = min; Max = max;
        Unit = unit; Whole = whole; Choices = choices; OneOf = oneOf;
    }

    /// <summary>The config class the setting is on.</summary>
    public Type Owner { get; }
    /// <summary>Its property (an array's: every element).</summary>
    public string Property { get; }
    /// <summary>The <c>config.set</c> key that sets it with the value as it is stored (in its
    /// <see cref="Unit"/>'s operator form); null when there is none.</summary>
    public string? Key { get; }
    /// <summary>The setting's name, for the operator.</summary>
    public string Name { get; }
    public double Min { get; }
    public double Max { get; }
    public SettingUnit Unit { get; }
    public bool Whole { get; }
    /// <summary>An enum the value must be one of.</summary>
    public Type? Choices { get; }
    /// <summary>The values it may take, when it is a list.</summary>
    public int[]? OneOf { get; }

    /// <summary>"Vehicle.Wheelbase": the class without "Config", and the property.</summary>
    public string Path => (Owner.Name.EndsWith("Config", StringComparison.Ordinal) ? Owner.Name[..^6] : Owner.Name) + "." + Property;
}

/// <summary>
/// The one declaration of what a good value is for every setting of the
/// <see cref="ConfigurationStore"/> (#1098). The store refuses anything else, whoever writes it:
/// a web command, a profile file, the AgOpenGPS import, <c>appsettings.json</c>, the steer wizard
/// or the app's own code (<see cref="SettingsObject"/>). Nothing is clamped or replaced: the
/// setting keeps its last good value, and the refusal is reported (<see cref="SettingSource"/>).
/// <para>Why it matters: a NaN tool offset in a profile made every GPS cycle on a curve throw, so
/// guidance stopped (#1095); a negative wheelbase steers away from the line (pure pursuit's angle
/// is proportional to it). The backend protects itself: a remixed or third-party page, a file
/// edited by hand or a bug elsewhere can send it anything.</para>
/// <para>The Vehicle &amp; Tool ranges are AgOpenGPS's settings forms' (FormConfig: wheelbase 50 to
/// 1999 cm, antenna height 0 to 10 m, sections up to 50 m, …), in metres; a sign the form takes
/// from a left/right or ahead/behind choice is a sign here. The AutoSteer ranges are the web
/// AutoSteer panel's sliders' (index.html), which follow AgOpenGPS's FormSteer but are wider in
/// places (max steer angle to 90°, deadzone delay to 50, steer response hold to 10, the Stanley
/// gains to 10, Ackermann from 0): a gain of 0 never steers, and 999 is clamped to 200 by the
/// module but was shown as typed. A value sent to a module in one byte is 0 to 255. The rest are
/// what the setting can mean on a machine, wide enough for any real one.</para>
/// <para>A rule between two settings (an overlap narrower than the implement, the min steer speed
/// below the max) is not here: a file sets them one at a time. <see cref="VehicleToolLimits"/>
/// checks those for the operator's edits and <see cref="VehicleToolLimits.WhyCannotSteer"/>
/// before AutoSteer engages.</para>
/// </summary>
public static class SettingRules
{
    private const double Inf = double.PositiveInfinity;

    private static readonly SettingRule[] All =
    {
        // ── Vehicle ──
        R<VehicleConfig>(nameof(VehicleConfig.Type), "vehicle.type", "Vehicle type", choices: typeof(VehicleType)),
        R<VehicleConfig>(nameof(VehicleConfig.Wheelbase), "vehicle.wheelbase", "Wheelbase", 0.5, 20, SettingUnit.Metre),
        R<VehicleConfig>(nameof(VehicleConfig.TrackWidth), "vehicle.trackWidth", "Track width", 0.2, 20, SettingUnit.Metre),
        R<VehicleConfig>(nameof(VehicleConfig.AntennaHeight), "vehicle.antennaHeight", "Antenna height", 0, 10, SettingUnit.Metre),
        R<VehicleConfig>(nameof(VehicleConfig.AntennaPivot), "vehicle.antennaPivot", "Antenna pivot", -10, 10, SettingUnit.Metre),
        R<VehicleConfig>(nameof(VehicleConfig.AntennaOffset), "vehicle.antennaOffset", "Antenna offset", -5, 5, SettingUnit.Metre),
        R<VehicleConfig>(nameof(VehicleConfig.ImuPivot), "vehicle.imuPivot", "IMU pivot", -10, 10, SettingUnit.Metre),
        R<VehicleConfig>(nameof(VehicleConfig.ImuHeight), "vehicle.imuHeight", "IMU height", 0, 10, SettingUnit.Metre),
        R<VehicleConfig>(nameof(VehicleConfig.ImuOffset), "vehicle.imuOffset", "IMU offset", -5, 5, SettingUnit.Metre),
        R<VehicleConfig>(nameof(VehicleConfig.HitchLength), "vehicle.hitchLength", "Drawbar pin", 0, 40, SettingUnit.Metre),
        R<VehicleConfig>(nameof(VehicleConfig.ThreePointHitchLength), "vehicle.threePointHitchLength", "Rear 3-point hitch", 0, 10, SettingUnit.Metre),
        R<VehicleConfig>(nameof(VehicleConfig.FrontHitchLength), "vehicle.frontHitchLength", "Front 3-point hitch", 0, 15, SettingUnit.Metre),
        // ISO 11783 coupling codes: -1 not available, 0 unknown, 1 to 10 the standards.
        R<VehicleConfig>(nameof(VehicleConfig.HitchType), "vehicle.hitchType", "Coupling type", -1, 10, whole: true),
        // The vehicle's: what guidance, U-turns and free drive clamp with (#106).
        R<VehicleConfig>(nameof(VehicleConfig.MaxSteerAngle), "autosteer.maxSteerAngle", "Max steer angle", 10, 90, SettingUnit.Degree),
        R<VehicleConfig>(nameof(VehicleConfig.MaxAngularVelocity), null, "Max angular velocity", 0, 360, SettingUnit.DegreePerSecond),

        // ── Tool ──
        R<ToolConfig>(nameof(ToolConfig.Width), null, "Implement width", 0, 200, SettingUnit.Metre),
        R<ToolConfig>(nameof(ToolConfig.Overlap), "tool.overlap", "Overlap / gap", -10, 10, SettingUnit.Metre),
        R<ToolConfig>(nameof(ToolConfig.Offset), "tool.offset", "Tool offset", -25, 25, SettingUnit.Metre),
        R<ToolConfig>(nameof(ToolConfig.WorkingPointFromHitch), "tool.workingPointFromHitch", "Hitch to working point", -10, 30, SettingUnit.Metre),
        R<ToolConfig>(nameof(ToolConfig.Length), "tool.length", "Implement length", 0, 50, SettingUnit.Metre),
        R<ToolConfig>(nameof(ToolConfig.TrailingHitchLength), "tool.trailingHitchLength", "Trailing hitch", 0.1, 30, SettingUnit.Metre),
        R<ToolConfig>(nameof(ToolConfig.TankTrailingHitchLength), "tool.tankTrailingHitchLength", "Tank trailing hitch", 0.1, 30, SettingUnit.Metre),
        R<ToolConfig>(nameof(ToolConfig.TrailingToolToPivotLength), "tool.trailingToolToPivotLength", "Pivot distance", -20, 20, SettingUnit.Metre),
        R<ToolConfig>(nameof(ToolConfig.PassiveAggressiveness), "tool.passiveAggressiveness", "Implement aggressiveness", 50, 150, SettingUnit.Percent, whole: true),
        R<ToolConfig>(nameof(ToolConfig.ImplementGpsAntennaForeAft), "tool.implementGpsAntennaForeAft", "Implement antenna fore/aft", -20, 20, SettingUnit.Metre),
        R<ToolConfig>(nameof(ToolConfig.ImplementGpsAntennaRight), "tool.implementGpsAntennaRight", "Implement antenna right", -10, 10, SettingUnit.Metre),
        R<ToolConfig>(nameof(ToolConfig.ImplementGpsAntennaHeight), "tool.implementGpsAntennaHeight", "Implement antenna height", 0, 10, SettingUnit.Metre),
        R<ToolConfig>(nameof(ToolConfig.DraftMaximumOffsetMeters), "tool.draftMaximumOffsetMeters", "Maximum correction", 0.1, 3, SettingUnit.Metre),
        R<ToolConfig>(nameof(ToolConfig.HitchType), "tool.hitchType", "Coupling type", -1, 10, whole: true),
        R<ToolConfig>(nameof(ToolConfig.LookAheadOnSetting), "tool.lookAheadOn", "Look ahead on", 0, 22, SettingUnit.Second),
        R<ToolConfig>(nameof(ToolConfig.LookAheadOffSetting), "tool.lookAheadOff", "Look ahead off", 0, 20, SettingUnit.Second),
        R<ToolConfig>(nameof(ToolConfig.TurnOffDelay), "tool.turnOffDelay", "Turn off delay", 0, 10, SettingUnit.Second),
        R<ToolConfig>(nameof(ToolConfig.MinCoverage), "tool.minCoverage", "Min coverage", 0, 100, SettingUnit.Percent, whole: true),
        R<ToolConfig>(nameof(ToolConfig.SectionColors), null, "Section colour", 0, 0xFFFFFF, whole: true),
        R<ToolConfig>(nameof(ToolConfig.SingleCoverageColor), null, "Coverage colour", 0, 0xFFFFFF, whole: true),
        R<ToolConfig>(nameof(ToolConfig.DefaultSectionWidth), "tool.defaultSectionWidth", "Default width", 10, 1000, SettingUnit.Centimetre),
        R<ToolConfig>(nameof(ToolConfig.SlowSpeedCutoff), "tool.slowSpeedCutoff", "Slow speed cutoff", 0, 30, SettingUnit.KmH),
        R<ToolConfig>(nameof(ToolConfig.CoverageMargin), "tool.coverageMargin", "Coverage margin", 0, 100, SettingUnit.Centimetre),
        // At least 10 cm (no row or nozzle is closer): 1 typed for 1 m is refused. The config.set
        // value is "section,cm" (VehicleToolLimits.Check).
        R<ToolConfig>(nameof(ToolConfig.SectionWidths), "tool.sectionWidth", "Section width", 10, 5000, SettingUnit.Centimetre),
        R<ToolConfig>(nameof(ToolConfig.Zones), "tool.zones", "Number of zones", 1, 8, whole: true),
        R<ToolConfig>(nameof(ToolConfig.ZoneRanges), null, "Zone end section", 0, ToolConfig.MaxSections, whole: true),
        R<ConfigurationStore>(nameof(ConfigurationStore.NumSections), "tool.numSections", "Number of sections", 1, ToolConfig.MaxSections, whole: true),
        // Worked out by the app from the section widths, not set by anyone: any number.
        R<ConfigurationStore>(nameof(ConfigurationStore.SectionPositions), null, "Section position", -Inf, Inf),

        // ── Guidance and U-turns ──
        R<GuidanceConfig>(nameof(GuidanceConfig.GoalPointLookAheadHold), "autosteer.steerResponseHold", "Steer response hold", 1, 10),
        R<GuidanceConfig>(nameof(GuidanceConfig.GoalPointLookAheadMult), "autosteer.speedFactor", "Speed factor", 0.5, 3),
        R<GuidanceConfig>(nameof(GuidanceConfig.GoalPointAcquireFactor), "autosteer.acquireFactor", "Acquire factor", 0.2, 3),
        R<GuidanceConfig>(nameof(GuidanceConfig.MinLookAheadDistance), null, "Min look ahead distance", 0, 20, SettingUnit.Metre),
        R<GuidanceConfig>(nameof(GuidanceConfig.PurePursuitIntegralGain), "autosteer.integralGain", "Integral gain", 0, 1),
        R<GuidanceConfig>(nameof(GuidanceConfig.StanleyDistanceErrorGain), "autosteer.stanleyAggressiveness", "Stanley aggressiveness", 0, 10),
        R<GuidanceConfig>(nameof(GuidanceConfig.StanleyHeadingErrorGain), "autosteer.stanleyOvershootReduction", "Stanley overshoot reduction", 0, 10),
        R<GuidanceConfig>(nameof(GuidanceConfig.StanleyIntegralGainAB), null, "Stanley integral gain", 0, 1),
        R<GuidanceConfig>(nameof(GuidanceConfig.StanleyIntegralDistanceAwayTriggerAB), null, "Stanley integral distance", 0, 10, SettingUnit.Metre),
        // U-turn, AgOpenGPS's U-turn settings (ConfigModule): the radius box starts at 2 m
        // (nudYouTurnRadius), the distance from the boundary at 0 (nudTurnDistanceFromBoundary sets no
        // Minimum), both up to the NumericUpDown's 100; the extension steps from 3 to 50
        // (btnDistanceDn/Up). A negative distance put the turn line outside the fence
        // (GetOrComputeSyntheticHeadland uses it as it is), and every turn with it.
        R<GuidanceConfig>(nameof(GuidanceConfig.UTurnRadius), "uturn.radius", "U-turn radius", 2, 100, SettingUnit.Metre),
        R<GuidanceConfig>(nameof(GuidanceConfig.UTurnExtension), "uturn.extension", "U-turn extension", 3, 50, SettingUnit.Metre),
        R<GuidanceConfig>(nameof(GuidanceConfig.UTurnDistanceFromBoundary), "uturn.distanceFromBoundary", "Distance from boundary", 0, 100, SettingUnit.Metre),
        R<GuidanceConfig>(nameof(GuidanceConfig.UTurnStyle), "uturn.style", "U-turn style", choices: typeof(YouTurn.YouTurnType)),
        // AgOpenGPS FormSteer's -80 % to +100 %.
        R<GuidanceConfig>(nameof(GuidanceConfig.UTurnCompensation), "autosteer.uTurnCompensation", "U-turn compensation", 0.2, 2, SettingUnit.ChangePercent),
        // The shortest U-turn is half a circle at the smallest radius (2 m): some 6 m; 10 km is no turn at all.
        R<GuidanceConfig>(nameof(GuidanceConfig.MaxTurnLength), "uturn.maxTurnLength", "Max Turn Length", 10, 10000, SettingUnit.Metre),
        R<GuidanceConfig>(nameof(GuidanceConfig.UTurnSmoothing), "uturn.smoothing", "Smoothing", 1, 50, whole: true),
        // AgOpenGPS's tram settings: 1 to 999 passes (FormTram); the first tram pass from 1.
        R<GuidanceConfig>(nameof(GuidanceConfig.TramPasses), "tram.passes", "Tram passes", 1, 999, whole: true),
        R<GuidanceConfig>(nameof(GuidanceConfig.TramLine), "tram.line", "First tram pass", 1, 999, whole: true),

        // ── AutoSteer (the panel's and the wizard's boxes) ──
        R<AutoSteerConfig>(nameof(AutoSteerConfig.WasOffset), "autosteer.wasOffset", "WAS offset", -4000, 4000, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.CountsPerDegree), "autosteer.countsPerDegree", "Counts per degree", 1, 255),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.Ackermann), "autosteer.ackermann", "Ackermann", 0, 200, SettingUnit.Percent, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.DeadzoneHeading), "autosteer.deadzoneHeading", "Deadzone heading", 0, 5, SettingUnit.Degree),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.DeadzoneDelay), "autosteer.deadzoneDelay", "Deadzone delay", 0, 50, whole: true),
        // The module's copy of the acquire factor; the one guidance uses is GuidanceConfig's.
        R<AutoSteerConfig>(nameof(AutoSteerConfig.AcquireFactor), null, "Acquire factor", 0.2, 3),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.ProportionalGain), "autosteer.proportionalGain", "Proportional gain", 1, 200, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.MaxPwm), "autosteer.maxPwm", "Max PWM", 50, 255, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.MinPwm), "autosteer.minPwm", "Min PWM", 1, 200, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.TurnSensorCounts), "autosteer.turnSensorCounts", "Turn sensor counts", 0, 255, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.PressureTripPoint), "autosteer.pressureTripPoint", "Pressure trip point", 0, 99, SettingUnit.Percent, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.CurrentTripPoint), "autosteer.currentTripPoint", "Current trip point", 0, 99, SettingUnit.Percent, whole: true),
        // Choices the panel offers: IBT2 / Cytron, differential / single, X / Y, none / switch / button.
        R<AutoSteerConfig>(nameof(AutoSteerConfig.MotorDriver), "autosteer.motorDriver", "Motor driver", 0, 1, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.AdConverter), "autosteer.adConverter", "A/D converter", 0, 1, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.ImuAxisSwap), "autosteer.imuAxisSwap", "IMU axis", 0, 1, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.ExternalEnable), "autosteer.externalEnable", "Steer enable method", 0, 2, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.SideHillCompensation), "autosteer.sideHillCompensation", "Side hill compensation", 0, 1),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.ManualTurnsSpeed), "autosteer.manualTurnsSpeed", "Manual turns speed", 0, 20, SettingUnit.KmH),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.MinSteerSpeed), "autosteer.minSteerSpeed", "Min steer speed", 0, 10, SettingUnit.KmH),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.MaxSteerSpeed), "autosteer.maxSteerSpeed", "Max steer speed", 0, 50, SettingUnit.KmH),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.LineWidth), "autosteer.lineWidth", "Line width", 1, 8, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.NudgeDistance), "autosteer.nudgeDistance", "Nudge distance", 1, 1000, SettingUnit.Centimetre, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.RefNudgeDistance), "autosteer.refNudgeDistance", "Reference nudge distance", 1, 500, SettingUnit.Centimetre, whole: true),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.NextGuidanceTime), "autosteer.nextGuidanceTime", "Next guidance", 0, 10, SettingUnit.Second),
        R<AutoSteerConfig>(nameof(AutoSteerConfig.CmPerPixel), "autosteer.cmPerPixel", "Cm per pixel", 1, 100, whole: true),

        // ── GPS, NTRIP, roll ──
        R<ConnectionConfig>(nameof(ConnectionConfig.NtripCasterPort), null, "NTRIP port", 1, 65535, whole: true),
        R<ConnectionConfig>(nameof(ConnectionConfig.GpsUpdateRate), null, "GPS update rate", 1, 100, SettingUnit.Hertz, whole: true),
        R<ConnectionConfig>(nameof(ConnectionConfig.DualHeadingOffset), "gps.dualHeadingOffset", "Heading offset", -180, 180, SettingUnit.Degree),
        R<ConnectionConfig>(nameof(ConnectionConfig.DualReverseDistance), "gps.dualReverseDistance", "Reverse distance", 0.01, 10, SettingUnit.Metre),
        R<ConnectionConfig>(nameof(ConnectionConfig.DualSwitchSpeed), "gps.dualSwitchSpeed", "Switch speed", 0, 30, SettingUnit.KmH),
        // AgOpenGPS offers two pairs only (5 cm / 50 cm and 10 cm / 100 cm, ConfigData): any
        // positive step a receiver can resolve is allowed here, 0 or less is not.
        R<ConnectionConfig>(nameof(ConnectionConfig.MinGpsStep), "gps.minGpsStep", "Minimum GPS step", 0.01, 1, SettingUnit.Metre),
        R<ConnectionConfig>(nameof(ConnectionConfig.FixToFixDistance), "gps.fixToFixDistance", "Fix-to-fix heading distance", 0.1, 10, SettingUnit.Metre),
        R<ConnectionConfig>(nameof(ConnectionConfig.HeadingFusionWeight), "gps.headingFusionWeight", "Heading fusion", 0, 1),
        // 0 GPS, 1 dual, 2 IMU, 3 fusion.
        R<ConnectionConfig>(nameof(ConnectionConfig.HeadingSource), null, "Heading source", 0, 3, whole: true),
        // A GGA fix quality, 0 to 8.
        R<ConnectionConfig>(nameof(ConnectionConfig.MinFixQuality), null, "Min fix quality", 0, 8, whole: true),
        // 0 warn, 1 pause AutoSteer, 2 stop sections.
        R<ConnectionConfig>(nameof(ConnectionConfig.RtkLostAction), "gps.rtkLostAction", "RTK lost action", 0, 2, whole: true),
        R<ConnectionConfig>(nameof(ConnectionConfig.MaxDifferentialAge), null, "Max differential age", 0, 600, SettingUnit.Second),
        R<ConnectionConfig>(nameof(ConnectionConfig.MaxHdop), null, "Max HDOP", 0, 99),
        R<AhrsConfig>(nameof(AhrsConfig.RollZero), "roll.rollZero", "Roll zero", -30, 30, SettingUnit.Degree),
        R<AhrsConfig>(nameof(AhrsConfig.RollFilter), "roll.rollFilter", "Roll filter", 0, 0.99),
        R<AhrsConfig>(nameof(AhrsConfig.FusionWeight), null, "IMU fusion weight", 0, 1),
        R<AhrsConfig>(nameof(AhrsConfig.ForwardCompensation), null, "Forward compensation", -10, 10),
        R<AhrsConfig>(nameof(AhrsConfig.ReverseCompensation), null, "Reverse compensation", -10, 10),

        // ── Machine module (each sent in one byte) ──
        R<MachineConfig>(nameof(MachineConfig.RaiseTime), "machine.raiseTime", "Raise time", 0, 255, SettingUnit.Second, whole: true),
        R<MachineConfig>(nameof(MachineConfig.LowerTime), "machine.lowerTime", "Lower time", 0, 255, SettingUnit.Second, whole: true),
        R<MachineConfig>(nameof(MachineConfig.LookAhead), "machine.lookAhead", "Look ahead", 0, 20, SettingUnit.Second),
        R<MachineConfig>(nameof(MachineConfig.User1Value), "machine.user1", "User 1", 0, 255, whole: true),
        R<MachineConfig>(nameof(MachineConfig.User2Value), "machine.user2", "User 2", 0, 255, whole: true),
        R<MachineConfig>(nameof(MachineConfig.User3Value), "machine.user3", "User 3", 0, 255, whole: true),
        R<MachineConfig>(nameof(MachineConfig.User4Value), "machine.user4", "User 4", 0, 255, whole: true),
        R<MachineConfig>(nameof(MachineConfig.PinAssignments), null, "Pin function", choices: typeof(PinFunction)),

        // ── Tram ──
        // AgOpenGPS's tram width: 1 cm to 100 m (FormConfig). The tram editor's own width and passes
        // use the same rules (MainViewModel.Tram.Remote).
        R<TramConfig>(nameof(TramConfig.TramWidth), "tram.width", "Tram width", 0.01, 100, SettingUnit.Metre),
        R<TramConfig>(nameof(TramConfig.Passes), null, "Tram passes", 1, 999, whole: true),
        R<TramConfig>(nameof(TramConfig.DisplayMode), null, "Tram display", choices: typeof(TramDisplayMode)),
        R<TramConfig>(nameof(TramConfig.Alpha), null, "Tram transparency", 0, 1),
        R<TramConfig>(nameof(TramConfig.CurrentPass), null, "Current tram pass", 0, 100000, whole: true),
        R<TramConfig>(nameof(TramConfig.StartPass), null, "Tram start pass", 0, 999, whole: true),

        // ── Display ──
        R<DisplayConfig>(nameof(DisplayConfig.DayStartHour), null, "Day starts", 0, 23, SettingUnit.Hour, whole: true),
        R<DisplayConfig>(nameof(DisplayConfig.NightStartHour), null, "Night starts", 0, 23, SettingUnit.Hour, whole: true),
        R<DisplayConfig>(nameof(DisplayConfig.ExtraGuidelinesCount), "display.extraGuidelinesCount", "Extra guidelines", 1, 50, whole: true),
        R<DisplayConfig>(nameof(DisplayConfig.UiScale), "display.uiScale", "Screen scale", SettingUnit.Percent, DisplayConfig.UiScaleSteps),
        // 1 Ultra to 6 Minimum: the coverage display's cell size.
        R<DisplayConfig>(nameof(DisplayConfig.DisplayResolutionMultiplier), null, "Display resolution", 1, 6),

        // ── Simulator ── its heading as it drives: any direction.
        R<SimulatorConfig>(nameof(SimulatorConfig.Heading), null, "Simulator heading", -Inf, Inf),
    };

    private static readonly Dictionary<(Type, string), SettingRule> ByProperty = All.ToDictionary(r => (r.Owner, r.Property));
    private static readonly Dictionary<string, SettingRule> ByKeyMap = All.Where(r => r.Key != null).ToDictionary(r => r.Key!, StringComparer.Ordinal);

    /// <summary>Every rule, for the tests and for a client that builds its inputs from them.</summary>
    public static IReadOnlyList<SettingRule> Rules => All;

    /// <summary>The rule of <paramref name="property"/> on <paramref name="owner"/> (or a class it derives from); null when it has none.</summary>
    public static SettingRule? For(Type owner, string property)
    {
        for (var t = owner; t != null; t = t.BaseType)
            if (ByProperty.TryGetValue((t, property), out var r)) return r;
        return null;
    }

    /// <summary>The rule a <c>config.set</c> key writes; null when it writes none (a switch, a text).</summary>
    public static SettingRule? ByKey(string key) => ByKeyMap.TryGetValue(key, out var r) ? r : null;

    /// <summary>
    /// Null when <paramref name="value"/> (as stored) is good for <paramref name="rule"/>; otherwise
    /// why not, for the operator, in their units.
    /// </summary>
    public static string? Why(SettingRule rule, double value, bool metric = true) => Why(rule, value, metric, StoreSlack(rule.Unit));

    internal static string? Why(SettingRule r, double v, bool metric, double slack)
    {
        if (!double.IsFinite(v))
            return $"{r.Name} must be a number (not {Text(v)})";
        if (r.Choices is { } e)
        {
            if (v == Math.Floor(v) && v >= int.MinValue && v <= int.MaxValue && Enum.IsDefined(e, Enum.ToObject(e, (int)v)))
                return null;
            return $"{r.Name} must be one of {string.Join(", ", Enum.GetValues(e).Cast<object>().Select(o => Convert.ToInt32(o, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)))} (not {Text(v)})";
        }
        if (r.OneOf is { } set)
            return set.Any(s => s == v) ? null
                : $"{r.Name} must be one of {string.Join(", ", set.Select(s => s.ToString(CultureInfo.InvariantCulture)))}{Symbol(r.Unit, metric)} (not {Text(v)})";
        if (r.Whole && v != Math.Floor(v))
            return $"{r.Name} must be a whole number (not {Text(v)})";
        if (v < r.Min - slack || v > r.Max + slack)
        {
            string unit = Symbol(r.Unit, metric);
            if (unit.Length > 0 && unit != "°" && unit != "%") unit = " " + unit;
            return $"{r.Name} must be {Show(r.Min, r.Unit, metric)} to {Show(r.Max, r.Unit, metric)}{unit} (not {Show(v, r.Unit, metric)}{unit})";
        }
        return null;
    }

    /// <summary>A value as it is written in a refusal: invariant, NaN and the infinities by name.</summary>
    public static string Text(double v) =>
        double.IsNaN(v) ? "NaN" : double.IsPositiveInfinity(v) ? "Infinity" : double.IsNegativeInfinity(v) ? "-Infinity"
        : v.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>A <c>config.set</c> value of <paramref name="rule"/>'s key as stored (U-turn compensation is sent in percent).</summary>
    public static double FromKeyValue(SettingRule rule, double sent) =>
        rule.Unit == SettingUnit.ChangePercent ? GuidanceConfig.UTurnCompensationFromPercent(sent) : sent;

    // An imperial box shows the value converted and rounded (31.1 mph for the 50 km/h limit), and
    // the value typed back converts to a little past the limit (50.05 km/h): half a shown step
    // (0.05 of the unit) past either end is the limit itself. The store takes what an imperial
    // operator's edit can bring, whatever the units are now (VehicleToolLimits checks the
    // operator's edit in their own units).
    internal static double RoundingSlack(SettingUnit u, bool metric) => metric ? 1e-9 : StoreSlack(u);

    private static double StoreSlack(SettingUnit u) => u switch
    {
        SettingUnit.Metre => 0.05 * 0.3048,
        SettingUnit.Centimetre => 0.05 * 2.54,
        SettingUnit.KmH => 0.05 * 1.609344,
        _ => 1e-9,
    };

    internal static string Show(double v, SettingUnit u, bool metric)
    {
        double shown = u == SettingUnit.ChangePercent ? GuidanceConfig.UTurnCompensationToPercent(v)
            : metric ? v : u switch
            {
                SettingUnit.Metre => v / 0.3048,
                SettingUnit.Centimetre => v / 2.54,
                SettingUnit.KmH => v / 1.609344,
                _ => v,
            };
        return shown.ToString("0.##", CultureInfo.InvariantCulture);
    }

    internal static string Symbol(SettingUnit u, bool metric) => u switch
    {
        SettingUnit.Metre => metric ? "m" : "ft",
        SettingUnit.Centimetre => metric ? "cm" : "in",
        SettingUnit.Degree => "°",
        SettingUnit.DegreePerSecond => "°/s",
        SettingUnit.Second => "s",
        SettingUnit.Hour => "h",
        SettingUnit.KmH => metric ? "km/h" : "mph",
        SettingUnit.Percent or SettingUnit.ChangePercent => "%",
        SettingUnit.Hertz => "Hz",
        _ => "",
    };

    private static SettingRule R<T>(string property, string? key, string name, double min, double max,
        SettingUnit unit = SettingUnit.None, bool whole = false) =>
        new(typeof(T), property, key, name, min, max, unit, whole, null, null);

    private static SettingRule R<T>(string property, string? key, string name, Type choices) =>
        new(typeof(T), property, key, name, double.NegativeInfinity, double.PositiveInfinity, SettingUnit.None, true, choices, null);

    private static SettingRule R<T>(string property, string? key, string name, SettingUnit unit, int[] oneOf) =>
        new(typeof(T), property, key, name, oneOf.Min(), oneOf.Max(), unit, true, null, oneOf);
}
