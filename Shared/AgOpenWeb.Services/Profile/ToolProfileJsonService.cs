// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Storage;

namespace AgOpenWeb.Services.Profile;

/// <summary>
/// v2 tool profile serializer. Persists what the Tool configuration panel edits: the
/// Tool config + Sections array, the Machine tab, the U-Turn tab and the Tram tab.
/// The other config groups (Vehicle, Guidance, General) live in the parallel vehicle
/// profile (<see cref="VehicleProfileJsonService"/>); see issue #346 /
/// Plans/VEHICLE_TOOL_SPLIT_PLAN.md.
/// </summary>
public static class ToolProfileJsonService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static bool Exists(string toolsDirectory, string profileName)
        => File.Exists(GetJsonPath(toolsDirectory, profileName));

    public static void Save(string toolsDirectory, string profileName, ConfigurationStore store)
    {
        if (!Directory.Exists(toolsDirectory))
            Directory.CreateDirectory(toolsDirectory);

        // A profile from a newer build is left as it is: this build would drop what it doesn't read.
        var path = GetJsonPath(toolsDirectory, profileName);
        if (HitchMigration.IsNewerFormat(path)) return;

        // Atomic write + .bak last-known-good (see AtomicJsonFile).
        AtomicJsonFile.WriteJson(path, ToDto(store), Options);
    }

    public static bool Load(string toolsDirectory, string profileName, ConfigurationStore store)
        => Load(toolsDirectory, profileName, store, out _, out _);

    /// <summary>
    /// Load, transparently recovering from the <c>.bak</c> last-known-good copy
    /// if the primary file is damaged. <paramref name="outcome"/> reports how
    /// the file resolved so callers can surface a recovery prompt.
    /// </summary>
    public static bool Load(
        string toolsDirectory,
        string profileName,
        ConfigurationStore store,
        out LoadOutcome outcome,
        out DateTime? backupTimestamp,
        bool quarantineOnFailure = true)
    {
        var path = GetJsonPath(toolsDirectory, profileName);
        var result = AtomicJsonFile.Read<ToolProfileDto>(path, Options, quarantineOnFailure: quarantineOnFailure);
        outcome = result.Outcome;
        backupTimestamp = result.BackupTimestamp;

        if (!result.Loaded || result.Value is null)
            return false;

        ApplyDtoToStore(result.Value, profileName, path, store);
        return true;
    }

    /// <summary>
    /// Read-only corruption probe — no store mutation, no quarantine.
    /// </summary>
    public static ProfileFileProbe Probe(string toolsDirectory, string profileName)
    {
        var path = GetJsonPath(toolsDirectory, profileName);
        var label = $"tool '{profileName}'";

        if (!File.Exists(path) && !File.Exists(path + AtomicJsonFile.BackupSuffix))
            return new ProfileFileProbe { Kind = ProfileKind.Tool, Label = label, Outcome = LoadOutcome.Missing };

        var result = AtomicJsonFile.Read<ToolProfileDto>(path, Options, quarantineOnFailure: false);
        return new ProfileFileProbe
        {
            Kind = ProfileKind.Tool,
            Label = label,
            Outcome = result.Outcome,
            BackupTimestamp = result.BackupTimestamp,
        };
    }

    private static string GetJsonPath(string toolsDirectory, string profileName)
        => Path.Combine(toolsDirectory, $"{profileName}.json");

    // ── Store → DTO ────────────────────────────────────────────────────

    internal static ToolProfileDto ToDto(ConfigurationStore store)
    {
        // Section widths (cm) are the runtime source of truth; persist live
        // widths sized to the actual section count and derive Positions for
        // backward-compat readers (#section-width-persistence).
        int numSections = Math.Max(1, store.NumSections);
        var sectionWidths = new double[numSections];
        for (int i = 0; i < numSections; i++)
            sectionWidths[i] = store.Tool.GetSectionWidth(i);

        double totalMeters = 0;
        for (int i = 0; i < numSections; i++)
            totalMeters += sectionWidths[i] / 100.0;
        var sectionPositions = new double[numSections + 1];
        sectionPositions[0] = -totalMeters / 2.0 + store.Tool.Offset;
        for (int i = 0; i < numSections; i++)
            sectionPositions[i + 1] = sectionPositions[i] + sectionWidths[i] / 100.0;

        return new ToolProfileDto
        {
            FormatVersion = HitchMigration.CurrentFormatVersion,
            Tool = new ToolDto
            {
                Width = store.Tool.Width,
                Overlap = store.Tool.Overlap,
                Offset = store.Tool.Offset,
                // Format 2's axle → working point, with this vehicle: an older build reads it.
                HitchLength = Models.Tool.RigGeometry.AxleToWorkingPoint(store.Vehicle, store.Tool),
                WorkingPointFromHitch = store.Tool.WorkingPointFromHitch,
                Length = store.Tool.Length,
                TrailingHitchLength = store.Tool.TrailingHitchLength,
                TankTrailingHitchLength = store.Tool.TankTrailingHitchLength,
                TrailingToolToPivotLength = store.Tool.TrailingToolToPivotLength,
                ContinuousDraftEnabled = false, // arming is an operator action, never a saved preset
                SimulatorCalibration = store.Tool.SimulatorCalibration,
                CurveCompensation = store.Tool.CurveCompensation,
                PassiveAggressiveness = store.Tool.PassiveAggressiveness,
                AllowPandaTilt = store.Tool.AllowPandaTilt,
                ImplementGpsAntennaForeAft = store.Tool.ImplementGpsAntennaForeAft,
                ImplementGpsAntennaRight = store.Tool.ImplementGpsAntennaRight,
                ImplementGpsAntennaHeight = store.Tool.ImplementGpsAntennaHeight,
                DraftMaximumOffsetMeters = store.Tool.DraftMaximumOffsetMeters,
                HitchType = store.Tool.HitchType,
                IsToolTrailing = store.Tool.IsToolTrailing,
                IsToolTBT = store.Tool.IsToolTBT,
                IsToolRearFixed = store.Tool.IsToolRearFixed,
                IsToolFrontFixed = store.Tool.IsToolFrontFixed,
                MinCoverage = store.Tool.MinCoverage,
                IsMultiColoredSections = store.Tool.IsMultiColoredSections,
                SingleCoverageColor = store.Tool.SingleCoverageColor,
                IsSectionsNotZones = store.Tool.IsSectionsNotZones,
                IsSectionOffWhenOut = store.Tool.IsSectionOffWhenOut,
                IsHeadlandSectionControl = store.Tool.IsHeadlandSectionControl,
                LookAheadOn = store.Tool.LookAheadOnSetting,
                LookAheadOff = store.Tool.LookAheadOffSetting,
                TurnOffDelay = store.Tool.TurnOffDelay,
                DefaultSectionWidth = store.Tool.DefaultSectionWidth,
                SlowSpeedCutoff = store.Tool.SlowSpeedCutoff,
                CoverageMargin = store.Tool.CoverageMargin,
                Zones = store.Tool.Zones,
                ZoneRanges = (int[])store.Tool.ZoneRanges.Clone(),
                IsWorkSwitchEnabled = store.Tool.IsWorkSwitchEnabled,
                IsWorkSwitchActiveLow = store.Tool.IsWorkSwitchActiveLow,
                IsWorkSwitchManualSections = store.Tool.IsWorkSwitchManualSections,
                IsSteerSwitchEnabled = store.Tool.IsSteerSwitchEnabled,
                IsSteerSwitchManualSections = store.Tool.IsSteerSwitchManualSections,
                SectionColors = (uint[])store.Tool.SectionColors.Clone(),
            },
            Sections = new SectionsDto
            {
                Count = numSections,
                Positions = sectionPositions,
                Widths = sectionWidths,
            },
            Machine = new MachineDto
            {
                HydraulicLiftEnabled = store.Machine.HydraulicLiftEnabled,
                RaiseTime = store.Machine.RaiseTime,
                LowerTime = store.Machine.LowerTime,
                LookAhead = store.Machine.LookAhead,
                InvertRelay = store.Machine.InvertRelay,
                User1Value = store.Machine.User1Value,
                User2Value = store.Machine.User2Value,
                User3Value = store.Machine.User3Value,
                User4Value = store.Machine.User4Value,
                PinAssignments = store.Machine.PinAssignments.Select(f => (int)f).ToArray(),
            },
            YouTurn = new YouTurnDto
            {
                TurnRadius = store.Guidance.UTurnRadius,
                ExtensionLength = store.Guidance.UTurnExtension,
                DistanceFromBoundary = store.Guidance.UTurnDistanceFromBoundary,
                Style = store.Guidance.UTurnStyle,
                Smoothing = store.Guidance.UTurnSmoothing,
                MaxTurnLength = store.Guidance.MaxTurnLength,
            },
            Tram = new TramDto
            {
                Width = store.Tram.TramWidth,
                Passes = store.Guidance.TramPasses,
                Display = store.Guidance.TramDisplay,
                Line = store.Guidance.TramLine,
                OuterInverted = store.Tram.IsOuterInverted,
            },
        };
    }

    // ── DTO → Store ────────────────────────────────────────────────────

    internal static void ApplyDtoToStore(ToolProfileDto dto, string profileName, string filePath, ConfigurationStore store)
    {
        // Tool config — defaults match ToolConfig in-memory initializers so a
        // partial file (older v2 profile, missing field) yields the same
        // behavior as an unmodified store.
        store.Tool.Width = dto.Tool?.Width ?? 6.0;
        store.Tool.Overlap = dto.Tool?.Overlap ?? 0.0;
        store.Tool.Offset = dto.Tool?.Offset ?? 0.0;
        store.Tool.Length = dto.Tool?.Length ?? 0.0;
        // Legacy AOG sign convention used negative TrailingHitchLength; canonicalize.
        store.Tool.TrailingHitchLength = Math.Abs(dto.Tool?.TrailingHitchLength ?? 2.5);
        store.Tool.TankTrailingHitchLength = dto.Tool?.TankTrailingHitchLength ?? 3.0;
        store.Tool.TrailingToolToPivotLength = dto.Tool?.TrailingToolToPivotLength ?? 0.0;
        store.Tool.ContinuousDraftEnabled = false;
        store.Simulator.Preview = null;
        store.Tool.SimulatorCalibration = dto.Tool?.SimulatorCalibration;
        store.Tool.CurveCompensation = dto.Tool?.CurveCompensation ?? false;
        store.Tool.PassiveAggressiveness = dto.Tool?.PassiveAggressiveness ?? 100;
        store.Tool.AllowPandaTilt = dto.Tool?.AllowPandaTilt ?? false;
        store.Tool.ImplementGpsAntennaForeAft = dto.Tool?.ImplementGpsAntennaForeAft ?? 0.0;
        store.Tool.ImplementGpsAntennaRight = dto.Tool?.ImplementGpsAntennaRight ?? 0.0;
        store.Tool.ImplementGpsAntennaHeight = dto.Tool?.ImplementGpsAntennaHeight ?? 0.0;
        store.Tool.DraftMaximumOffsetMeters = dto.Tool?.DraftMaximumOffsetMeters ?? 1.0;
        store.Tool.HitchType = dto.Tool?.HitchType ?? 0;
        store.Tool.IsToolTrailing = dto.Tool?.IsToolTrailing ?? false;
        store.Tool.IsToolTBT = dto.Tool?.IsToolTBT ?? false;
        store.Tool.IsToolRearFixed = dto.Tool?.IsToolRearFixed ?? true;
        store.Tool.IsToolFrontFixed = dto.Tool?.IsToolFrontFixed ?? false;
        // The working point from the tractor's hitch (format 3); a format-2 tool's axle → working
        // point is converted against the vehicle loaded with it (HitchMigration), after the type.
        if (dto.FormatVersion >= 3 && dto.Tool?.WorkingPointFromHitch is double fromHitch)
            store.Tool.WorkingPointFromHitch = fromHitch;
        else
            store.ProfileMigrationNote = $"Tool '{profileName}': " + HitchMigration.FromAxleToWorkingPoint(store, dto.Tool?.HitchLength ?? 1.8);
        store.Tool.LookAheadOnSetting = dto.Tool?.LookAheadOn ?? Models.Configuration.ToolConfig.DefaultLookAheadOn;
        store.Tool.LookAheadOffSetting = dto.Tool?.LookAheadOff ?? Models.Configuration.ToolConfig.DefaultLookAheadOff;
        store.Tool.TurnOffDelay = dto.Tool?.TurnOffDelay ?? 0.0;
        store.Tool.MinCoverage = dto.Tool?.MinCoverage ?? 100;
        store.Tool.IsMultiColoredSections = dto.Tool?.IsMultiColoredSections ?? false;
        // Single-color coverage: default matches the in-memory ToolConfig
        // initializer (pale green) so a missing field in older v2 files
        // round-trips identically to an unmodified store.
        store.Tool.SingleCoverageColor = dto.Tool?.SingleCoverageColor ?? 0x98FB98u;
        store.Tool.IsSectionsNotZones = dto.Tool?.IsSectionsNotZones ?? true;
        store.Tool.IsSectionOffWhenOut = dto.Tool?.IsSectionOffWhenOut ?? true;
        store.Tool.IsHeadlandSectionControl = dto.Tool?.IsHeadlandSectionControl ?? true;
        store.Tool.DefaultSectionWidth = dto.Tool?.DefaultSectionWidth ?? 100.0;
        store.Tool.SlowSpeedCutoff = dto.Tool?.SlowSpeedCutoff ?? 0.5;
        store.Tool.CoverageMargin = dto.Tool?.CoverageMargin ?? 5.0;
        store.Tool.Zones = dto.Tool?.Zones ?? 2;
        if (dto.Tool?.ZoneRanges != null && dto.Tool.ZoneRanges.Length == 9)
            store.Tool.ZoneRanges = (int[])dto.Tool.ZoneRanges.Clone();
        store.Tool.IsWorkSwitchEnabled = dto.Tool?.IsWorkSwitchEnabled ?? false;
        store.Tool.IsWorkSwitchActiveLow = dto.Tool?.IsWorkSwitchActiveLow ?? false;
        store.Tool.IsWorkSwitchManualSections = dto.Tool?.IsWorkSwitchManualSections ?? false;
        store.Tool.IsSteerSwitchEnabled = dto.Tool?.IsSteerSwitchEnabled ?? false;
        store.Tool.IsSteerSwitchManualSections = dto.Tool?.IsSteerSwitchManualSections ?? false;
        // Overlay saved colors onto the full MaxSections-length array so older
        // 16-color profiles keep palette defaults for sections 17–64.
        if (dto.Tool?.SectionColors != null && dto.Tool.SectionColors.Length > 0)
        {
            var colors = (uint[])store.Tool.SectionColors.Clone();
            Array.Copy(dto.Tool.SectionColors, colors,
                Math.Min(dto.Tool.SectionColors.Length, colors.Length));
            store.Tool.SectionColors = colors;
        }

        // Section count first so width derivation knows how many to populate.
        store.NumSections = dto.Sections?.Count ?? 1;
        var sectionPositions = new double[Models.Configuration.ToolConfig.MaxSections + 1];
        if (dto.Sections?.Positions != null)
            Array.Copy(dto.Sections.Positions, sectionPositions,
                Math.Min(dto.Sections.Positions.Length, sectionPositions.Length));
        store.SectionPositions = sectionPositions;

        int restoredNum = Math.Max(1, store.NumSections);
        if (dto.Sections?.Widths != null && dto.Sections.Widths.Length >= restoredNum)
        {
            for (int i = 0; i < restoredNum; i++)
                store.Tool.SetSectionWidth(i, dto.Sections.Widths[i]);
        }
        else if (dto.Sections?.Positions != null && dto.Sections.Positions.Length >= restoredNum + 1)
        {
            for (int i = 0; i < restoredNum; i++)
            {
                double widthM = dto.Sections.Positions[i + 1] - dto.Sections.Positions[i];
                if (widthM > 0)
                    store.Tool.SetSectionWidth(i, widthM * 100.0);
            }
        }

        // Machine module (the Machine tab of the tool configuration): hydraulic lift,
        // user values and relay pin functions. A file without the section gets the
        // MachineConfig defaults, not whatever the previous tool left in the store.
        var mach = dto.Machine;
        var dm = new MachineConfig();
        store.Machine.HydraulicLiftEnabled = mach?.HydraulicLiftEnabled ?? dm.HydraulicLiftEnabled;
        store.Machine.RaiseTime = mach?.RaiseTime ?? dm.RaiseTime;
        store.Machine.LowerTime = mach?.LowerTime ?? dm.LowerTime;
        store.Machine.LookAhead = mach?.LookAhead ?? dm.LookAhead;
        store.Machine.InvertRelay = mach?.InvertRelay ?? dm.InvertRelay;
        store.Machine.User1Value = mach?.User1Value ?? dm.User1Value;
        store.Machine.User2Value = mach?.User2Value ?? dm.User2Value;
        store.Machine.User3Value = mach?.User3Value ?? dm.User3Value;
        store.Machine.User4Value = mach?.User4Value ?? dm.User4Value;
        var pins = dm.PinAssignments;   // defaults; saved values overlay them
        if (mach?.PinAssignments != null)
            for (int i = 0; i < Math.Min(mach.PinAssignments.Length, pins.Length); i++)
                pins[i] = Enum.IsDefined(typeof(PinFunction), mach.PinAssignments[i])
                    ? (PinFunction)mach.PinAssignments[i] : PinFunction.None;
        store.Machine.PinAssignments = pins;

        // U-Turn and Tram tabs of the tool configuration (#330): the turn a rig can make
        // and its tram spacing follow the implement, not the tractor. As with Machine, a
        // file without the section gets the defaults, not the previous tool's values.
        var dg = new GuidanceConfig();
        store.Guidance.UTurnRadius = VehicleToolLimits.Hold("uturn.radius", dto.YouTurn?.TurnRadius ?? dg.UTurnRadius, dg.UTurnRadius);
        store.Guidance.UTurnExtension = VehicleToolLimits.Hold("uturn.extension", dto.YouTurn?.ExtensionLength ?? dg.UTurnExtension, dg.UTurnExtension);
        store.Guidance.UTurnDistanceFromBoundary = dto.YouTurn?.DistanceFromBoundary ?? dg.UTurnDistanceFromBoundary;
        store.Guidance.UTurnStyle = dto.YouTurn?.Style ?? dg.UTurnStyle;
        store.Guidance.UTurnSmoothing = dto.YouTurn?.Smoothing ?? dg.UTurnSmoothing;
        store.Guidance.MaxTurnLength = VehicleToolLimits.Hold("uturn.maxTurnLength", dto.YouTurn?.MaxTurnLength ?? dg.MaxTurnLength, dg.MaxTurnLength);

        store.Tram.TramWidth = dto.Tram?.Width ?? new TramConfig().TramWidth;
        store.Guidance.TramPasses = dto.Tram?.Passes ?? dg.TramPasses;
        store.Guidance.TramDisplay = dto.Tram?.Display ?? dg.TramDisplay;
        store.Guidance.TramLine = dto.Tram?.Line ?? dg.TramLine;
        store.Tram.IsOuterInverted = dto.Tram?.OuterInverted ?? false;

        // Profile metadata
        store.ActiveToolProfileName = profileName;
        store.ActiveToolProfilePath = filePath;
    }

    // ── DTOs ───────────────────────────────────────────────────────────

    internal class ToolProfileDto
    {
        public int FormatVersion { get; set; }
        public ToolDto? Tool { get; set; }
        public SectionsDto? Sections { get; set; }
        public MachineDto? Machine { get; set; }
        public YouTurnDto? YouTurn { get; set; }
        public TramDto? Tram { get; set; }
    }

    internal class ToolDto
    {
        public double Width { get; set; }
        public double Overlap { get; set; }
        public double Offset { get; set; }
        /// <summary>Format 2: rear axle → working point. Format 3 still writes it (with the vehicle it
        /// was saved with) for older builds; it reads <see cref="WorkingPointFromHitch"/>.</summary>
        public double HitchLength { get; set; }
        /// <summary>Format 3: the working point from the tractor's hitch, away from the tractor.</summary>
        public double? WorkingPointFromHitch { get; set; }
        public double Length { get; set; }
        public double TrailingHitchLength { get; set; }
        public double TankTrailingHitchLength { get; set; }
        public double TrailingToolToPivotLength { get; set; }
        public bool? ContinuousDraftEnabled { get; set; }
        public ToolConfig.Calibration? SimulatorCalibration { get; set; }
        public bool? CurveCompensation { get; set; }
        public int? PassiveAggressiveness { get; set; }
        public bool? AllowPandaTilt { get; set; }
        public double? ImplementGpsAntennaForeAft { get; set; }
        public double? ImplementGpsAntennaRight { get; set; }
        public double? ImplementGpsAntennaHeight { get; set; }
        public double? DraftMaximumOffsetMeters { get; set; }
        public int HitchType { get; set; }
        public bool IsToolTrailing { get; set; }
        public bool IsToolTBT { get; set; }
        public bool IsToolRearFixed { get; set; }
        public bool IsToolFrontFixed { get; set; }
        public int MinCoverage { get; set; }
        public bool IsMultiColoredSections { get; set; }
        public uint? SingleCoverageColor { get; set; }
        public bool IsSectionsNotZones { get; set; }
        public bool IsSectionOffWhenOut { get; set; }
        public bool IsHeadlandSectionControl { get; set; }
        public double LookAheadOn { get; set; }
        public double LookAheadOff { get; set; }
        public double TurnOffDelay { get; set; }
        public double? DefaultSectionWidth { get; set; }
        public double? SlowSpeedCutoff { get; set; }
        public double? CoverageMargin { get; set; }
        public int? Zones { get; set; }
        public int[]? ZoneRanges { get; set; }
        public bool? IsWorkSwitchEnabled { get; set; }
        public bool? IsWorkSwitchActiveLow { get; set; }
        public bool? IsWorkSwitchManualSections { get; set; }
        public bool? IsSteerSwitchEnabled { get; set; }
        public bool? IsSteerSwitchManualSections { get; set; }
        public uint[]? SectionColors { get; set; }
    }

    internal class SectionsDto
    {
        public int Count { get; set; }
        public double[] Positions { get; set; } = Array.Empty<double>();
        public double[]? Widths { get; set; }
    }

    internal class YouTurnDto
    {
        public double? TurnRadius { get; set; }
        public double? ExtensionLength { get; set; }
        public double? DistanceFromBoundary { get; set; }
        public int? Style { get; set; }
        public int? Smoothing { get; set; }
        public double? MaxTurnLength { get; set; }
    }

    internal class TramDto
    {
        public double? Width { get; set; }
        public int? Passes { get; set; }
        public bool? Display { get; set; }
        public int? Line { get; set; }
        public bool? OuterInverted { get; set; } // AgOpenGPS setTool_isTramOuterInverted (#451)
    }

    internal class MachineDto
    {
        public bool? HydraulicLiftEnabled { get; set; }
        public int? RaiseTime { get; set; }
        public int? LowerTime { get; set; }
        public double? LookAhead { get; set; }
        public bool? InvertRelay { get; set; }
        public int? User1Value { get; set; }
        public int? User2Value { get; set; }
        public int? User3Value { get; set; }
        public int? User4Value { get; set; }
        /// <summary>One <see cref="PinFunction"/> value per relay pin.</summary>
        public int[]? PinAssignments { get; set; }
    }
}
