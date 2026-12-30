// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// The case of issue #1127 (<see cref="TramLineCase"/>): a sprayer that should turn along the headland's
/// tram line. In two parts: the case and the check a turn is held to, with what the planner does there
/// today; and what the issue asks, ignored with what the planner does today.
/// </summary>
[TestFixture]
public class TramLineCaseTests
{
    // ── The case ────────────────────────────────────────────────────────────────────────────────

    [Test]
    public void The_field_its_headland_and_its_tram_lines_are_the_testers()
    {
        Assert.That(Area(TramLineCase.Fence) / 10_000, Is.EqualTo(9.86).Within(0.01), "the field, ha");
        Assert.That(Area(TramLineCase.Pylon), Is.EqualTo(135.5).Within(1), "the pylon, m²");
        foreach (var p in TramLineCase.Headland)
            Assert.That(TramLines.DistanceToLine(p, TramLineCase.Fence, closed: true), Is.EqualTo(20).Within(0.05), "the headland is 20 m");

        // The headland's tram line is the middle of the tram width, 10 m in from the fence, as the app
        // draws a boundary tram system on the edge.
        var trams = TramLineCase.Trams();
        foreach (var p in trams.HeadlandRing)
            Assert.That(TramLines.DistanceToLine(p, TramLineCase.Fence, closed: true), Is.EqualTo(10).Within(0.05));

        // Every tram pass is a pass of the planner, on its line: the tram width is the pass spacing.
        var inputs = TramLineCase.Inputs;
        var planner = TurnPlanner.Make(inputs);
        for (int pass = TramLineCase.FirstTramPass; pass <= TramLineCase.LastTramPass; pass++)
        {
            Assert.That(inputs.PassOffset(pass), Is.EqualTo(10 + 20 * pass).Within(1e-9), $"pass {pass}");
            Assert.That(planner.Stretches(pass), Is.Not.Empty, $"pass {pass}");
        }
    }

    [Test]
    public void The_check_a_turn_along_the_tram_lines_with_its_corners_at_the_turn_radius_is_on_them()
    {
        // A pass up x = 50 to a headland tram line along y = 90, rounded at r 6: up to y 84, a quarter
        // circle about (56, 84), then along y = 90.
        var trams = Square();
        var path = new List<Vec3>();
        for (double y = 60; y < 84; y += 0.5) path.Add(new Vec3(50, y, 0));
        for (int i = 0; i <= 30; i++)
        {
            double a = Math.PI * i / 60;
            path.Add(new Vec3(56 - 6 * Math.Cos(a), 84 + 6 * Math.Sin(a), 0));
        }
        for (double x = 56.5; x <= 70; x += 0.5) path.Add(new Vec3(x, 90, 0));

        var (worst, metres, _) = trams.Judge(path, radius: 6);
        Assert.That(worst, Is.EqualTo(0).Within(1e-9));
        Assert.That(metres, Is.EqualTo(0));
    }

    [Test]
    public void The_check_a_turn_that_cuts_the_corner_more_than_the_turn_radius_does_is_off_them()
    {
        // The same corner cut on a straight from (50, 84) to (56, 90): its middle is 3 m from both lines,
        // where a quarter circle of 6 m comes within 1.76 m of them.
        var trams = Square();
        var path = new List<Vec3>();
        for (int i = 0; i <= 12; i++) path.Add(new Vec3(50 + 0.5 * i, 84 + 0.5 * i, 0));

        var (worst, metres, _) = trams.Judge(path, radius: 6);
        Assert.That(worst, Is.EqualTo(3 - (6 * (1 - Math.Sin(Math.PI / 4)) + TramLines.OnLine)).Within(0.01));
        Assert.That(metres, Is.GreaterThan(1.5));
    }

    // ── Today ───────────────────────────────────────────────────────────────────────────────────

    [Test]
    public void The_turn_from_pass_11_onto_12_cuts_across_the_north_east_corner_as_the_radius_makes_it()
    {
        // The headland's tram line runs east from pass 11 for 9 m, turns south round the corner of the fence and
        // runs south under 10 m east of pass 11: a tractor that bends no tighter than 6 m cannot drive up pass 11
        // and come down that leg (12 m apart at the least). The wide turn (#1273) joins the line at the first
        // place a bend from the pass reaches it, beyond the corner; nothing along the tram lines can be driven
        // there.
        // Pass 12 meets the headland's tram line 21 m further south than pass 11 does: the fence cuts the
        // corner of the field. The turn leaves pass 11 about as far before its end and goes straight
        // across the headland's crop to pass 12.
        var trams = TramLineCase.Trams();
        double meets11 = EndJunction(trams, 11, Along.WithTrack).Northing;
        double meets12 = EndJunction(trams, 12, Along.WithTrack).Northing;
        Assert.That(meets11 - meets12, Is.EqualTo(21.4).Within(0.5));

        var answer = NeighbourTurn(11, Along.WithTrack, 12);
        Assert.That(answer.Path, Is.Not.Null, answer.Refusal?.Sentence());
        Assert.That(meets11 - answer.LeavesAt, Is.GreaterThan(15), "leaves pass 11 before the headland's tram line");
        var (worst, metres, _) = trams.Judge(answer.Path!, TramLineCase.Radius);
        Assert.That(worst, Is.GreaterThan(3));
        Assert.That(metres, Is.GreaterThan(10));
    }

