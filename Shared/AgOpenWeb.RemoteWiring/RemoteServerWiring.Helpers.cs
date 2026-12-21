// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// Helpers for RemoteServerWiring.Wire — moved verbatim from the Desktop App class so
// every host (Desktop/headless/iOS/Android) shares one web-command→VM/service mapping.
using System;
using System.Linq;
using System.Threading.Tasks;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace AgOpenWeb.RemoteWiring;

public static partial class RemoteServerWiring
{
    // A browser without control is an observer: it sees everything and changes nothing
    // (#397). Only these ids run for it; the hub handles control.*, diag.ping and diag.client itself.
    // Fail-closed: a new id needs control unless it is added here, and only a request
    // that changes no setting, data or machine state belongs here.
    internal static readonly System.Collections.Generic.HashSet<string> ObserverIds = new()
    {
        "boundary.refresh", // rebuilds the boundary menu list from the open field
        "lists.refresh",    // a panel showing fields, jobs or profiles opened: read them again (#604)
        "import.scan",      // lists the Import folder for a picker that opened
    };

    /// <summary>A number a command carries, finite only. "NaN" and "Infinity" parse as numbers and
    /// pass every "more than" test and <c>Math.Clamp</c>: <c>offset.set|NaN,0</c> put every GPS
    /// position at NaN. The page checks its numbers first; this is for any other sender.</summary>
    internal static bool FiniteNumber(string text, out double d) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out d) && double.IsFinite(d);

    /// <summary>Parse a whole-number setting, rounding a decimal ("12.5" → 13) rather than
    /// rejecting it (#112).</summary>
    internal static bool TryParseRoundedInt(string val, out int i)
    {
        i = 0;
        if (!double.TryParse(val, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d)
            || double.IsNaN(d) || d > int.MaxValue || d < int.MinValue)
            return false;
        i = (int)Math.Round(d, MidpointRounding.AwayFromZero);
        return true;
    }

    // config.set as the web client sends it, or any other sender: the store refuses a value no
    // setting takes (SettingRules, #1098), and VehicleToolLimits first checks the rules between
    // settings (an overlap as wide as the implement puts every pass on one line) and says why in
    // the operator's units. Returns why a value was refused, or what the app changed on its own,
    // for the operator; null when it was simply applied.
    internal static string? ApplyCheckedConfigSet(AgOpenWeb.Models.Configuration.ConfigurationStore store,
        AgOpenWeb.Services.Interfaces.IConfigurationService cfg, string key, string val)
    {
        // Reject malformed input before the general parsers can ignore it or turn it into false.
        if (AgOpenWeb.Models.FeatureSwitches.IsPassiveSetting(key))
        {
            var rule = AgOpenWeb.Models.Configuration.SettingRules.ByKey(key);
            if (rule == null && val is not ("0" or "1")) return $"{key} must be 0 or 1";
            if (rule != null && !FiniteNumber(val, out _)) return $"{rule.Name} must be a finite number";
        }
        if (AgOpenWeb.Models.Configuration.VehicleToolLimits.Check(key, val, store) is { } refused)
            return refused;

        var tool = store.Tool;
        bool harvester = store.Vehicle.Type == AgOpenWeb.Models.VehicleType.Harvester;
        bool wasFront = tool.IsToolFrontFixed;

        using (var sent = AgOpenWeb.Models.Configuration.SettingSource.Command(store, "config.set|" + key))
        {
            ApplyConfigSet(store, cfg, key, val);
            if (sent.Refused.Count > 0)
                return string.Join(". ", sent.Refused.Select(r => r.Reason));
        }

        if (AgOpenWeb.Models.Configuration.VehicleToolLimits.ApplySectionTiming(key, store) is { } timing)
            return timing;
        // A harvester's header is front-mounted (#111): say so rather than ignore the choice.
        if (key == "tool.type" && harvester && !string.Equals(val, "front", System.StringComparison.OrdinalIgnoreCase))
            return "A combine takes only a front implement (its header)";
        if (key == "vehicle.type" && !harvester && store.Vehicle.Type == AgOpenWeb.Models.VehicleType.Harvester && !wasFront)
            return "Implement set to front: a combine takes only a front implement";
        return null;
    }

    // Config bridge (Phase 9a+): apply one "key:value" config write from the web client.
    // Device settings (e.g. units) persist immediately via SaveAppSettings; profile
    // settings (vehicle dims) take live effect only — the client persists them with a
    // profile.save. Grows as later sub-phases expose more of ConfigurationStore. Runs
    // on the UI thread.
    private static void ApplyConfigSet(AgOpenWeb.Models.Configuration.ConfigurationStore store,
        AgOpenWeb.Services.Interfaces.IConfigurationService cfg, string key, string val)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        bool D(out double d) => double.TryParse(val, System.Globalization.NumberStyles.Float, inv, out d);
        // Whole-number settings accept a decimal and round it: metric input like "12.5" was
        // silently dropped by a strict int parse (imperial input was already rounded, #112).
        bool I(out int i) => TryParseRoundedInt(val, out i);
        bool B() => val == "1";
        bool IDX(out int i, out string rest) // "i,rest" — indexed array writes
        {
            var k = val.IndexOf(','); rest = ""; i = 0;
            if (k <= 0 || !int.TryParse(val[..k], out i)) return false;
            rest = val[(k + 1)..]; return true;
        }
        var veh = store.Vehicle; var con = store.Connections; var ahrs = store.Ahrs;
        var tool = store.Tool; var gd = store.Guidance; var mch = store.Machine; var disp = store.Display;
        var ast = store.AutoSteer;
        switch (key)
        {
            case "units": store.IsMetric = val == "metric"; cfg.SaveAppSettings(); return; // device setting
            // --- Network IO module-present flags (ConfigStore.Connections). Device
            // settings → persist now; they drive the Status frame's *Configured dots. ---
            case "conn.gpsConfigured": con.IsGpsConfigured = B(); cfg.SaveAppSettings(); return;
            case "conn.imuConfigured": con.IsImuConfigured = B(); cfg.SaveAppSettings(); return;
            case "conn.autoSteerConfigured": con.IsAutoSteerConfigured = B(); cfg.SaveAppSettings(); return;
            case "conn.machineConfigured": con.IsMachineConfigured = B(); cfg.SaveAppSettings(); return;
            // --- AgShare cloud settings (ConfigStore.Connections). Persist on change. ---
            case "conn.agShareServer": con.AgShareServer = val; cfg.SaveAppSettings(); return;
            case "conn.agShareApiKey": // the mask = unchanged (the client never has the key)
                if (val == AgOpenWeb.RemoteServer.Secrets.Mask) return;
                con.AgShareApiKey = val; cfg.SaveAppSettings(); return;
            case "conn.agShareEnabled": con.AgShareEnabled = B(); cfg.SaveAppSettings(); return;
            case "conn.rtcmBroadcast": con.RtcmBroadcast = B(); cfg.SaveAppSettings(); return;
            case "conn.sendCorrectedPosition": con.SendCorrectedPosition = B(); cfg.SaveAppSettings(); return;
            case "conn.ntripEnabled": con.NtripEnabled = B(); cfg.SaveAppSettings(); return; // the VM connects / disconnects
            case "conn.ntripProfilePerField": con.NtripProfilePerField = B(); cfg.SaveAppSettings(); return; // the VM applies the mode
            // --- Vehicle config (Phase 9b). Live effect; persisted by a profile.save. ---
            case "vehicle.type":
                if (I(out var ty))
                {
                    veh.Type = (AgOpenWeb.Models.VehicleType)ty;
                    // A harvester's header is front-mounted: AgOpenGPS ConfigTool forces
                    // the tool to Front Fixed and hides the other types (#111).
                    if (veh.Type == AgOpenWeb.Models.VehicleType.Harvester) tool.SetToolType("front");
                }
                return;
            case "vehicle.hitchType": if (I(out var ht)) veh.HitchType = ht; return;
            case "vehicle.hitchLength": if (D(out var d1)) veh.HitchLength = d1; return;
            case "vehicle.threePointHitchLength": if (D(out var d1b)) veh.ThreePointHitchLength = d1b; return;
            case "vehicle.frontHitchLength": if (D(out var d1c)) veh.FrontHitchLength = d1c; return;
            case "vehicle.wheelbase": if (D(out var d2)) veh.Wheelbase = d2; return;
            case "vehicle.trackWidth": if (D(out var d3)) veh.TrackWidth = d3; return;
            case "vehicle.antennaPivot": if (D(out var d4)) veh.AntennaPivot = d4; return;
            case "vehicle.antennaHeight": if (D(out var d5)) veh.AntennaHeight = d5; return;
            case "vehicle.antennaOffset": if (D(out var d6)) veh.AntennaOffset = d6; return;
            case "vehicle.imuPivot": if (D(out var di1)) veh.ImuPivot = di1; return;
            case "vehicle.imuHeight": if (D(out var di2)) veh.ImuHeight = di2; return;
            case "vehicle.imuOffset": if (D(out var di3)) veh.ImuOffset = di3; return;
            case "vehicle.antennaSide": // L/C/R presets (mirror ConfigurationViewModel)
                if (val == "center") veh.AntennaOffset = 0;
                else if (val == "left") veh.AntennaOffset = System.Math.Abs(veh.AntennaOffset) < 0.01 ? -0.5 : -System.Math.Abs(veh.AntennaOffset);
                else if (val == "right") veh.AntennaOffset = System.Math.Abs(veh.AntennaOffset) < 0.01 ? 0.5 : System.Math.Abs(veh.AntennaOffset);
                return;
            // --- GPS data source (ConfigStore.Connections) ---
            case "gps.isDualGps": con.IsDualGps = B(); return;
            case "gps.dualHeadingOffset": if (D(out var g1)) con.DualHeadingOffset = g1; return;
            case "gps.dualReverseDistance": if (D(out var g2)) con.DualReverseDistance = g2; return;
            case "gps.autoDualFix": con.AutoDualFix = B(); return;
            case "gps.dualSwitchSpeed": if (D(out var g3)) con.DualSwitchSpeed = g3; return;
            case "gps.minGpsStep": if (D(out var g4)) con.MinGpsStep = g4; return;
            case "gps.fixToFixDistance": if (D(out var g5)) con.FixToFixDistance = g5; return;
            case "gps.headingFusionWeight": if (D(out var g6)) con.HeadingFusionWeight = g6; return;
            case "gps.reverseDetection": con.ReverseDetection = B(); return;
            case "gps.rtkLostAlarm": con.RtkLostAlarm = B(); return;
            case "gps.rtkLostAction": if (I(out var ra)) con.RtkLostAction = ra; return;
            // --- Roll / AHRS (ConfigStore.Ahrs) ---
            case "roll.rollZero": if (D(out var r1)) ahrs.RollZero = r1; return;
            case "roll.rollFilter": if (D(out var r2)) ahrs.RollFilter = r2; return;
            case "roll.isRollInvert": ahrs.IsRollInvert = B(); return;
            case "roll.setZero": ahrs.RollZero = 0; return; // mirror SetRollZeroCommand
            // --- Tool / Implement (ConfigStore.Tool + NumSections) ---
            case "tool.type": // front/rear/tbt/trailing; a harvester only takes front (#111)
                tool.SetToolType(veh.Type == AgOpenWeb.Models.VehicleType.Harvester ? "front" : val); return;
            case "tool.hitchType": if (I(out var th)) tool.HitchType = th; return;
            case "tool.workingPointFromHitch": if (D(out var t1)) tool.WorkingPointFromHitch = t1; return;
            case "tool.trailingHitchLength": if (D(out var t2)) tool.TrailingHitchLength = t2; return;
            case "tool.tankTrailingHitchLength": if (D(out var t3)) tool.TankTrailingHitchLength = t3; return;
            case "tool.length": if (D(out var t4)) tool.Length = t4; return;
            case "tool.lookAheadOn": if (D(out var t5)) tool.LookAheadOnSetting = t5; return;
            case "tool.lookAheadOff": if (D(out var t6)) tool.LookAheadOffSetting = t6; return;
            case "tool.turnOffDelay": if (D(out var t7)) tool.TurnOffDelay = t7; return;
            case "tool.offset": if (D(out var t8)) tool.Offset = t8; return;
            case "tool.overlap": if (D(out var t9)) tool.Overlap = t9; return;
            case "tool.trailingToolToPivotLength": if (D(out var t10)) tool.TrailingToolToPivotLength = t10; return;
            case "tool.continuousDraftEnabled": tool.ContinuousDraftEnabled = B(); return;
            case "tool.curveCompensation": tool.CurveCompensation = B(); return;
            case "tool.passiveAggressiveness": if (I(out var gain)) tool.PassiveAggressiveness = gain; return;
            case "tool.allowPandaTilt": tool.AllowPandaTilt = B(); return;
            case "tool.implementGpsAntennaForeAft": if (D(out var td1)) tool.ImplementGpsAntennaForeAft = td1; return;
            case "tool.implementGpsAntennaRight": if (D(out var td2)) tool.ImplementGpsAntennaRight = td2; return;
            case "tool.implementGpsAntennaHeight": if (D(out var td4)) tool.ImplementGpsAntennaHeight = td4; return;
            case "tool.draftMaximumOffsetMeters": if (D(out var td3)) tool.DraftMaximumOffsetMeters = td3; return;
            case "tool.slowSpeedCutoff": if (D(out var t11)) tool.SlowSpeedCutoff = t11; return;
            case "tool.coverageMargin": if (D(out var t12)) tool.CoverageMargin = t12; return;
            // The operator's section count and default width set every section (#676).
            case "tool.defaultSectionWidth": if (D(out var t13)) store.ApplyDefaultSectionWidth(t13); return;
            case "tool.minCoverage": if (I(out var t14)) tool.MinCoverage = t14; return;
            case "tool.numSections": if (I(out var t15)) store.ApplySectionCount(t15); return;
            case "tool.zones": if (I(out var t16)) tool.Zones = t16; return;
            case "tool.isSectionsNotZones": tool.IsSectionsNotZones = B(); return;
            case "tool.isMultiColoredSections": tool.IsMultiColoredSections = B(); return;
            case "tool.isSectionOffWhenOut": tool.IsSectionOffWhenOut = B(); return;
            case "tool.isHeadlandSectionControl": tool.IsHeadlandSectionControl = B(); return;
            case "tool.isWorkSwitchEnabled": tool.IsWorkSwitchEnabled = B(); return;
            case "tool.isWorkSwitchActiveLow": tool.IsWorkSwitchActiveLow = B(); return;
            case "tool.isWorkSwitchManualSections": tool.IsWorkSwitchManualSections = B(); return;
            case "tool.isSteerSwitchEnabled": tool.IsSteerSwitchEnabled = B(); return;
            case "tool.isSteerSwitchManualSections": tool.IsSteerSwitchManualSections = B(); return;
            case "tool.offsetSide": // left/right/zero (sign on Offset)
                tool.Offset = val == "zero" ? 0 : val == "left" ? -System.Math.Abs(tool.Offset == 0 ? 0.5 : tool.Offset) : System.Math.Abs(tool.Offset == 0 ? 0.5 : tool.Offset);
                return;
            case "tool.overlapSide": // overlap(+)/gap(-)/zero
                tool.Overlap = val == "zero" ? 0 : val == "gap" ? -System.Math.Abs(tool.Overlap == 0 ? 0.1 : tool.Overlap) : System.Math.Abs(tool.Overlap == 0 ? 0.1 : tool.Overlap);
                return;
            case "tool.pivotSide": // behind(+)/ahead(-)/zero
                tool.TrailingToolToPivotLength = val == "zero" ? 0 : val == "ahead" ? -System.Math.Abs(tool.TrailingToolToPivotLength == 0 ? 0.5 : tool.TrailingToolToPivotLength) : System.Math.Abs(tool.TrailingToolToPivotLength == 0 ? 0.5 : tool.TrailingToolToPivotLength);
                return;
            case "tool.sectionWidth": if (IDX(out var swi, out var swv) && double.TryParse(swv, System.Globalization.NumberStyles.Float, inv, out var swd)) tool.SetSectionWidth(swi, swd); return;
            case "tool.zoneEnd": if (IDX(out var zei, out var zev) && int.TryParse(zev, out var zen)) tool.SetZoneEndSection(zei, zen); return;
            case "tool.sectionColor": if (IDX(out var sci, out var sch) && uint.TryParse(sch, System.Globalization.NumberStyles.HexNumber, inv, out var scc)) tool.SetSectionColor(sci, scc); return;
            case "tool.singleCoverageColor": if (uint.TryParse(val, System.Globalization.NumberStyles.HexNumber, inv, out var scov)) tool.SingleCoverageColor = scov; return;
            // --- U-Turn (ConfigStore.Guidance; saved with the tool profile, #330) ---
            case "uturn.style": if (I(out var u1)) gd.UTurnStyle = u1; return;
            case "uturn.extension": if (D(out var u2)) gd.UTurnExtension = u2; return;
            case "uturn.smoothing": if (I(out var u3)) gd.UTurnSmoothing = u3; return;
            case "uturn.radius": if (D(out var u4)) gd.UTurnRadius = u4; return;
            case "uturn.distanceFromBoundary": if (D(out var u5)) gd.UTurnDistanceFromBoundary = u5; return;
            case "uturn.maxTurnLength": if (D(out var u6)) gd.MaxTurnLength = u6; return;
            // --- Tram (ConfigStore.Guidance + Tram.TramWidth; saved with the tool profile, #330) ---
            case "tram.passes": if (I(out var tp)) gd.TramPasses = tp; return;
            case "tram.display": gd.TramDisplay = B(); return;
            case "tram.line": if (I(out var tl)) gd.TramLine = tl; return;
            case "tram.width": if (D(out var tw)) store.Tram.TramWidth = tw; return; // m (#110)
            case "tram.outerInverted": store.Tram.IsOuterInverted = B(); return; // AgOpenGPS "Override" (#451)
            // --- Machine Control (ConfigStore.Machine) ---
            case "machine.hydraulicLiftEnabled": mch.HydraulicLiftEnabled = B(); return;
            case "machine.raiseTime": if (I(out var m1)) mch.RaiseTime = m1; return;
            case "machine.lookAhead": if (D(out var m2)) mch.LookAhead = m2; return;
            case "machine.lowerTime": if (I(out var m3)) mch.LowerTime = m3; return;
            case "machine.invertRelay": mch.InvertRelay = B(); return;
            case "machine.user1": if (I(out var m4)) mch.User1Value = m4; return;
            case "machine.user2": if (I(out var m5)) mch.User2Value = m5; return;
            case "machine.user3": if (I(out var m6)) mch.User3Value = m6; return;
            case "machine.user4": if (I(out var m7)) mch.User4Value = m7; return;
            case "machine.pin": if (IDX(out var pi, out var pv) && int.TryParse(pv, out var pf)) mch.SetPinAssignment(pi, (AgOpenWeb.Models.Configuration.PinFunction)pf); return;
            case "machine.resetPins": mch.ResetPinAssignments(); return;
            // --- Screen & Alerts (ConfigStore.Display). Device settings → persist now. ---
            case "display.gridVisible": disp.GridVisible = B(); cfg.SaveAppSettings(); return;
            case "display.fieldTextureVisible": disp.FieldTextureVisible = B(); cfg.SaveAppSettings(); return;
            case "display.fieldTextureMoveable": disp.FieldTextureMoveable = B(); cfg.SaveAppSettings(); return;
            case "display.svennArrowVisible": disp.SvennArrowVisible = B(); cfg.SaveAppSettings(); return;
            case "display.headlandDistanceVisible": disp.HeadlandDistanceVisible = B(); cfg.SaveAppSettings(); return;
            case "display.lineSmoothEnabled": disp.LineSmoothEnabled = B(); cfg.SaveAppSettings(); return;
            case "display.autoDayNight": disp.AutoDayNight = B(); cfg.SaveAppSettings(); return;
            case "display.hardwareMessagesEnabled": disp.HardwareMessagesEnabled = B(); cfg.SaveAppSettings(); return;
            case "display.extraGuidelines": disp.ExtraGuidelines = B(); cfg.SaveAppSettings(); return;
            case "display.extraGuidelinesCount": if (I(out var dg)) { disp.ExtraGuidelinesCount = dg; cfg.SaveAppSettings(); } return;
            case "display.uiScale": if (I(out var us)) { disp.UiScale = us; cfg.SaveAppSettings(); } return;
            case "display.uTurnButtonVisible": disp.UTurnButtonVisible = B(); cfg.SaveAppSettings(); return;
            case "display.lateralButtonVisible": disp.LateralButtonVisible = B(); cfg.SaveAppSettings(); return;
            case "display.autoSteerSound": disp.AutoSteerSound = B(); cfg.SaveAppSettings(); return;
            case "display.uTurnSound": disp.UTurnSound = B(); cfg.SaveAppSettings(); return;
            case "display.hydraulicSound": disp.HydraulicSound = B(); cfg.SaveAppSettings(); return;
            case "display.sectionsSound": disp.SectionsSound = B(); cfg.SaveAppSettings(); return;
            case "display.keyboardEnabled": disp.KeyboardEnabled = B(); cfg.SaveAppSettings(); return;
            case "display.startFullscreen": disp.StartFullscreen = B(); cfg.SaveAppSettings(); return;
            case "display.imageryVisible": disp.ImageryVisible = B(); cfg.SaveAppSettings(); return;
            case "display.elevationLogEnabled": disp.ElevationLogEnabled = B(); cfg.SaveAppSettings(); return;
            // --- AutoSteer config (Phase 9). Live effect on ConfigStore.AutoSteer (the
            // SoT the VM binds to); MarkChanged re-fingerprints so the Config frame
            // re-sends and the value persists on a profile.save / Send&Save. Hardware
            // push is the separate (gated) autosteer.* actions, not these edits. ---
            // Tab 1 — Pure Pursuit / Stanley. These (and speedFactor / uTurnCompensation
            // below) write GuidanceConfig — what the pipeline steers with (#99). They keep
            // their autosteer.* ids because they sit on the AutoSteer panel.
            case "autosteer.steerResponseHold": if (D(out var a1)) { gd.GoalPointLookAheadHold = a1; store.MarkChanged(); } return;
            case "autosteer.integralGain": if (D(out var a2)) { gd.PurePursuitIntegralGain = a2; store.MarkChanged(); } return;
            case "autosteer.isStanleyMode": gd.IsPurePursuit = !B(); store.MarkChanged(); return;
            case "autosteer.stanleyAggressiveness": if (D(out var a3)) { gd.StanleyDistanceErrorGain = a3; store.MarkChanged(); } return;
            case "autosteer.stanleyOvershootReduction": if (D(out var a4)) { gd.StanleyHeadingErrorGain = a4; store.MarkChanged(); } return;
            // Tab 2 — Steering Sensor
            case "autosteer.wasOffset": if (I(out var a5)) { ast.WasOffset = a5; store.MarkChanged(); } return;
            case "autosteer.countsPerDegree": if (D(out var a6)) { ast.CountsPerDegree = a6; store.MarkChanged(); } return;
            case "autosteer.ackermann": if (I(out var a7)) { ast.Ackermann = a7; store.MarkChanged(); } return;
            // Max steer angle: the vehicle's, which guidance / U-turn / free drive clamp with (#106).
            case "autosteer.maxSteerAngle": if (D(out var a8)) { veh.MaxSteerAngle = a8; store.MarkChanged(); } return;
            // Tab 3 — Deadzone / Timing
            case "autosteer.deadzoneHeading": if (D(out var a9)) { ast.DeadzoneHeading = a9; store.MarkChanged(); } return;
            case "autosteer.deadzoneDelay": if (I(out var a10)) { ast.DeadzoneDelay = a10; store.MarkChanged(); } return;
            case "autosteer.speedFactor": if (D(out var a11)) { gd.GoalPointLookAheadMult = a11; store.MarkChanged(); } return;
            // Acquire factor lives with the other Pure Pursuit tuning (#99, #110).
            case "autosteer.acquireFactor": if (D(out var a12)) { gd.GoalPointAcquireFactor = a12; store.MarkChanged(); } return;
            // Tab 4 — Gain / PWM
            case "autosteer.proportionalGain": if (I(out var a13)) { ast.ProportionalGain = a13; store.MarkChanged(); } return;
            case "autosteer.maxPwm": if (I(out var a14)) { ast.MaxPwm = a14; store.MarkChanged(); } return;
            case "autosteer.minPwm": if (I(out var a15)) { ast.MinPwm = a15; store.MarkChanged(); } return;
            // Tab 5 — Turn Sensors
            case "autosteer.turnSensorEnabled": ast.TurnSensorEnabled = B(); store.MarkChanged(); return;
            case "autosteer.pressureSensorEnabled": ast.PressureSensorEnabled = B(); store.MarkChanged(); return;
            case "autosteer.currentSensorEnabled": ast.CurrentSensorEnabled = B(); store.MarkChanged(); return;
            case "autosteer.turnSensorCounts": if (I(out var a16)) { ast.TurnSensorCounts = a16; store.MarkChanged(); } return;
            case "autosteer.pressureTripPoint": if (I(out var a17)) { ast.PressureTripPoint = a17; store.MarkChanged(); } return;
            case "autosteer.currentTripPoint": if (I(out var a18)) { ast.CurrentTripPoint = a18; store.MarkChanged(); } return;
            // Tab 6 — Hardware Config
            case "autosteer.danfossEnabled": ast.DanfossEnabled = B(); store.MarkChanged(); return;
            case "autosteer.invertWas": ast.SetInvertWasKeepingCentre(B()); store.MarkChanged(); return; // the offset flips with it
            case "autosteer.invertMotor": ast.InvertMotor = B(); store.MarkChanged(); return;
            case "autosteer.invertRelays": ast.InvertRelays = B(); store.MarkChanged(); return;
            case "autosteer.motorDriver": if (I(out var a19)) { ast.MotorDriver = a19; store.MarkChanged(); } return;
            case "autosteer.adConverter": if (I(out var a20)) { ast.AdConverter = a20; store.MarkChanged(); } return;
            case "autosteer.imuAxisSwap": if (I(out var a21)) { ast.ImuAxisSwap = a21; store.MarkChanged(); } return;
            case "autosteer.externalEnable": if (I(out var a22)) { ast.ExternalEnable = a22; store.MarkChanged(); } return;
            // Tab 7 — Algorithm
            case "autosteer.uTurnCompensation": // panel shows % change from the 1.0 multiplier
                if (D(out var a23)) { gd.UTurnCompensation = AgOpenWeb.Models.Configuration.GuidanceConfig.UTurnCompensationFromPercent(a23); store.MarkChanged(); } return;
            case "autosteer.sideHillCompensation": if (D(out var a24)) { ast.SideHillCompensation = a24; store.MarkChanged(); } return;
            case "autosteer.steerInReverse": ast.SteerInReverse = B(); store.MarkChanged(); return;
            // Tab 8 — Speed Limits
            case "autosteer.manualTurnsEnabled": ast.ManualTurnsEnabled = B(); store.MarkChanged(); return;
            case "autosteer.manualTurnsSpeed": if (D(out var a25)) { ast.ManualTurnsSpeed = a25; store.MarkChanged(); } return; // km/h
            case "autosteer.minSteerSpeed": if (D(out var a26)) { ast.MinSteerSpeed = a26; store.MarkChanged(); } return; // km/h
            case "autosteer.maxSteerSpeed": if (D(out var a27)) { ast.MaxSteerSpeed = a27; store.MarkChanged(); } return; // km/h
            // Tab 9 — Display. Nothing here goes to the steer module, so each is saved at once,
            // as AgOpenGPS does; Send+Save is for the steering settings (#479).
            case "autosteer.lineWidth": if (I(out var a28)) { ast.LineWidth = a28; cfg.SaveAutoSteerDisplaySettings(); } return;
            case "autosteer.nudgeDistance": if (I(out var a29)) { ast.NudgeDistance = a29; cfg.SaveAutoSteerDisplaySettings(); } return;
            case "autosteer.refNudgeDistance": if (I(out var a29r)) { ast.RefNudgeDistance = a29r; cfg.SaveAutoSteerDisplaySettings(); } return;
            case "autosteer.nextGuidanceTime": if (D(out var a30)) { ast.NextGuidanceTime = a30; cfg.SaveAutoSteerDisplaySettings(); } return;
            case "autosteer.cmPerPixel": if (I(out var a31)) { ast.CmPerPixel = a31; cfg.SaveAutoSteerDisplaySettings(); } return;
            // AgOpenGPS: the guidance bar's On/Off (isLightbarOn) and its style, light bar or
            // steer bar (isLightBarNotSteerBar), are separate settings (#479).
            case "autosteer.lightbarEnabled": ast.LightbarEnabled = B(); cfg.SaveAutoSteerDisplaySettings(); return;
            case "autosteer.steerBarEnabled": ast.SteerBarEnabled = B(); cfg.SaveAutoSteerDisplaySettings(); return;
            case "autosteer.guidanceBarOn": ast.GuidanceBarOn = B(); cfg.SaveAutoSteerDisplaySettings(); return;
            // unknown key → ignored
        }
    }

    // ===== Steer Wizard host glue (Phase 9). The real SteerWizardViewModel runs here;
    // these forward the browser's nav/edit/action and project its state to a WizardDto.
    private static void ExecCmd(System.Windows.Input.ICommand? c)
    {
        if (c?.CanExecute(null) == true) c.Execute(null);
    }

    // Set a property on the wizard's current step by name (generic — covers every
    // step's editable fields without a per-step switch). Converts to the target type. A number
    // is held to the rule of the setting the field goes to ([SettingOf], SettingRules) when it
    // is typed, as config.set is, and a field of no setting takes only a finite number (#1098).
    // Returns why a value was refused, for the operator; null when it was taken.
    internal static string? SetWizardProp(AgOpenWeb.Models.Configuration.ConfigurationStore store,
        AgOpenWeb.ViewModels.Wizards.SteerWizard.SteerWizardViewModel? w, string name, string val)
    {
        var step = w?.CurrentStep;
        var p = step?.GetType().GetProperty(name);
        if (step == null || p == null || !p.CanWrite) return null;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var t = System.Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
        object? conv = null;
        try
        {
            if (t == typeof(double)) { if (double.TryParse(val, System.Globalization.NumberStyles.Float, inv, out var d)) conv = d; }
            else if (t == typeof(int)) { if (TryParseRoundedInt(val, out var i)) conv = i; } // e.g. Ackermann, Kp (#112)
            else if (t == typeof(bool)) conv = val == "1" || val == "true";
            else if (t.IsEnum) { if (int.TryParse(val, out var e)) conv = System.Enum.ToObject(t, e); }
            else if (t == typeof(string)) conv = val;
        }
        catch { return null; }
        if (conv is double or int)
        {
            double number = System.Convert.ToDouble(conv, inv);
            var of = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<AgOpenWeb.Models.Configuration.SettingOfAttribute>(p);
            if (of?.Rule is { } rule)
            {
                if (AgOpenWeb.Models.Configuration.SettingRules.Why(rule, number, store.IsMetric) is { } why) return why;
            }
            else if (!double.IsFinite(number))
                return name + " must be a number";
        }
        if (conv != null) p.SetValue(step, conv);
        return null;
    }

    // Invoke a named command on the wizard's current step (e.g. "ZeroWas" → ZeroWasCommand).
    private static void InvokeWizardAction(
        AgOpenWeb.ViewModels.Wizards.SteerWizard.SteerWizardViewModel? w, string name)
    {
        var step = w?.CurrentStep;
        if (step?.GetType().GetProperty(name + "Command")?.GetValue(step)
            is System.Windows.Input.ICommand c && c.CanExecute(null)) c.Execute(null);
    }

    // Project the live wizard VM to a WizardDto. Editable values ride the existing
    // Config frame; this carries nav state, the status bar, and the calibration-step
    // live blob (read by reflection so missing fields default cleanly per step).
    private static AgOpenWeb.RemoteServer.WizardDto BuildWizardDto(
        AgOpenWeb.ViewModels.Wizards.SteerWizard.SteerWizardViewModel w)
    {
        var step = w.CurrentStep;
        object? s = step;
        string kind = step?.GetType().Name switch
        {
            "WelcomeStepViewModel" => "welcome",
            "VehicleTypeStepViewModel" => "vehicleType",
            "HardwareInstalledStepViewModel" => "hardware",
            "VehicleDimensionsStepViewModel" => "dimensions",
            "AntennaSetupStepViewModel" => "antenna",
            "HardwareConfigStepViewModel" => "hwconfig",
            "RollCalibrationStepViewModel" => "roll",
            "WasCalibrationStepViewModel" => "was",
            "AutoMotorCalibrationStepViewModel" => "motor",
            "MaxSteeringAngleStepViewModel" => "maxangle",
            "CpdCircleTestStepViewModel" => "cpd",
            "AckermannTestStepViewModel" => "ackermann",
            "SteeringGainsStepViewModel" => "gains",
            "SpeedAndSensorsStepViewModel" => "speed",
            "FinishStepViewModel" => "finish",
            _ => "unknown",
        };
        double GP(string n) { var p = s?.GetType().GetProperty(n); return p?.GetValue(s) is { } v ? System.Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture) : 0; }
        bool GPb(string n) { var p = s?.GetType().GetProperty(n); return p?.GetValue(s) is bool b && b; }
        string GPs(string n) { var p = s?.GetType().GetProperty(n); return p?.GetValue(s)?.ToString() ?? ""; }
        int GPi(string n) { var p = s?.GetType().GetProperty(n); return p?.GetValue(s) is { } v ? System.Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture) : 0; }
        var sb = w.StatusBar;
        string phaseResult = GPs("PhaseResult");
        bool testActive = GPb("IsRecording") || GPb("IsMeasuring") || GPb("IsPhaseA1");
        return new AgOpenWeb.RemoteServer.WizardDto(
            w.CurrentStepIndex, w.TotalSteps, kind, step?.Title ?? "", step?.Description ?? "",
            w.CanGoBack, w.CanGoNext, w.CanSkip, w.IsOnLastStep, step?.ValidationMessage ?? "",
            sb?.WasAngle ?? 0, sb?.RollAngle ?? 0, sb?.GpsStatus ?? "", sb?.SpeedKmh ?? 0, sb?.PwmOutput ?? 0, sb?.IsModuleConnected ?? false,
            GPi("HardwareLevel"),
            GP("LiveSteerAngle"), GP("LiveRoll"), GP("LiveSteerError"),
            GPs("PhaseDescription"), phaseResult.Length > 0 ? phaseResult : GPs("TestResult"),
            GP("Progress"), testActive,
            GPb("IsRtkFixed"), GPs("FixQualityLabel"), GP("Diameter"),
            GPs("RecordHint"), GPb("CanRecord"));
    }

    // Vehicle & Tool picker hub (Phase 9). Mirrors LoadVehicleToolDialogViewModel's
    // orchestration against IConfigurationService (the VM is dialog-scoped + Avalonia-
    // bound, so the web can't use it). Confirmations happen client-side. Args are
    // tab-separated; the leading field (where present) is the kind "vehicle"/"tool".
    // NTRIP profile CRUD for the remote Network IO editor. Mirrors the native
    // MainViewModel NTRIP commands but calls INtripProfileService directly (the VM's
    // commands also drive Avalonia chain-dialog state we don't want here). The browser
    // holds the editing buffer; save sends every field at once. Runs on the UI thread;
    // the async service calls are fire-and-forget (the read-frame re-sends on change).
    private static void ApplyNtripCommand(
        AgOpenWeb.Services.Interfaces.INtripProfileService svc,
        AgOpenWeb.Models.State.ApplicationState state, IUiDispatcher dispatcher,
        string cmd, string arg, AgOpenWeb.ViewModels.MainViewModel? vm = null, IGpsService? gps = null)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        switch (cmd)
        {
            case "ntrip.delete": // arg = id
                _ = svc.DeleteProfileAsync(arg);
                return;
            case "ntrip.setDefault": // arg = id
                _ = svc.SetDefaultProfileAsync(arg);
                return;
            case "ntrip.use": // arg = id: connect with that profile now
                if (vm != null) _ = vm.UseNtripProfileAsync(arg);
                return;
            case "ntrip.switch": // arg = main | fallback: the service the corrections come from
                if (vm != null && arg is "main" or "fallback")
                    _ = vm.SwitchNtripServiceAsync(arg == "main" ? AgOpenWeb.Services.Interfaces.NtripService.Main : AgOpenWeb.Services.Interfaces.NtripService.Fallback);
                return;
            case "ntrip.test": // arg = host \t port \t mount \t user \t pass \t id \t fallback (1 = the fallback's); a masked pass = the stored one
            {
                var t = arg.Split('\t');
                if (t.Length < 3) return;
                int.TryParse(t.ElementAtOrDefault(1), System.Globalization.NumberStyles.Integer, inv, out var tport);
                if (tport == 0) tport = 2101;
                if (t.Length > 4 && t[4] == AgOpenWeb.RemoteServer.Secrets.Mask)
                    t[4] = StoredPassword(svc.Profiles.FirstOrDefault(p => p.Id == t.ElementAtOrDefault(5)), t.ElementAtOrDefault(6) == "1", t[0], tport);
                state.Connections.NtripTestStatus = "Testing connection...";
                _ = TestNtripAndReportAsync(dispatcher, state, t[0], tport, t[2],
                    t.ElementAtOrDefault(3) ?? "", t.ElementAtOrDefault(4) ?? "");
                return;
            }
            case "ntrip.mountpoints": // arg = host \t port \t user \t pass \t id \t fallback (1 = the fallback's); a masked pass = the stored one
            {
                var t = arg.Split('\t');
                if (t.Length < 2 || string.IsNullOrWhiteSpace(t[0])) return;
                bool forFallback = t.ElementAtOrDefault(5) == "1";
                int.TryParse(t[1], System.Globalization.NumberStyles.Integer, inv, out var mport);
                if (mport == 0) mport = 2101;
                string pass = t.ElementAtOrDefault(3) ?? "";
                if (pass == AgOpenWeb.RemoteServer.Secrets.Mask)
                    pass = StoredPassword(svc.Profiles.FirstOrDefault(p => p.Id == t.ElementAtOrDefault(4)), forFallback, t[0], mport);
                _ = FetchMountpointsAsync(dispatcher, state, t[0], mport, t.ElementAtOrDefault(2) ?? "", pass,
                    forFallback ? "fallback" : "main", gps);
                return;
            }
            case "ntrip.mountpoints.clear": // the picker is closed: the list is not kept
                CancelMountpoints();
                state.Connections.NtripMountpoints = AgOpenWeb.Models.Ntrip.NtripMountpointList.None;
                return;
            case "ntrip.save": // id \t name \t host \t port \t mount \t user \t pass \t auto \t default \t assoc(csv) [\t fallback: present \t host \t port \t mount \t user \t pass \t auto \t after]
            {
                var f = arg.Split('\t');
                if (f.Length < 9) return;
                var id = f[0];
                // Reuse the existing file path on edit so a rename doesn't orphan a file
                // (matches the native editor, which copies FilePath from the selection).
                var existing = string.IsNullOrEmpty(id)
                    ? null
                    : svc.Profiles.FirstOrDefault(p => p.Id == id);
                int.TryParse(f[3], System.Globalization.NumberStyles.Integer, inv, out var port);
                if (port == 0) port = 2101;
                var assoc = (f.ElementAtOrDefault(9) ?? "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();
                var profile = new AgOpenWeb.Models.Ntrip.NtripProfile
                {
                    Name = f[1], CasterHost = f[2], CasterPort = port, MountPoint = f[4],
                    Username = f[5],
                    // The editor only has the mask for a stored password: keep that one.
                    Password = f[6] == AgOpenWeb.RemoteServer.Secrets.Mask ? existing?.Password ?? "" : f[6],
                    AutoConnectOnFieldLoad = f[7] == "1", IsDefault = f[8] == "1",
                    AssociatedFields = assoc,
                };
                // The fallback block comes after the associated fields; without it an edit keeps the profile's fallback.
                if (existing != null) { profile.Id = existing.Id; profile.FilePath = existing.FilePath; }
                profile.Fallback = AgOpenWeb.Services.NtripProfileFields.FallbackFrom(f, 10, existing?.Fallback, AgOpenWeb.RemoteServer.Secrets.Mask);
                // Copy the old caster settings before saving (the save may update the stored
                // profile in place), to tell whether the connected one changed.
                var before = existing == null ? null : new AgOpenWeb.Models.Ntrip.NtripProfile
                {
                    Name = existing.Name, CasterHost = existing.CasterHost, CasterPort = existing.CasterPort,
                    MountPoint = existing.MountPoint, Username = existing.Username, Password = existing.Password,
                    Fallback = existing.Fallback?.Clone(),   // a copy: the editor will change the fallback in place
                };
                // The first profile is the default one, so it has something to connect with.
                if (existing == null && !svc.Profiles.Any(p => p.IsDefault)) profile.IsDefault = true;
                _ = SaveNewProfileAsync();
                async Task SaveNewProfileAsync()
                {
                    await svc.SaveProfileAsync(profile);
                    // back on the host loop: the connect sets VM and State properties
                    if (existing == null && vm != null) dispatcher.Post(() => _ = vm.ConnectNewNtripProfileAsync(profile));
                }
                // Editing the profile we're connected with: reconnect with the new settings
                // now, not at the next field load / restart (#111).
                if (before != null && vm != null)
                    _ = vm.ReconnectNtripIfConnectedAsync(before, profile);
                return;
            }
        }
    }

    // Field Operations write-side. New Field uses the VM's create command directly
    // (name + current GPS); everything else drives the host-side Fields-and-Jobs VM
    // (EnsureRemoteStartWorkSession) which reuses MainViewModel's field/job orchestration.
    private static void ApplyFieldCommand(AgOpenWeb.ViewModels.MainViewModel vm, string cmd, string arg)
    {
        var a = arg.Split('\t');
        if (cmd == "field.new") // arg = field name
        {
            if (string.IsNullOrWhiteSpace(arg)) return;
            vm.NewFieldLatitude = vm.Latitude != 0 ? vm.Latitude : 40.7128;
            vm.NewFieldLongitude = vm.Longitude != 0 ? vm.Longitude : -74.0060;
            vm.NewFieldName = arg;
            ExecCmd(vm.ConfirmNewFieldDialogCommand);
            return;
        }
        if (cmd == "field.fromExisting") // src \t newName \t flags \t mapping \t headland \t lines
        {
            if (a.Length >= 6)
                vm.RemoteCreateFromExisting(a[0], a[1], a[2] == "1", a[3] == "1", a[4] == "1", a[5] == "1");
            return;
        }
        if (cmd == "field.fromIsoXml") { if (a.Length >= 2) vm.RemoteCreateFromIsoXml(a[0], a[1]); return; } // file \t newName
        if (cmd == "field.fromKml") { if (a.Length >= 2) vm.RemoteCreateFromKml(a[0], a[1]); return; }       // file \t newName
        var sw = vm.EnsureRemoteStartWorkSession();
        // The exact name first: on Linux two fields can differ only in capitals.
        sw.SelectedField = sw.Fields.FirstOrDefault(f => f.Name == a[0])
            ?? sw.Fields.FirstOrDefault(f => string.Equals(f.Name, a[0], System.StringComparison.OrdinalIgnoreCase));
        switch (cmd)
        {
            case "field.openOnly":
                ExecCmd(sw.OpenFieldOnlyCommand);
                return;
            case "field.startJob": // field \t workType \t notes \t taskName
                sw.NewJobWorkType = a.ElementAtOrDefault(1) ?? "";
                sw.NewJobNotes = a.ElementAtOrDefault(2) ?? "";
                sw.NewJobTaskName = a.ElementAtOrDefault(3) ?? "";
                ExecCmd(sw.StartNewJobCommand);
                return;
            case "field.resumeJob": // field \t taskName
            {
                var job = sw.JobsForSelectedField.FirstOrDefault(j => j.TaskName == a.ElementAtOrDefault(1));
                if (job != null) sw.ResumeJobCommand.Execute(job);
                return;
            }
            case "field.deleteField":
                if (sw.DeleteFieldCommand.CanExecute(null)) sw.DeleteFieldCommand.Execute(null);
                else if (sw.SelectedField != null) vm.ReportFailure("Close the field before deleting it");
                return;
            case "field.deleteJob": // field \t taskName
            {
                var job = sw.JobsForSelectedField.FirstOrDefault(j => j.TaskName == a.ElementAtOrDefault(1));
                if (job == null) return;
                if (sw.DeleteJobCommand.CanExecute(job)) sw.DeleteJobCommand.Execute(job);
                else vm.ReportFailure("Close the job before deleting it");
                return;
            }
        }
    }

    // File / Application Menu write-side. Reset (client-confirmed), hotkey edits, and bug-report
    // dump go straight to the services / ConfigStore (no native dialogs). Language rides the VM.
    private static void ApplyAppCommand(IServiceProvider services, AgOpenWeb.ViewModels.MainViewModel vm, string cmd, string arg,
        Func<string>? browsersSummary = null)
    {
        var configService = services.GetRequiredService<IConfigurationService>();
        var store = services.GetRequiredService<AgOpenWeb.Models.Configuration.ConfigurationStore>();
        switch (cmd)
        {
            case "app.resetSettings":
            {
                // Save between reset and reload (as the native command does) — LoadAppSettings
                // re-reads the file, so without it the old settings came straight back (#107).
                var settings = services.GetRequiredService<ISettingsService>();
                settings.ResetToDefaults();
                settings.Save();
                configService.LoadAppSettings();
                return;
            }
            case "app.setHotkey": // arg = Action:Key
            {
                var ci = arg.IndexOf(':');
                if (ci > 0 && System.Enum.TryParse<AgOpenWeb.Models.Configuration.HotkeyAction>(arg[..ci], out var act))
                {
                    var key = arg[(ci + 1)..];
                    if (store.Hotkeys.SetKeyForAction(act, key)) configService.SaveAppSettings();
                    else vm.ReportFailure($"{key} is already the key for {store.Hotkeys.BoundTo(key)}");
                }
                return;
            }
            case "app.resetHotkeys":
                store.Hotkeys.ResetToDefaults();
                configService.SaveAppSettings();
                return;
            case "app.bugReport": // arg = title \t description
            {
                var t = arg.Split('\t');
                var title = t.ElementAtOrDefault(0) ?? "";
                var desc = t.ElementAtOrDefault(1) ?? "";
                var state = services.GetRequiredService<AgOpenWeb.Models.State.ApplicationState>();
                state.BugReportStatus = "Creating bug report…";
                BugReportRemote.NewReport(null);
                var dir = System.IO.Path.Combine(
                    AgOpenWeb.Services.AppDataRoot.Documents, "BugReports");
                var slug = string.IsNullOrWhiteSpace(title) ? "untitled"
                    : new string(title.Trim().ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray());
                if (slug.Length > 60) slug = slug.Substring(0, 60);
                var notes = string.IsNullOrWhiteSpace(title) ? desc : "# " + title + "\n\n" + desc;
                // The state as it is now, read here on the host loop; the coverage save, field files
                // and compression run in the background, so a slow tablet keeps steering and
                // simulating while the report is written (1-4 s held the loop, GPS lost).
                AgOpenWeb.Services.DebugDumpService.DumpSnapshot snap;
                try
                {
                    snap = AgOpenWeb.Services.DebugDumpService.Capture(
                        services.GetRequiredService<ISettingsService>(), AgOpenWeb.Models.State.RuntimeStateCapture.From(state), store,
                        ntripRtcmReport: AgOpenWeb.Services.NtripRtcmReport.Build(
                            services.GetService<INtripClientService>(), services.GetService<IGpsService>()),
                        ntripSessionReport: AgOpenWeb.Services.NtripSupportReport.Build(
                            services.GetService<INtripClientService>(), services.GetService<IGpsService>()),
                        ntripSummary: AgOpenWeb.Services.NtripSupportReport.Summary(services.GetService<INtripClientService>()),
                        browsersSummary: browsersSummary?.Invoke(),
                        dataQualityReport: vm.DataQualityReport(),
                        controlLoop: services.GetService<AgOpenWeb.Services.Interfaces.ISteerMachineLoopService>());
                }
                catch (Exception ex) { state.BugReportStatus = "Error: " + ex.Message; return; }
                var job = ActiveJobForDump(services, state);
                var coverage = services.GetRequiredService<ICoverageMapService>();
                var ui = services.GetRequiredService<IUiDispatcher>();
                _ = Task.Run(() =>
                {
                    string status;
                    string? zip = null;
                    try
                    {
                        if (job is { } j)
                        {
                            try { coverage.SaveToFile(j.FieldDir, j.Task); }
                            catch { /* the dump still carries the last autosave */ }
                        }
                        string? device = null;
                        try { device = AgOpenWeb.Services.DeviceReport.Build(services.GetService<IDeviceInfoProvider>()); }
                        catch { /* the dump is written without it */ }
                        zip = AgOpenWeb.Services.DebugDumpService.WriteDump(snap,
                            additionalNotes: notes, outputDirectory: dir, filePrefix: "bugreport_" + slug,
                            activeJobTaskName: job?.Task, deviceInfo: device);
                        status = "Saved: " + zip;
                    }
                    catch (Exception ex) { status = "Error: " + ex.Message; }
                    ui.Post(() =>
                    {
                        state.BugReportStatus = status;
                        if (zip != null) BugReportRemote.NewReport(zip);
                    });
                });
                return;
            }
            case "app.bugReport.send": // arg = zip name \t GitHub user \t email \t title \t description
                BugReportRemote.Send(arg, services.GetRequiredService<ISettingsService>().Settings.Language ?? "");
                return;
        }
    }

    /// <summary>
    /// The open job's field folder and task name, whose coverage the dump saves first and
    /// carries (<see cref="AgOpenWeb.Services.DebugDumpService.WriteDump"/>); null with no job.
    /// </summary>
    private static (string FieldDir, string Task)? ActiveJobForDump(IServiceProvider services, AgOpenWeb.Models.State.ApplicationState state)
    {
        var task = services.GetRequiredService<IJobService>().ActiveJob?.TaskName;
        var fieldDir = state.Field.ActiveField?.DirectoryPath;
        if (string.IsNullOrWhiteSpace(task) || string.IsNullOrEmpty(fieldDir)) return null;
        return (fieldDir, task);
    }

    // A stored password goes only to the host it belongs to. The editor holds the mask, not the password, so
    // a host typed over the stored one gets no password rather than the stored one.
    private static string StoredPassword(AgOpenWeb.Models.Ntrip.NtripProfile? profile, bool fallback, string host, int port)
    {
        string? storedHost, stored;
        int storedPort;
        if (fallback)
        {
            if (profile?.Fallback is not { } f) return "";
            (storedHost, storedPort, stored) = (f.CasterHost, f.CasterPort, f.Password);
        }
        else
        {
            if (profile == null) return "";
            (storedHost, storedPort, stored) = (profile.CasterHost, profile.CasterPort, profile.Password);
        }
        return string.Equals(storedHost?.Trim(), host.Trim(), StringComparison.OrdinalIgnoreCase) && storedPort == port ? stored ?? "" : "";
    }

    // One request at a time is wanted: a new one, or closing the picker, stops the one still running. The
    // counter is not the state's, so a reset of the state cannot hand out a number twice.
    private static int _mountpointSeq;
    private static CancellationTokenSource? _mountpointsCts;

    private static void CancelMountpoints() => Interlocked.Exchange(ref _mountpointsCts, null)?.Cancel();

    // Asks a caster for its mount points off the UI thread and puts the answer in the state. The list is
    // nearest first when the receiver has a position.
    private static async Task FetchMountpointsAsync(
        IUiDispatcher dispatcher, AgOpenWeb.Models.State.ApplicationState state,
        string host, int port, string user, string pass, string which, IGpsService? gps)
    {
        CancelMountpoints();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        _mountpointsCts = cts;
        int seq = Interlocked.Increment(ref _mountpointSeq);
        state.Connections.NtripMountpoints = new AgOpenWeb.Models.Ntrip.NtripMountpointList(seq, which, "loading", []);

        var position = gps?.CurrentData is { FixQuality: > 0 } data
            && (data.CurrentPosition.Latitude != 0 || data.CurrentPosition.Longitude != 0)
            ? (data.CurrentPosition.Latitude, data.CurrentPosition.Longitude)
            : ((double Latitude, double Longitude)?)null;
        AgOpenWeb.Services.SourcetableResult result;
        try
        {
            result = await AgOpenWeb.Services.NtripSourcetable.FetchAsync(host, port, user, pass, position,
                new AgOpenWeb.Services.NtripTimeouts(), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;   // replaced by a newer request, or the picker was closed: nobody waits for this one
        }
        catch (Exception ex)
        {
            result = new AgOpenWeb.Services.SourcetableResult([], ex.Message);
        }
        finally
        {
            Interlocked.CompareExchange(ref _mountpointsCts, null, cts);   // before it is disposed: CancelMountpoints must not reach a disposed one
        }
        dispatcher.Post(() =>
        {
            if (state.Connections.NtripMountpoints.Seq != seq) return;
            string status = result.Error != null ? "error:" + result.Error : result.Partial ? "partial" : "";
            state.Connections.NtripMountpoints = new AgOpenWeb.Models.Ntrip.NtripMountpointList(
                seq, which, status, result.Error == null ? result.Mountpoints : []);
        });
    }

    private static async Task TestNtripAndReportAsync(
        IUiDispatcher dispatcher, AgOpenWeb.Models.State.ApplicationState state,
        string host, int port, string mount, string user, string pass)
    {
        var result = await AgOpenWeb.Services.NtripConnectionTester.TestAsync(host, port, mount, user, pass);
        // Marshal the status write through the registered dispatcher (Avalonia UI
        // thread when windowed, the host loop when headless) — not a hardcoded
        // Dispatcher.UIThread, which does not exist in the headless host.
        dispatcher.Post(() => state.Connections.NtripTestStatus = result);
    }
}
