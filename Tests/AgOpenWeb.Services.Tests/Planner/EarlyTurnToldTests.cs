// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// A turn that leaves its pass early leaves the end of the pass unworked, and the operator is told (#1113, a tester's
/// drive of 2026-12-19, rebuilt here without the tester's field). A 3 m drill with an 8 m radius skips 4 passes, so
/// the next pass is 15 m over, about one turning circle. An obstacle covers the end of that pass, from the headland
/// into the crop, so the only turn onto it lands past the obstacle and leaves the pass the tractor is on well before
/// the headland line. The headland laps stop at the headland line: the ground between it and where the drill stopped
/// is never worked. The planner counted the stretch as worked to its end and nothing was said.
/// </summary>
[TestFixture]
public class EarlyTurnToldTests
{
    // A field 200 m by 300 m, the AB line north at 50 m east, the fence hard. The rig's headland is 16 m.
    private static readonly IReadOnlyList<Vec2> Fence = new List<Vec2> { new(0, 0), new(200, 0), new(200, 300), new(0, 300) };
    private static readonly IReadOnlyList<Vec3> Ab = new List<Vec3> { new(50, 50, 0), new(50, 150, 0) };
    private const int From = 10, Onto = 15;
    private const double Headland = 16;

    private static CorpusRig Drill => new("3m-r8", new ToolGeometry(ToolMount.RearFixed, 3, 0, -1, 0, 0, 0), 8, 2);

    private static CorpusCase Case(bool obstacle)
    {
        var obstacles = new List<IReadOnlyList<Vec2>>();
        if (obstacle)
        {
            // Over the end of pass 15 (and its neighbours'), from inside the headland to 10 m into the crop.
            double e = PassEasting(Onto);
            obstacles.Add(new List<Vec2> { new(e - 4.5, 10), new(e + 4.5, 10), new(e + 4.5, 26), new(e - 4.5, 26) });
        }
        return new CorpusCase(new CorpusField("early turn", Fence, obstacles, new[] { ("AB", Ab) }), 0, Drill, true,
            new TurnMode(TurnOrder.Normal, SkipRows: 4), "skip 4");
    }

    /// <summary>A pass line's easting: the passes don't depend on the obstacles.</summary>
    private static double PassEasting(int pass)
    {
        var plain = new CorpusCase(new CorpusField("plain", Fence, Array.Empty<IReadOnlyList<Vec2>>(), new[] { ("AB", Ab) }), 0, Drill, true,
            new TurnMode(TurnOrder.Normal, SkipRows: 4), "skip 4");
        return TurnPlanner.Make(plain.Inputs).PointOn(pass, 0, Along.WithTrack).Easting;
    }

    /// <summary>Pass 10 driven south from the middle of the field, the U-turn arrow to the east: the turn at its end.</summary>
    private static (PlannedTurnRig Rig, DrivenTurn? Turn) DriveToTheTurn(bool obstacle)
    {
        var rig = new PlannedTurnRig(Case(obstacle), paint: true);
        rig.PutOn(From, 150, Along.AgainstTrack, arrowLeft: true);
        for (int i = 0; i < 3000 && rig.Turns.Count == 0 && rig.AutoSteerOn; i++) rig.Fix();
        // A few fixes on the pass landed on: whatever is told of the turn is told by then.
        for (int i = 0; i < 20 && rig.AutoSteerOn; i++) rig.Fix();
        return (rig, rig.Turns.Count > 0 ? rig.Turns[0] : null);
    }

    /// <summary>The ground of the pass not worked between the headland line and where the coverage begins, metres.</summary>
    private static double UnworkedEnd(PlannedTurnRig rig, int pass)
    {
        double e = PassEasting(pass), n = Headland + 0.5;
        while (n < 150 && !rig.Covered(e, n)) n += 0.5;
        return n - Headland;
    }

    [Test]
    public void A_turn_that_leaves_the_pass_early_tells_the_operator_how_much_of_its_end_is_left()
    {
        var (rig, turn) = DriveToTheTurn(obstacle: true);
        using var _ = rig;
        string told = string.Join(" | ", rig.Notices.Select(n => n.Text));
        Assert.That(rig.CycleErrors, Is.Empty);
        Assert.That(turn, Is.Not.Null, "a turn at the end of pass 10; told: " + told);
        Assert.That((turn!.From, turn.To), Is.EqualTo((From, Onto)), "past the obstacle onto pass 15");

        double left = UnworkedEnd(rig, From);
        Assert.That(left, Is.GreaterThan(5), "the turn leaves the end of the pass unworked: the case this is about");
        var notice = rig.Notices.Select(n => n.Text).FirstOrDefault(t => t.Contains("11R") && t.Contains("not worked"));
        Assert.That(notice, Is.Not.Null, $"{left:F1} m of pass 11R (planner pass 10) left before the headland line; told: {(told.Length > 0 ? told : "nothing")}");
        var metres = Regex.Match(notice!, @"(\d+) m");
        Assert.That(metres.Success, Is.True, notice);
        Assert.That(double.Parse(metres.Groups[1].Value, CultureInfo.InvariantCulture), Is.EqualTo(left).Within(2), notice);
    }

    [Test]
    public void A_turn_at_the_end_of_the_pass_tells_nothing()
    {
        var (rig, turn) = DriveToTheTurn(obstacle: false);
        using var _ = rig;
        Assert.That(rig.CycleErrors, Is.Empty);
        Assert.That(turn, Is.Not.Null);
        Assert.That((turn!.From, turn.To), Is.EqualTo((From, Onto)));
        Assert.That(UnworkedEnd(rig, From), Is.LessThan(3), "the pass worked to the headland line");
        Assert.That(rig.Notices.Select(n => n.Text), Has.None.Contains("not worked"));
    }
}
