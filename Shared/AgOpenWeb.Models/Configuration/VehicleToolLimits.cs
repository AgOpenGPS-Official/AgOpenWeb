// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace AgOpenWeb.Models.Configuration;

/// <summary>
/// The operator's edits (<c>config.set</c>) checked before they are made, with the reason in
/// their units: each setting's own rule (<see cref="SettingRules"/>, the one the store holds every
/// value to, whoever writes it) and the rules between settings, which only an edit can break one
/// at a time: an overlap as wide as the implement puts every pass on one line, so AutoSteer pulls
/// the tractor back onto the first pass from wherever it engages; a min steer speed above the max
/// never engages. A slip of the unit (centimetres typed in a metre box), of the sign, or a value
/// never filled in is refused with the reason instead of being steered with.
/// </summary>
public static class VehicleToolLimits
{
    private static readonly string[] ToolTypes = { "front", "rear", "trailing", "tbt" };

    private static readonly string[] WholeOnly = { "tool.passiveAggressiveness", "tool.numSections", "tool.zones", "tram.passes", "autosteer.proportionalGain" };

    /// <summary>
    /// Null when <paramref name="value"/> (as <c>config.set</c> sends it: metric, invariant
    /// culture; <c>i,cm</c> for a section width) is a value <paramref name="key"/> can take
    /// on <paramref name="store"/>'s machine; otherwise why not, for the operator, in their
    /// units. Keys it has no range for are always fine.
    /// </summary>
    public static string? Check(string key, string value, ConfigurationStore store)
    {
        if (key == "tool.type")
            return ToolTypes.Contains(value.ToLowerInvariant()) ? null
                : "Implement type must be front, rear, trailing or TBT";
        if (SettingRules.ByKey(key) is not { } r) return null;

        string number = value;
        if (key == "tool.sectionWidth")
        {
            int comma = value.IndexOf(',');
            if (comma <= 0 || !int.TryParse(value[..comma], NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
                || idx < 0 || idx >= ToolConfig.MaxSections)
                return "There is no such section";
            number = value[(comma + 1)..];
        }
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double sent))
            return null; // not a number at all: the setter ignores it, as before
        bool metric = store.IsMetric;
        double v = SettingRules.FromKeyValue(r, sent);
        // A whole-number setting typed with a decimal is rounded by config.set (an imperial nudge
        // of 8 in is 20.32 cm, #112), except a count, where a decimal is a slip.
        if (r.Whole && !WholeOnly.Contains(key)) v = Math.Round(v, MidpointRounding.AwayFromZero);
        if (SettingRules.Why(r, v, metric, SettingRules.RoundingSlack(r.Unit, metric)) is { } why)
            return why;