    // ── What #1127 asks ─────────────────────────────────────────────────────────────────────────

    // With Distance from boundary at half the tram width the wide turn (#1273) runs along the turn line, which is
    // then the headland's tram line: before it 8.7 m of this turn were up to 1.1 m off the tram lines.
    [Test]
    public void The_turn_from_pass_5_onto_6_runs_on_the_tram_lines()
    {
        var answer = NeighbourTurn(5, Along.WithTrack, 6);
        Assert.That(answer.Path, Is.Not.Null, answer.Refusal?.Sentence());
        var (worst, _, at) = TramLineCase.Trams().Judge(answer.Path!, TramLineCase.Radius);
        Assert.That(worst, Is.LessThanOrEqualTo(0), $"off the tram lines at ({at.Easting:F1}, {at.Northing:F1})");
    }

    [Test, Ignore("#1127: cannot be driven at a 6 m radius (The_turn_from_pass_11_onto_12_cuts_across_the_north_east_corner_as_the_radius_makes_it)")]
    public void Asked_the_turn_from_pass_11_onto_12_follows_the_headland_tram_line_round_the_corner()
    {
        var answer = NeighbourTurn(11, Along.WithTrack, 12);
        Assert.That(answer.Path, Is.Not.Null, answer.Refusal?.Sentence());
        var (worst, _, at) = TramLineCase.Trams().Judge(answer.Path!, TramLineCase.Radius);
        Assert.That(worst, Is.LessThanOrEqualTo(0), $"off the tram lines at ({at.Easting:F1}, {at.Northing:F1})");
    }

    [Test]
    public void Every_turn_between_neighbouring_tram_passes_runs_on_the_tram_lines_where_the_radius_allows()
    {
        // Before the wide turn (#1273) 34 of the 46 turns left the tram lines. The four that still do cannot be
        // driven on them at a 6 m radius: the two in the north-east corner (above), and two at the south end
        // where the headland's tram line itself bends between passes 6 and 7, which a bend of the radius cuts by
        // a few centimetres more than the check allows (it allows for a bend only where a pass meets the line).
        var turns = Turns();
        Assert.That(turns.Count(t => t.Made), Is.EqualTo(46));
        var off = turns.Where(t => t.Made && t.Worst > 0).ToList();
        Assert.That(off.Select(t => t.Name), Is.EquivalentTo(new[]
        {
            "6 -> 7, south end", "7 -> 6, south end", "11 -> 12, north end", "12 -> 11, north end",
        }));
        Assert.That(off.Where(t => t.Name.Contains("south")).Max(t => t.Worst), Is.LessThan(0.2));
    }

    // ── The numbers ─────────────────────────────────────────────────────────────────────────────

