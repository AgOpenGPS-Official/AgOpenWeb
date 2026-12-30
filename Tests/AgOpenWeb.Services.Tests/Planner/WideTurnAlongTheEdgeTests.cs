// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// The wide turn (#1273, Plans/UTURN_WIDE_TURN_PLAN.md): onto a pass more than twice the radius away a turn runs
/// along the turn line, its corners rounded at the radius, as AgOpenGPS's does; a turn onto a nearer pass is the
/// one it was; and where the turn along the line breaks a rule or is the long way round, the search's turn is the
/// turn.
/// </summary>
[TestFixture]
public class WideTurnAlongTheEdgeTests
{
    private static List<Vec2> Ring(params (double E, double N)[] points) => points.Select(p => new Vec2(p.E, p.N)).ToList();

    // The passes run north, 21 m apart (radius 8: wide) or 12 m apart (wide from two passes over).
    private static PlannerInputs Field(List<Vec2> fence, double width = 21, double fromBoundary = 10.5, bool hard = false,
        IReadOnlyList<IReadOnlyList<Vec2>>? obstacles = null, bool alongTheEdge = true) => new(
        new PlannerField(fence, hard, obstacles ?? Array.Empty<IReadOnlyList<Vec2>>()),
        new PlannerTrack(new List<Vec3> { new(0, 50, 0), new(0, 150, 0) }),
        new PlannerRig(new ToolGeometry(ToolMount.RearFixed, width, 0, -1.0, 0, 0, 0), PassSpacing: width),
        new TurnSettings(8, fromBoundary, PlannerCorpus.MaxTurnLength, PlannerCorpus.LandingRoom),
        new SearchOptions(AlongTheEdge: alongTheEdge));

    private static readonly List<Vec2> Square = Ring((0, 0), (300, 0), (300, 300), (0, 300));
    // The north end slants: 11 degrees off square to the passes.
    private static readonly List<Vec2> Slant = Ring((0, 0), (300, 0), (300, 260), (0, 200));
    // The north-east corner cut off at 45 degrees.
    private static readonly List<Vec2> CutCorner = Ring((0, 0), (300, 0), (300, 150), (200, 250), (0, 250));

    private sealed record Asked(TurnAnswer Answer, Verdict? Verdict, double OffMetres);

    /// <summary>The turn at the north end of a pass onto the pass <paramref name="over"/> passes on, the judge's
    /// verdict on it, and the metres of it that are not on the line, on the two passes or a bend at the radius (<see cref="EveryTurnOfTheCorpusTests.OffTheLine"/>).</summary>
    private static Asked North(PlannerInputs inputs, int pass, int over)
    {
        var planner = TurnPlanner.Make(inputs);
        var from = planner.Stretches(pass)[^1]; var to = planner.Stretches(pass + over)[^1];
        var answer = planner.Turn(new TurnRequest(from.Id, Along.WithTrack, to.Id, Along.AgainstTrack));
        if (answer.Path == null) return new Asked(answer, null, 0);
        var tractor = planner.PointOn(pass, from.To - Math.Min(60, from.Length), Along.WithTrack);
        var verdict = new TurnJudge(inputs).Judge(new JudgedTurn(answer.Path, pass, Along.WithTrack, pass + over, Along.AgainstTrack, tractor));
        return new Asked(answer, verdict, EveryTurnOfTheCorpusTests.OffTheLine(planner, from, Along.WithTrack, to, Along.AgainstTrack, answer.Path).OffMetres);
    }

    private static string Print(IReadOnlyList<Vec3>? path) =>
        path == null ? "none" : string.Join(' ', path.Select(p => FormattableString.Invariant($"{p.Easting:F3},{p.Northing:F3}")));

