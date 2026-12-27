// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;
using AgOpenWeb.Models;

namespace AgOpenWeb.Services.Isobus;

/// <summary>Tool dimensions carried in the AOG-TaskController PGN 221 announcement.</summary>
public sealed record IsobusImplementAnnouncement(string Name, int Sections, double? WidthMeters)
{
    public string ProfileBaseName
    {
        get
        {
            var invalid = System.IO.Path.GetInvalidFileNameChars();
            var name = new string(Name.Where(c => !invalid.Contains(c) && !char.IsControl(c)).Take(64).ToArray()).Trim(' ', '.');
            return name.Length == 0 ? "ISOBUS" : name;
        }
    }

    public bool HasSavedProfile(string directory, IEnumerable<string> names)
    {
        var pattern = new Regex(@"\A" + Regex.Escape(ProfileBaseName) + @"(?: \([0-9]+\))?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (var name in names.Where(candidate => pattern.IsMatch(candidate)))
        {
            var saved = new AgOpenWeb.Models.Configuration.ConfigurationStore();
            if (!Profile.ToolProfileJsonService.Load(directory, name, saved, out _, out _, quarantineOnFailure: false))
                continue;
            if (saved.NumSections == Sections &&
                (!WidthMeters.HasValue || Math.Abs(saved.ActualToolWidth - WidthMeters.Value) <= 0.02))
                return true;
        }
        return false;
    }

    public static IsobusImplementAnnouncement? Parse(string text)
    {
        var match = Regex.Match(text, @"\AImplement: ([^\r\n]+) \(([0-9]{1,2}) sections(?:, ([0-9]+(?:\.[0-9]+)?) m)?\)\z");
        if (!match.Success || !int.TryParse(match.Groups[2].Value, out var sections) ||
            sections < 1 || sections > AgOpenWeb.Models.Configuration.ToolConfig.MaxSections)
            return null;

        var name = match.Groups[1].Value.Trim();
        if (name.Length == 0) return null;
        double? width = null;
        if (match.Groups[3].Success)
        {
            if (!double.TryParse(match.Groups[3].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var meters) ||
                !double.IsFinite(meters) || meters <= 0 || meters > 100)
                return null;
            width = meters;
        }
        return new(name, sections, width);
    }

    public static bool TryReadMessage(byte[] data, out string text)
    {
        text = "";
        return data.Length >= 9 && data[0] == PgnMessage.HEADER1 && data[1] == PgnMessage.HEADER2
            && data[2] == IsobusTaskControllerService.TaskControllerSource
            && data[3] == PgnNumbers.HARDWARE_MESSAGE
            && data.Length == data[4] + 6
            && AutoSteer.AutoSteerService.TryParseHardwareMessage(data, out text, out _, out _);
    }
}

public sealed record IsobusSectionGeometry(int Element, int? WidthMm, int? Xmm, int? Ymm, int? Zmm);
public sealed record IsobusGeometryReference(
    int Type, string Label, int? Xmm, int? Ymm, int? Connector, int? ConnectorPivotXmm, int? RotationXmm, int? RotationYmm);

public sealed record IsobusToolGeometry(
    string Name, IsobusSectionGeometry[] Sections, bool SingleBoom, int? BoomXmm, int? BoomYmm, int? BoomZmm,
    IsobusGeometryReference[] References)
{
    public IsobusGeometryReference? Connector => References.Count(r => r.Type == 6) == 1
        ? References.First(r => r.Type == 6) : null;

    public IsobusGeometryReference? Device => References.FirstOrDefault(r => r.Type == 1);

    /// <summary>A longitudinal model is safe only when a single connector and working line are known.</summary>
    public (string Type, double WorkingPoint, double? HitchToPivot, double? PivotToWorkingPoint)? LongitudinalSetup()
    {
        if (!SingleBoom || Connector is not { Connector: int type } connector)
            return null;

        // The working line is defined by the sections when they provide their own X.
        var workingLine = Sections.Select(s => s.Xmm ?? BoomXmm).ToArray();
        if (workingLine.Length == 0 || workingLine[0] is not int working ||
            workingLine.Any(x => !x.HasValue || Math.Abs((double)x.Value - working) > 5))
            return null;

        if (type == 3 && connector.Xmm is int hitch && hitch != 0)
        {
            // A connector ahead of the implement DRP attaches to the rear of the tractor.
            double distance = ((double)hitch - working) * Math.Sign(hitch) / 1000;
            return (hitch > 0 ? "rear" : "front", distance, null, null);
        }
        if (type is not (1 or 2 or 4 or 5 or 6 or 7 or 8 or 10) ||
            (connector.ConnectorPivotXmm ?? connector.Xmm) is not int hitchPivot)
            return null;
        // ISO 11783 puts a trailed implement's DRP at the axle. DDI 306
        // supplies a different rotation point only when it differs from the DRP.
        int pivot = Device?.RotationXmm ?? 0;
        double hitchToPivot = ((double)hitchPivot - pivot) / 1000;
        if (hitchToPivot <= 0) return null;
        return ("trailing", 0, hitchToPivot, ((double)pivot - working) / 1000);
    }

    /// <summary>AgOpenWeb models adjacent sections with a single lateral tool offset.</summary>
    public double? LateralOffsetMeters()
    {
        if (!SingleBoom || BoomYmm is not int boomY || Sections.Length == 0 ||
            Sections.Any(s => s.WidthMm is not > 0 || !s.Ymm.HasValue)) return null;
        var firstLeft = Sections[0].Ymm!.Value - Sections[0].WidthMm!.Value / 2.0;
        var edge = firstLeft;
        foreach (var section in Sections)
        {
            double width = section.WidthMm!.Value;
            if (Math.Abs(section.Ymm!.Value - width / 2.0 - edge) > 5) return null;
            edge += width;
        }
        return (boomY + (firstLeft + edge) / 2) / 1000;
    }
}