        // The passes are the implement width less the overlap apart: they must stay apart.
        if (key == "tool.overlap" && v >= store.ActualToolWidth - 0.01)
            return $"Overlap must be less than the implement width ({Show(store.ActualToolWidth, SettingUnit.Metre, metric)} {Symbol(SettingUnit.Metre, metric)})";
        // A gap as wide as the implement leaves a whole pass unworked between passes (an 8 m
        // boom with a 10 m gap drove passes 18 m apart): a typing slip, not a gap.
        if (key == "tool.overlap" && -v >= store.ActualToolWidth - 0.01)
            return $"A gap must be less than the implement width ({Show(store.ActualToolWidth, SettingUnit.Metre, metric)} {Symbol(SettingUnit.Metre, metric)})";
        // Fewer or narrower sections must leave the implement wider than the overlap too. Checked
        // before anything changes: undoing a section count afterwards brought the sections back
        // at the default width, not their own.
        if (key is "tool.numSections" or "tool.sectionWidth" or "tool.defaultSectionWidth"
            && ImplementWidthAfter(key, value, v, store) - store.Tool.Overlap <= 0.01)
            return "The implement must stay wider than the overlap: lower the overlap first";
        // AutoSteer engages only between the two speeds: they must leave a band.
        if (key == "autosteer.minSteerSpeed" && v >= store.AutoSteer.MaxSteerSpeed - 1e-9)
            return $"Min steer speed must be below the max steer speed ({Show(store.AutoSteer.MaxSteerSpeed, SettingUnit.KmH, metric)} {Symbol(SettingUnit.KmH, metric)})";
        if (key == "autosteer.maxSteerSpeed" && v <= store.AutoSteer.MinSteerSpeed + 1e-9)
            return $"Max steer speed must be above the min steer speed ({Show(store.AutoSteer.MinSteerSpeed, SettingUnit.KmH, metric)} {Symbol(SettingUnit.KmH, metric)})";
        return null;
    }

    // The implement width (m) the change would leave: a section count or a default width sets
    // every section to the default width (#676); a width counts only for a section in use.
    private static double ImplementWidthAfter(string key, string value, double v, ConfigurationStore store)
    {
        var tool = store.Tool;
        int now = store.NumSections;
        if (key == "tool.numSections")
            return Math.Clamp((int)v, 1, ToolConfig.MaxSections) * tool.DefaultSectionWidth / 100.0;
        if (key == "tool.defaultSectionWidth")
            return now * v / 100.0;
        int idx = int.Parse(value[..value.IndexOf(',')], NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (idx >= now) return store.ActualToolWidth;
        return store.ActualToolWidth + (v - tool.GetSectionWidth(idx)) / 100.0;
    }

    /// <summary>
    /// AgOpenGPS's section timing rules, applied after <paramref name="key"/> was set
    /// (ConfigTool: nudLookAhead, nudLookAheadOff, nudTurnOffDelay): look ahead off is at most
    /// 0.8 × look ahead on, and look ahead off and the turn off delay exclude each other (one
    /// set above 0 puts the other to 0). Returns what was changed, for the operator, or null.
    /// </summary>
    public static string? ApplySectionTiming(string key, ConfigurationStore store)
    {
        var t = store.Tool;
        var notes = new List<string>();
        if (key is "tool.lookAheadOn" or "tool.lookAheadOff" && t.LookAheadOffSetting > t.LookAheadOnSetting * 0.8 + 1e-9)
        {
            t.LookAheadOffSetting = Math.Round(t.LookAheadOnSetting * 0.8, 2);
            notes.Add(string.Create(CultureInfo.InvariantCulture,
                $"Look ahead off set to {t.LookAheadOffSetting:0.##} s: at most 0.8 × look ahead on"));
        }
        if (key == "tool.lookAheadOff" && t.LookAheadOffSetting > 0 && t.TurnOffDelay > 0)
        {
            t.TurnOffDelay = 0;
            notes.Add("Turn off delay set to 0: it and look ahead off don't work together");
        }
        if (key == "tool.turnOffDelay" && t.TurnOffDelay > 0 && t.LookAheadOffSetting > 0)
        {
            t.LookAheadOffSetting = 0;
            notes.Add("Look ahead off set to 0: it and the turn off delay don't work together");
        }
        return notes.Count == 0 ? null : string.Join(". ", notes);
    }

    /// <summary>
    /// Null when the guidance can steer this machine; otherwise why not. AutoSteer checks
    /// it before it engages, whatever brought the values: a file sets the settings one at a
    /// time, so it can break a rule between two of them (each one alone is held to its rule by
    /// the store, <see cref="SettingRules"/>).
    /// </summary>
    public static string? WhyCannotSteer(ConfigurationStore store)
    {
        double spacing = store.ActualToolWidth - store.Tool.Overlap;
        if (spacing <= 0.01)
            return "the overlap must be less than the implement width (Tool settings)";
        var a = store.AutoSteer;
        if (!(a.MinSteerSpeed < a.MaxSteerSpeed))
            return "the min steer speed must be below the max (AutoSteer settings)";
        return null;
    }

    private static string Show(double v, SettingUnit u, bool metric) => SettingRules.Show(v, u, metric);

    private static string Symbol(SettingUnit u, bool metric) => SettingRules.Symbol(u, metric);
}
