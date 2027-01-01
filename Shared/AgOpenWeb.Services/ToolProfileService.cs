// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Profile;

namespace AgOpenWeb.Services;

/// <summary>
/// Manages tool profiles (Tools/&lt;name&gt;.json). Counterpart to
/// <see cref="VehicleProfileService"/>; together they implement the
/// AgOpenGPS 6.8.2-style vehicle/tool split (#346).
/// </summary>
public class ToolProfileService : IToolProfileService
{
    private readonly ILogger<ToolProfileService> _logger;

    public string ToolsDirectory { get; }

    public ToolProfileService(ILogger<ToolProfileService> logger)
        : this(logger, DefaultToolsDirectory())
    {
    }

    /// <summary>Test seam: redirect ToolsDirectory without env vars.</summary>
    protected ToolProfileService(ILogger<ToolProfileService> logger, string toolsDirectory)
    {
        _logger = logger;
        ToolsDirectory = toolsDirectory;

        if (!Directory.Exists(ToolsDirectory))
            Directory.CreateDirectory(ToolsDirectory);
    }

    private static string DefaultToolsDirectory()
        => Path.Combine(AppDataRoot.Documents, "Tools");

    public List<string> GetAvailableProfiles()
    {
        if (!Directory.Exists(ToolsDirectory))
            return new List<string>();

        return Directory.GetFiles(ToolsDirectory, "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n)
            .ToList();
    }

    public bool Load(string profileName, ConfigurationStore store)
    {
        try
        {
            return ToolProfileJsonService.Load(ToolsDirectory, profileName, store);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading tool profile '{ProfileName}'", profileName);
            return false;
        }
    }

    public void Save(string profileName, ConfigurationStore store)
    {
        ToolProfileJsonService.Save(ToolsDirectory, profileName, store);
    }

    public bool Rename(string oldName, string newName)
    {
        if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName))
            return false;

        var oldPath = Path.Combine(ToolsDirectory, $"{oldName}.json");
        var newPath = Path.Combine(ToolsDirectory, $"{newName}.json");
        if (!File.Exists(oldPath))
            return false;

        bool caseOnly = string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase)
                      && !string.Equals(oldName, newName, StringComparison.Ordinal);
        if (!caseOnly && File.Exists(newPath) &&
            !string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
            return false;

        File.Move(oldPath, newPath, overwrite: caseOnly);
        return true;
    }

    public bool Delete(string profileName)
    {
        if (string.IsNullOrEmpty(profileName))
            return false;
        var path = Path.Combine(ToolsDirectory, $"{profileName}.json");
        if (!File.Exists(path))
            return false;
        File.Delete(path);
        return true;
    }

    public void CreateDefaultProfile(string profileName, ConfigurationStore store)
    {
        // Tool tabs: every setting from a new ToolConfig, or the default tool keeps the last tool's (#1210).
        var dt = new ToolConfig();
        store.Tool.Width = dt.Width;
        store.Tool.Overlap = dt.Overlap;
        store.Tool.Offset = dt.Offset;
        store.Tool.WorkingPointFromHitch = dt.WorkingPointFromHitch;
        store.Tool.Length = dt.Length;
        store.Tool.TrailingHitchLength = dt.TrailingHitchLength;
        store.Tool.TankTrailingHitchLength = dt.TankTrailingHitchLength;
        store.Tool.TrailingToolToPivotLength = dt.TrailingToolToPivotLength;
        store.Tool.HitchType = dt.HitchType;
        store.Tool.IsToolTrailing = dt.IsToolTrailing;
        store.Tool.IsToolTBT = dt.IsToolTBT;
        store.Tool.IsToolRearFixed = dt.IsToolRearFixed;
        store.Tool.IsToolFrontFixed = dt.IsToolFrontFixed;
        store.Tool.LookAheadOnSetting = dt.LookAheadOnSetting;
        store.Tool.LookAheadOffSetting = dt.LookAheadOffSetting;
        store.Tool.TurnOffDelay = dt.TurnOffDelay;
        store.Tool.MinCoverage = dt.MinCoverage;
        store.Tool.IsMultiColoredSections = dt.IsMultiColoredSections;
        store.Tool.SectionColors = dt.SectionColors;
        store.Tool.SingleCoverageColor = dt.SingleCoverageColor;
        store.Tool.IsSectionOffWhenOut = dt.IsSectionOffWhenOut;
        store.Tool.IsHeadlandSectionControl = dt.IsHeadlandSectionControl;
        store.Tool.SlowSpeedCutoff = dt.SlowSpeedCutoff;
        store.Tool.CoverageMargin = dt.CoverageMargin;
        store.Tool.IsSectionsNotZones = dt.IsSectionsNotZones;
        store.Tool.DefaultSectionWidth = dt.DefaultSectionWidth;
        store.Tool.SectionWidths = dt.SectionWidths;
        store.Tool.Zones = dt.Zones;
        store.Tool.ZoneRanges = dt.ZoneRanges;
        store.Tool.IsWorkSwitchEnabled = dt.IsWorkSwitchEnabled;
        store.Tool.IsWorkSwitchActiveLow = dt.IsWorkSwitchActiveLow;
        store.Tool.IsWorkSwitchManualSections = dt.IsWorkSwitchManualSections;
        store.Tool.IsSteerSwitchEnabled = dt.IsSteerSwitchEnabled;
        store.Tool.IsSteerSwitchManualSections = dt.IsSteerSwitchManualSections;
        store.NumSections = 1;
        var sectionPositions = new double[17];
        sectionPositions[0] = -3.0;
        sectionPositions[1] = 3.0;
        store.SectionPositions = sectionPositions;

        // Machine tab: a new tool starts from the module defaults.
        var dm = new MachineConfig();
        store.Machine.HydraulicLiftEnabled = dm.HydraulicLiftEnabled;
        store.Machine.RaiseTime = dm.RaiseTime;
        store.Machine.LowerTime = dm.LowerTime;
        store.Machine.LookAhead = dm.LookAhead;
        store.Machine.InvertRelay = dm.InvertRelay;
        store.Machine.User1Value = dm.User1Value;
        store.Machine.User2Value = dm.User2Value;
        store.Machine.User3Value = dm.User3Value;
        store.Machine.User4Value = dm.User4Value;
        store.Machine.ResetPinAssignments();

        // U-Turn and Tram tabs: likewise from the defaults.
        var dg = new GuidanceConfig();
        store.Guidance.UTurnRadius = dg.UTurnRadius;
        store.Guidance.UTurnExtension = dg.UTurnExtension;
        store.Guidance.UTurnDistanceFromBoundary = dg.UTurnDistanceFromBoundary;
        store.Guidance.UTurnStyle = dg.UTurnStyle; // Sagitta (Twol parity; no Dubins loop)
        store.Guidance.UTurnSmoothing = dg.UTurnSmoothing;
        store.Guidance.MaxTurnLength = dg.MaxTurnLength;
        store.Tram.TramWidth = new TramConfig().TramWidth;
        store.Guidance.TramPasses = dg.TramPasses;
        store.Guidance.TramDisplay = dg.TramDisplay;
        store.Guidance.TramLine = dg.TramLine;
        store.Tram.IsOuterInverted = false;

        store.ActiveToolProfileName = profileName;
        store.ActiveToolProfilePath = Path.Combine(ToolsDirectory, $"{profileName}.json");

        Save(profileName, store);
    }
}