    [Test]
    public void On_a_slanted_end_a_wide_turn_follows_the_turn_line()
    {
        // The search's own turn goes square across from pass to pass: on the slant its top is on the turn line at
        // one point, and the rest of it up to four metres in the field.
        for (int pass = 3; pass <= 9; pass++)
            foreach (int over in new[] { -1, 1, 2 })
            {
                var asked = North(Field(Slant), pass, over);
                Assert.That(asked.Answer.Path, Is.Not.Null, $"{pass} onto {pass + over}: {asked.Answer.Refusal?.Sentence()}");
                Assert.That(asked.Verdict!.Clean, Is.True, $"{pass} onto {pass + over}: {asked.Verdict}");
                Assert.That(asked.OffMetres, Is.LessThan(0.5), $"{pass} onto {pass + over}: the turn is on the line");
                Assert.That(asked.Answer.Report.FoundAt, Is.Zero, "along the edge, not searched");
            }
        // 12 m passes, three over: 20 m of the turn lie between its two bends.
        Assert.That(North(Field(Slant, 12, 3), 13, -3).OffMetres, Is.LessThan(0.5));
        Assert.That(North(Field(Slant, 12, 3, alongTheEdge: false), 13, -3).OffMetres, Is.GreaterThan(1), "the search's own turn is not on it");
    }

    [Test]
    public void Round_a_corner_a_wide_turn_follows_the_turn_line_rounded_at_the_radius()
    {
        // Passes 8 and 9 end at the north fence, 10 and on at the cut corner: the turn line bends 45 degrees
        // between 9 and 10. The search's own turn cuts across the bend.
        foreach (var (pass, over) in new[] { (8, 2), (9, 1), (10, -1), (10, -2), (9, 2), (11, -2) })
        {
            var asked = North(Field(CutCorner), pass, over);
            Assert.That(asked.Answer.Path, Is.Not.Null, $"{pass} onto {pass + over}: {asked.Answer.Refusal?.Sentence()}");
            Assert.That(asked.Verdict!.Clean, Is.True, $"{pass} onto {pass + over}: {asked.Verdict}");
            Assert.That(asked.Verdict.MinRadius, Is.GreaterThan(8 - TurnJudge.Tolerance), "no bend tighter than the radius");
            Assert.That(asked.OffMetres, Is.LessThan(0.5), $"{pass} onto {pass + over}: the turn is on the line");
        }
        // 12 m passes: 14 ends at the north fence and 17 at the cut corner.
        Assert.That(North(Field(CutCorner, 12, 3), 14, 3).OffMetres, Is.LessThan(0.5));
        Assert.That(North(Field(CutCorner, 12, 3, alongTheEdge: false), 14, 3).OffMetres, Is.GreaterThan(3), "the search's own turn cuts across");
    }

    [Test]
    public void A_turn_onto_a_pass_no_more_than_twice_the_radius_away_is_the_one_it_was()
    {
        // 12 m passes, radius 8: the next pass is a narrow turn, the one after it a wide one.
        foreach (var fence in new[] { Square, Slant, CutCorner })
            for (int pass = 4; pass <= 14; pass += 2)
            {
                var with = North(Field(fence, 12, 3), pass, 1).Answer;
                var without = North(Field(fence, 12, 3, alongTheEdge: false), pass, 1).Answer;
                Assert.That(Print(with.Path), Is.EqualTo(Print(without.Path)), $"pass {pass}");
                Assert.That(with.Report, Is.EqualTo(without.Report), $"pass {pass}");
            }
        Assert.That(Print(North(Field(Slant, 12, 3), 6, 2).Answer.Path), Is.Not.EqualTo(Print(North(Field(Slant, 12, 3, alongTheEdge: false), 6, 2).Answer.Path)),
            "two passes over is wide, and another turn");
    }

    [Test]
    public void Beside_a_hard_fence_a_wide_turn_runs_along_the_line_the_implement_allows()
    {
        // The implement keeps the U-turn distance from a hard fence, so the tractor is half the implement further
        // in: the turn runs along that line, and no nearer the fence.
        foreach (var fence in new[] { Square, Slant })
        {
            var asked = North(Field(fence, 12, 3, hard: true), 6, 2);
            Assert.That(asked.Answer.Path, Is.Not.Null, asked.Answer.Refusal?.Sentence());
            Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
            Assert.That(asked.Verdict.MinImplementFence, Is.GreaterThan(3 - TurnJudge.Tolerance));
            Assert.That(asked.Answer.Report.FoundAt, Is.Zero, "along the edge, not searched");
            Assert.That(asked.OffMetres, Is.LessThan(0.5), "the turn is on the line");
            Assert.That(asked.Verdict.MinFence, Is.EqualTo(3 + 6).Within(0.5), "the tractor half the implement and the U-turn distance from the fence");
        }
    }

