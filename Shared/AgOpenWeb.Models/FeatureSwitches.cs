// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Models;

/// <summary>Features built but switched off for now. The bits go to every browser in the Hello frame.</summary>
[Flags]
public enum SwitchedFeature : byte
{
    None = 0,
    /// <summary>The ISOBUS virtual terminal (VT cards), with the gateway browsing.</summary>
    VirtualTerminal = 1,
    /// <summary>Web cards, and with them the card pane.</summary>
    WebCards = 2,
    /// <summary>AgShare upload and download.</summary>
    AgShare = 4,
    PassiveGuidance = 16,
    All = VirtualTerminal | WebCards | AgShare | PassiveGuidance,
    /// <summary>The U-turn method before the search planner, with its settings (turn style, Smoothing), in
    /// place of the planner (Plans/UTURN_PLANNER_BUILD_PLAN.md, Phase 2). Not in <see cref="All"/>: it is not a
    /// feature but the way back to the old method, turned on by name until it is removed.</summary>
    OldUTurn = 8,
}

/// <summary>
/// Which of the features switched off for now (the work is on the foundation and navigation first) this host runs.
/// A hidden feature is off: its controls are gone from every browser, the host does not start its
/// service (no VT stack, no gateway browsing) and refuses its commands. The settings a tester made
/// for it are kept. <c>AGOPENWEB_FEATURES</c> turns them back on for development: a comma list of
/// <c>vt</c>, <c>webcards</c>, <c>agshare</c>, <c>passive</c>, or <c>all</c>; and <c>oldturn</c>, the U-turn method
/// before the search planner, which <c>all</c> does not turn on. The planner is the method without it.
/// </summary>
public static class FeatureSwitches
{
    /// <summary>What a build runs by default: none of them.</summary>
    public const SwitchedFeature Default = SwitchedFeature.None;

    public const string EnvironmentVariable = "AGOPENWEB_FEATURES";

    private static SwitchedFeature? _enabled;

    /// <summary>The features on in this process (the default, plus <c>AGOPENWEB_FEATURES</c>), read once.</summary>
    public static SwitchedFeature Enabled
    {
        get => _enabled ??= Default | Parse(Environment.GetEnvironmentVariable(EnvironmentVariable));
        set => _enabled = value; // tests
    }

    public static bool VirtualTerminal => (Enabled & SwitchedFeature.VirtualTerminal) != 0;
    public static bool WebCards => (Enabled & SwitchedFeature.WebCards) != 0;
    public static bool PassiveGuidance => (Enabled & SwitchedFeature.PassiveGuidance) != 0;
    public static bool AgShare => (Enabled & SwitchedFeature.AgShare) != 0;
    /// <summary>The U-turns are the search planner's: so unless the method before it is turned on.</summary>
    public static bool UTurnPlanner => (Enabled & SwitchedFeature.OldUTurn) == 0;

    /// <summary>The features a comma list names; unknown names are ignored.</summary>
    public static SwitchedFeature Parse(string? list)
    {
        var on = SwitchedFeature.None;
        if (string.IsNullOrWhiteSpace(list)) return on;
        foreach (var raw in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            on |= raw.ToLowerInvariant() switch
            {
                "vt" => SwitchedFeature.VirtualTerminal,
                "webcards" => SwitchedFeature.WebCards,
                "agshare" => SwitchedFeature.AgShare,
                "passive" => SwitchedFeature.PassiveGuidance,
                "all" => SwitchedFeature.All,
                "oldturn" => SwitchedFeature.OldUTurn,
                _ => SwitchedFeature.None,
            };
        }
        return on;
    }

    /// <summary>
    /// The feature a web command belongs to, or <see cref="SwitchedFeature.None"/> for the rest:
    /// <c>vt.*</c>, <c>webcard.*</c>, <c>agshare.*</c> and the AgShare settings
    /// (<c>config.set|conn.agShare…</c>), passive tool settings and drill simulator commands.
    /// </summary>
    public static SwitchedFeature FeatureOf(string cmd, string arg)
    {
        if (cmd.StartsWith("vt.", StringComparison.Ordinal)) return SwitchedFeature.VirtualTerminal;
        if (cmd.StartsWith("webcard.", StringComparison.Ordinal)) return SwitchedFeature.WebCards;
        if (cmd.StartsWith("agshare.", StringComparison.Ordinal)) return SwitchedFeature.AgShare;
        if (cmd == "config.set" && arg.StartsWith("conn.agShare", StringComparison.Ordinal)) return SwitchedFeature.AgShare;
        if (cmd is "sim.preview" or "sim.drill" or "sim.receiver") return SwitchedFeature.PassiveGuidance;
        if (cmd == "config.set")
        {
            int colon = arg.IndexOf(':');
            var key = colon < 0 ? arg.AsSpan() : arg.AsSpan(0, colon);
            if (IsPassiveSetting(key))
                return SwitchedFeature.PassiveGuidance;
        }
        return SwitchedFeature.None;
    }

    public static bool IsPassiveSetting(ReadOnlySpan<char> key) =>
        key is "tool.continuousDraftEnabled" or "tool.curveCompensation" or "tool.passiveAggressiveness"
            or "tool.allowPandaTilt" or "tool.implementGpsAntennaForeAft" or "tool.implementGpsAntennaRight"
            or "tool.implementGpsAntennaHeight" or "tool.draftMaximumOffsetMeters";

    /// <summary>Is this web command allowed with these features on?</summary>
    public static bool Allows(string cmd, string arg, SwitchedFeature enabled)
    {
        var f = FeatureOf(cmd, arg);
        return f == SwitchedFeature.None || (enabled & f) != 0;
    }
}