    [Test, Explicit("Prints every turn between neighbouring tram passes and how far it is off the tram lines")]
    public void Report()
    {
        var turns = Turns();
        foreach (var t in turns)
            TestContext.Out.WriteLine(t.Line);
        TestContext.Out.WriteLine($"{turns.Count(t => t.Made)} turns made, {turns.Count(t => !t.Made)} refused; " +
            $"{turns.Count(t => t.Made && t.Worst > 0)} of the turns made leave the tram lines");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private sealed record JudgedTurnLine(string Name, bool Made, double Worst, string Line);

    /// <summary>Every turn between two neighbouring tram passes, at both ends, as the tester's normal
    /// mode makes them: judged against the tram lines, with the way along them for comparison.</summary>
    private static List<JudgedTurnLine> Turns()
    {
        var planner = TurnPlanner.Make(TramLineCase.Inputs);
        var trams = TramLineCase.Trams();
        var list = new List<JudgedTurnLine>();
        for (int pass = TramLineCase.FirstTramPass; pass <= TramLineCase.LastTramPass; pass++)
            foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                foreach (int to in new[] { pass - 1, pass + 1 })
                {
                    if (to < TramLineCase.FirstTramPass || to > TramLineCase.LastTramPass) continue;
                    string name = $"{pass} -> {to}, {(way == Along.WithTrack ? "north" : "south")} end";
                    var answer = NeighbourTurn(planner, pass, way, to);
                    if (answer.Path == null)
                    {
                        list.Add(new JudgedTurnLine(name, false, 0, $"{name}: refused, {answer.Refusal?.Sentence()}"));
                        continue;
                    }
                    var (worst, metres, at) = trams.Judge(answer.Path, TramLineCase.Radius);
                    double along = AlongTheTramLines(trams, pass, to, way, answer.LeavesAt, answer.LandsAt);
                    list.Add(new JudgedTurnLine(name, true, worst,
                        $"{name}: {answer.Length:F1} m, along the tram lines {along:F1} m; {metres:F1} m of it off them, " +
                        $"at most {Math.Max(0, worst):F2} m further than corners at r {TramLineCase.Radius} allow" +
                        (worst > 0 ? $" at ({at.Easting:F1}, {at.Northing:F1})" : "")));
                }
        return list;
    }

    private static TurnAnswer NeighbourTurn(int pass, Along way, int to) =>
        NeighbourTurn(TurnPlanner.Make(TramLineCase.Inputs), pass, way, to);

    /// <summary>The turn at the end of <paramref name="pass"/> driven <paramref name="way"/> onto the pass
    /// <paramref name="to"/>, asked with the tractor 30 m before the end.</summary>
    private static TurnAnswer NeighbourTurn(ITurnPlanner planner, int pass, Along way, int to)
    {
        var from = way == Along.WithTrack ? planner.Stretches(pass)[^1] : planner.Stretches(pass)[0];
        var onto = way == Along.WithTrack ? planner.Stretches(to)[^1] : planner.Stretches(to)[0];
        var land = way == Along.WithTrack ? Along.AgainstTrack : Along.WithTrack;
        var tractor = planner.PointOn(pass, from.Exit(way) - (int)way * 30, way);
        return planner.Turn(TurnAsk.From(planner, tractor, from.Id, way, onto.Id, land));
    }

    /// <summary>
    /// The way from where the turn leaves <paramref name="pass"/> to where it lands on <paramref name="to"/>
    /// along the tram lines, corners not rounded: along the pass's line to the headland's, along that the
    /// shorter way round, and along the next pass's line. A little longer than the turn asked for.
    /// </summary>
    private static double AlongTheTramLines(TramLines trams, int pass, int to, Along way, double leavesAt, double landsAt)
    {
        var a = EndJunction(trams, pass, way);
        var b = EndJunction(trams, to, way);
        var ring = trams.HeadlandRing;
        int i = NearestEdge(ring, a), j = NearestEdge(ring, b);
        double round = Math.Min(WalkRing(ring, a, i, b, j, step: 1), WalkRing(ring, a, i, b, j, step: -1));
        return Math.Abs(a.Northing - leavesAt) + round + Math.Abs(b.Northing - landsAt);
    }

    /// <summary>Where the tram line of <paramref name="pass"/> meets the headland's at the end ahead.</summary>
    private static Vec2 EndJunction(TramLines trams, int pass, Along way)
    {
        double x = 10 + 20 * pass;
        var onPass = trams.Junctions.Where(j => Math.Abs(j.At.Easting - x) < 0.01);
        return way == Along.WithTrack
            ? onPass.OrderByDescending(j => j.At.Northing).First().At
            : onPass.OrderBy(j => j.At.Northing).First().At;
    }

    private static int NearestEdge(IReadOnlyList<Vec2> ring, Vec2 p)
    {
        int best = 0;
        double bestD = double.MaxValue;
        for (int i = 0; i < ring.Count; i++)
        {
            double d = TramLines.DistanceToLine(p, new[] { ring[i], ring[(i + 1) % ring.Count] }, closed: false);
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// <summary>Metres along the ring from <paramref name="a"/> on edge <paramref name="i"/> to
    /// <paramref name="b"/> on edge <paramref name="j"/>, one way round.</summary>
    private static double WalkRing(IReadOnlyList<Vec2> ring, Vec2 a, int i, Vec2 b, int j, int step)
    {
        int n = ring.Count;
        if (i == j) return TramLines.Distance(a, b);
        int at = step > 0 ? (i + 1) % n : i;
        int last = step > 0 ? j : (j + 1) % n;
        double metres = TramLines.Distance(a, ring[at]);
        while (at != last)
        {
            int next = ((at + step) % n + n) % n;
            metres += TramLines.Distance(ring[at], ring[next]);
            at = next;
        }
        return metres + TramLines.Distance(ring[last], b);
    }

    /// <summary>A square field 100 m a side, a tram pass up x = 50 and the headland's tram line 10 m in.</summary>
    private static TramLines Square() => new(
        new[] { (IReadOnlyList<Vec2>)new[] { new Vec2(50, -10), new Vec2(50, 110) } },
        new[] { new Vec2(10, 10), new Vec2(90, 10), new Vec2(90, 90), new Vec2(10, 90) });

    private static double Area(IReadOnlyList<Vec2> ring)
    {
        double twice = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            twice += a.Easting * b.Northing - b.Easting * a.Northing;
        }
        return Math.Abs(twice) / 2;
    }
}