    [Test]
    public void With_an_obstacle_on_the_line_the_turn_is_the_searchs()
    {
        // A 2 m post where the turn line runs between passes 6 and 8: the turn along the line would drive the
        // implement over it.
        var post = Ring((77, 296), (79, 296), (79, 298), (77, 298));
        var clear = North(Field(Square, 12, 3), 6, 2);
        Assert.That(clear.Answer.Report.FoundAt, Is.Zero, "with no post the turn is along the edge");
        var asked = North(Field(Square, 12, 3, obstacles: new[] { post }), 6, 2);
        Assert.That(asked.Answer.Path, Is.Not.Null, asked.Answer.Refusal?.Sentence());
        Assert.That(asked.Answer.Report.FoundAt, Is.GreaterThan(0), "searched");
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
    }

    [Test]
    public void The_long_way_round_a_bay_is_not_taken()
    {
        // A bay 30 m wide and 100 m deep in the north end. From the pass west of it onto the pass east of it the
        // turn line runs up the bay and down again, some 250 m; the search's turn crosses its mouth.
        var bay = Ring((0, 0), (300, 0), (300, 300), (180, 300), (180, 400), (150, 400), (150, 300), (0, 300));
        var asked = North(Field(bay, 12, 3), 11, 4);
        var searched = North(Field(bay, 12, 3, alongTheEdge: false), 11, 4);
        Assert.That(searched.Answer.Path, Is.Not.Null, searched.Answer.Refusal?.Sentence());
        Assert.That(searched.Answer.Length, Is.LessThan(100));
        Assert.That(searched.Answer.Report.FoundAt, Is.GreaterThan(0));
        Assert.That(Print(asked.Answer.Path), Is.EqualTo(Print(searched.Answer.Path)), "the search's turn");
    }

    [Test]
    public void The_line_is_the_fence_moved_in_and_rounded_at_the_radius()
    {
        var line = new EdgeLine(Square, 10, 8);
        // Along a side it is the distance from the fence; in a corner it is rounded, and runs inside the corner of
        // the line not rounded by what a bend of the radius (drawn a little wider) leaves: r (sqrt 2 - 1).
        Assert.That(line.DistanceTo(new Vec2(150, 290), 30), Is.LessThan(0.3));
        Assert.That(line.DistanceTo(new Vec2(150, 280), 30), Is.EqualTo(10).Within(0.3));
        Assert.That(line.DistanceTo(new Vec2(290, 290), 30), Is.EqualTo(8 * EdgeLine.Wider * (Math.Sqrt(2) - 1)).Within(0.3));

        // From a pass's end on the north side to another's: the shorter way round, heading east along it.
        var between = line.Between(new[] { new Vec2(100, 290) }, new[] { new Vec2(142, 290) }, 400)!;
        Assert.That(between.Count * EdgeLine.Spacing, Is.EqualTo(42).Within(2));
        Assert.That(between[between.Count / 2].Heading, Is.EqualTo(Math.PI / 2).Within(0.01));
        Assert.That(line.Between(new[] { new Vec2(100, 250) }, new[] { new Vec2(142, 290) }, 400), Is.Null, "a pass that does not meet the line");
        Assert.That(line.Between(new[] { new Vec2(100, 290) }, new[] { new Vec2(142, 290) }, 20), Is.Null, "longer than the longest turn");
        // A field too narrow for the bend has no line.
        Assert.That(new EdgeLine(Ring((0, 0), (30, 0), (30, 300), (0, 300)), 10, 8).DistanceTo(new Vec2(15, 150), 30), Is.EqualTo(30));
    }
}
