// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System.Linq;
using AgOpenWeb.Services.YouTurn.Planner;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// A planned turn that leaves its pass before the headland line, or comes onto the next pass after it, is driven with
/// the sections still on: the end of the pass is worked with the implement already turning. The method before the
/// planner told the operator ("Headland too narrow for this U-turn"); the planner made twenty such turns in a job
/// without a word (#1344: the field job harness's J16, a 6 m drill, 8 m radius, 18 m headland). The turn is as
/// designed; the operator is told by how much and what to change, once for a set-up and not at every turn.
/// </summary>
[TestFixture]
public class HeadlandTooNarrowToldTests
{
    private const string Told = "Headland too narrow for the U-turns";

    /// <summary>The rig's headland is 16 m. Driven from pass 0 until <paramref name="turns"/> turns are made.</summary>
    private static PlannedTurnRig Driven(string field, string rig, int turns)
    {
        var c = PlannerCorpus.Cases().First(x => x.Id.StartsWith(field + "|") && x.Id.Contains("|" + rig + "|") && x.Id.EndsWith("|normal"));
        var r = new PlannedTurnRig(c);
        r.PutOn(0, r.Planner!.Stretches(0)[^1].Entry(Along.WithTrack) + 5, Along.WithTrack);
        Assert.That(r.DriveUntil(_ => r.Turns.Count >= turns, 80000), Is.True, turns + " turns are driven");
        return r;
    }

    [Test]
    public void A_turn_that_leaves_its_pass_before_the_headland_line_is_told_once()
    {
        // 6 m passes at a 6 m radius: the turn is 1 m deeper than a 16 m headland, at every end of the field.
        using var rig = Driven("G00 slant", "6m-r6", 6);

        var told = rig.Notices.Where(n => n.Text.StartsWith(Told)).ToList();
        Assert.That(told, Has.Count.EqualTo(1), "told once for the set-up, not at each of the six turns: "
            + string.Join(" | ", rig.Notices.Select(n => n.Text)));
        Assert.That(told[0].Text, Does.Match(@"this one leaves the pass \d+(\.\d+)? m before the headland line, still working\. "
            + "Widen the headland or reduce the U-turn radius\\.$"));
        Assert.That(told[0].Pass, Is.EqualTo(0), "with the first turn driven, on the pass it leaves");
        Assert.That(rig.CycleErrors, Is.Empty);
    }

    [Test]
    public void What_is_told_is_less_than_the_headland_is_wide()
    {
        // Olival's passes end at obstacles and bays too: turns there begin and end 15 to 37 m inside the headland
        // line. No headland would hold them, and what is told is of a turn at the headland.
        using var rig = Driven("Olival", "12m-r8", 12);

        var told = rig.RawNotices.Where(n => n.StartsWith(Told)).ToList();
        Assert.That(told, Has.Count.EqualTo(1));
        double metres = double.Parse(told[0][(told[0].LastIndexOf('=') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        Assert.That(metres, Is.GreaterThan(0.5).And.LessThan(16), "less than the headland's own width");
    }
}
