// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

[TestFixture]
public class TurnSearchTests
{
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    /// <summary>The job harness's rig on the farm fields: the 8 m mounted sprayer, radius 8 m, 2 m from the fence.</summary>
    internal static PlannerInputs Harness(string field, int track, bool obstacles = false, bool hard = false)
    {
        var f = PlannerCorpus.Field(field);
        return new PlannerInputs(
            new PlannerField(f.Fence, hard, obstacles ? f.Obstacles : Array.Empty<IReadOnlyList<Vec2>>()),
            new PlannerTrack(f.Tracks[track].Points),
            new PlannerRig(new ToolGeometry(ToolMount.RearFixed, 8, 0, -1.5, 0, 0, 0), PassSpacing: 8),
            new TurnSettings(8, 2, PlannerCorpus.MaxTurnLength));
    }

    private static readonly IReadOnlyList<IReadOnlyList<Vec2>> NoObstacles = Array.Empty<IReadOnlyList<Vec2>>();

    private static List<Vec2> Ring(params (double E, double N)[] points) => points.Select(p => new Vec2(p.E, p.N)).ToList();

    /// <summary>A field 300 m square with an AB line north along its west side, unless another fence is given.</summary>
    private static PlannerInputs Box(ToolGeometry tool, double radius, double fromBoundary, bool hard = false,
        IReadOnlyList<IReadOnlyList<Vec2>>? obstacles = null, IReadOnlyList<Vec2>? fence = null, double maxTurn = PlannerCorpus.MaxTurnLength) => new(
        new PlannerField(fence ?? Ring((0, 0), (300, 0), (300, 300), (0, 300)), hard, obstacles ?? NoObstacles),
        new PlannerTrack(new List<Vec3> { new(20, 50, 0), new(20, 150, 0) }),
        new PlannerRig(tool, PassSpacing: tool.Width),
        new TurnSettings(radius, fromBoundary, maxTurn));

    private sealed record Asked(TurnAnswer Answer, Verdict? Verdict, PassTable Table);

    /// <summary>The turn from the end ahead of a stretch onto another and the judge's verdict on it: the end's own turn,
    /// or with <paramref name="tractorAt"/> the one that leaves the pass no earlier than 2 m ahead of the tractor there.
    /// The judge takes the tractor 60 m before the end when no place is given.</summary>
    private static Asked Ask(PlannerInputs inputs, StretchId from, Along way, StretchId to, Along landWay, int? maxPoses = null, CancellationToken cancel = default, double? tractorAt = null)
    {
        var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
        var a = table.Stretches(from.Pass)[from.Index]; var b = table.Stretches(to.Pass)[to.Index];
        double at = tractorAt ?? a.Exit(way) - (int)way * Math.Min(60, a.Length);
        var answer = new TurnSearch(table).Find(a, way, tractorAt == null ? null : at + (int)way * TurnAsk.Ahead, b, landWay, maxPoses, cancel);
        var verdict = answer.Path == null ? null : new TurnJudge(inputs).Judge(new JudgedTurn(answer.Path, from.Pass, way, to.Pass, landWay, table.PointOn(from.Pass, at, way)));
        return new Asked(answer, verdict, table);
    }

    // ── The ordinary turn ───────────────────────────────────────────────────────────────────────

    [Test]
    public void In_open_ground_the_turn_is_the_plain_turn_found_at_once([Values("3m-r6", "6m-r6", "12m-r8", "21m-r8")] string rigName, [Values] bool hard)
    {
        var rig = PlannerCorpus.Rigs.First(r => r.Name == rigName);
        var inputs = Box(rig.Tool, rig.Radius, rig.FromBoundary, hard);
        foreach (var (way, land) in new[] { (Along.WithTrack, Along.AgainstTrack), (Along.AgainstTrack, Along.WithTrack) })
            foreach (int to in new[] { 4, 6 })
            {
                var asked = Ask(inputs, new StretchId(5, 0), way, new StretchId(to, 0), land);
                Assert.That(asked.Answer.Refusal, Is.Null, $"{rigName} {way} onto {to}");
                Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
                Assert.That(asked.Answer.PlainLength, Is.EqualTo(TurnJudge.PlainTurnLength(rig.Radius, rig.Width)).Within(1e-9), "the planner's plain turn is the judge's");
                // The judge leaves out the path's last metres, where it is already within its tolerance of the pass
                // landed on (a hard fence's turn comes onto it in a flat curve).
                Assert.That(asked.Answer.Length, Is.EqualTo(asked.Verdict.Length).Within(2.5), "the length it says is the length the judge measures");
                // The square end leaves no room beyond the pass, so a turn that swings out first is a little longer than the plain one.
                Assert.That(asked.Answer.Length, Is.LessThan(asked.Answer.PlainLength * 1.25 + 2), $"{rigName} {way} onto {to}");
                Assert.That(asked.Answer.Report.FoundAt, Is.LessThan(120), "found among the first poses, on the pass");
                Assert.That(asked.Answer.Lands, Is.EqualTo(new StretchId(to, 0)));
                // The path begins on the pass where it says it leaves it, and ends where it says it lands.
                var leaves = asked.Table.PointOn(5, asked.Answer.LeavesAt, way); var lands = asked.Table.PointOn(to, asked.Answer.LandsAt, land);
                Assert.That(GeometryMath.Distance(asked.Answer.Path![0], leaves), Is.LessThan(0.01));
                Assert.That(GeometryMath.Distance(asked.Answer.Path[^1], lands), Is.LessThan(0.06));
                Assert.That(Math.Abs(Math.IEEERemainder(asked.Answer.Path[^1].Heading - lands.Heading, 2 * Math.PI)), Is.LessThan(0.011));
            }
    }

    [Test]
    public void A_trailed_tool_is_carried_round_the_turn_beside_a_hard_fence()
    {
        var tool = new ToolGeometry(ToolMount.Trailing, 12, 0, -0.8, 4, 1.5, 0, 0);
        var asked = Ask(Box(tool, 8, 3, hard: true), new StretchId(5, 0), Along.WithTrack, new StretchId(6, 0), Along.AgainstTrack);
        Assert.That(asked.Answer.Refusal, Is.Null);
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
        // The judge puts the tool where the app's own drawing of it does, on this path.
        Assert.That(asked.Verdict.MinImplementFence, Is.GreaterThan(3 - TurnJudge.Tolerance));
    }

    [Test]
    public void A_pass_that_meets_an_obstacle_is_turned_round_it_onto_the_same_pass()
    {
        // A 10 m square in the way of pass 5 (its line is at 20 + 5.5 x 6 = 53 m east).
        var obstacle = Ring((48, 145), (58, 145), (58, 155), (48, 155));
        var inputs = Box(Rear6, 6, 2, obstacles: new[] { obstacle });
        var asked = Ask(inputs, new StretchId(5, 0), Along.WithTrack, new StretchId(5, 1), Along.WithTrack);
        Assert.That(asked.Answer.Refusal, Is.Null);
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
        Assert.That(asked.Verdict.MinObstacle, Is.GreaterThan(2 - TurnJudge.Tolerance));
        Assert.That(asked.Answer.Lands, Is.EqualTo(new StretchId(5, 1)));
        Assert.That(asked.Answer.LandsAt, Is.GreaterThan(155 - 50), "beyond the obstacle (an AB line is measured from abreast of A, 50 m north)");
    }

    // ── Round an obstacle ───────────────────────────────────────────────────────────────────────

    /// <summary>A test field of 6 ha with an obstacle of 0.23 ha near its north-west corner (a bug report of 14 Dec
    /// 2026): the passes run west and nine of them meet the obstacle, with 44 to 50 m of each left west of it. A 4 m
    /// mounted tool, radius 8 m, 2 m from the boundary, a settling distance of 20 m.</summary>
    private static PlannerInputs ObstacleByTheCorner() => new(
        new PlannerField(Ring(
                (-241.58300000052466, 182.91599999963788),
                (-298.0569999996606, 89.33799999986378),
                (-305.6820000001906, -19.05799999993806),
                (39.01900000003203, -7.6850000001329235),
                (60.317000000267385, 156.51499999984287)), false,
            new[] { Ring(
                (-213.66600000054513, 153.1380000002834),
                (-219.00100000002908, 123.66499999991706),
                (-189.14300000059546, 108.62700000015414),
                (-149.58199999979612, 116.05299999993981),
                (-165.3599999997865, 152.61299999998414)) }),
        new PlannerTrack(new List<Vec3> {
            new(110.12690429624266, 152.1591494425225, 4.79961656350262),
            new(-291.39290429541956, 187.27185055695824, 4.79961656350262) }),
        new PlannerRig(new ToolGeometry(ToolMount.RearFixed, 4, 0, -1.8, 2.5, 0, 3), PassSpacing: 4),
        new TurnSettings(8, 2, 400, 20));

    private static double TurnedDegrees(IReadOnlyList<Vec3> path)
    {
        double turned = 0;
        for (int i = 1; i < path.Count; i++) turned += Math.Abs(Math.IEEERemainder(path[i].Heading - path[i - 1].Heading, 2 * Math.PI));
        return turned * 180 / Math.PI;
    }

    [Test]
    public void The_way_round_an_obstacle_has_no_loop_in_it([Range(-18, -6)] int pass, [Values] Along way)
    {
        // Up beside the obstacle, along it and down again is four bends of a quarter turn at the most. The way round
        // for passes -10 and -9 driven west came down onto the pass by a loop: 505 and 477 degrees, where the same
        // passes driven east turn 290 and 277.
        var inputs = ObstacleByTheCorner();
        var from = new StretchId(pass, way == Along.WithTrack ? 0 : 1); var to = new StretchId(pass, way == Along.WithTrack ? 1 : 0);
        var asked = Ask(inputs, from, way, to, way);
        Assert.That(asked.Answer.Refusal, Is.Null, asked.Answer.Refusal?.Sentence());
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
        Console.WriteLine(F($"pass {pass} {way}: {asked.Answer.Length:F0} m, turns {TurnedDegrees(asked.Answer.Path!):F0} degrees"));
        Assert.That(TurnedDegrees(asked.Answer.Path!), Is.LessThanOrEqualTo(360), "four quarter bends at the most");
    }

    [Test]
    public void The_way_round_an_obstacle_works_the_stretch_up_to_it([Range(-18, -7)] int pass, [Values] Along way)
    {
        // The way round left the 47 to 50 m stretches west of the obstacle 33 to 36 m before their end on passes -14,
        // -13 and -12 driven east, on a diagonal to the north of the obstacle: seven tenths of each unworked, and no
        // other pass works that ground. The room a bend needs is given up, twice the radius, and no more where it
        // leaves; it lands within the settling distance.
        // (Pass -6 only meets the obstacle's corner, 11 m of it: stepping round that takes 25 m of one stretch or the other.)
        var inputs = ObstacleByTheCorner();
        var from = new StretchId(pass, way == Along.WithTrack ? 0 : 1); var to = new StretchId(pass, way == Along.WithTrack ? 1 : 0);
        var asked = Ask(inputs, from, way, to, way);
        Assert.That(asked.Answer.Refusal, Is.Null, asked.Answer.Refusal?.Sentence());
        var a = asked.Table.Stretches(pass)[from.Index]; var b = asked.Table.Stretches(pass)[to.Index];
        double left = Math.Abs(a.Exit(way) - asked.Answer.LeavesAt), landed = Math.Abs(asked.Answer.LandsAt - b.Entry(way));
        Console.WriteLine(F($"pass {pass} {way}: leaves {left:F1} m before the end of its stretch, lands {landed:F1} m into the next"));
        Assert.That(left, Is.LessThanOrEqualTo(16), "of the stretch left");
        Assert.That(landed, Is.LessThanOrEqualTo(20), "of the stretch landed on: the settling distance");
    }

    [Test]
    public void The_way_round_an_obstacle_is_the_short_one_whichever_way_the_pass_is_driven([Range(-18, -6)] int pass)
    {
        // A metre of turn near the fence costs a third of one in the body of the field, so a turn is made at the
        // edge. The north side of this obstacle is within that band of the fence: pass -15 driven west went 151 m
        // round the north of it where the same pass driven east goes 96 m round its south corner, and passes -14 and
        // -13 went north too, 136 and 133 m (a bug report of 15 Dec 2026). Round an obstacle every metre costs alike.
        var inputs = ObstacleByTheCorner();
        var west = Ask(inputs, new StretchId(pass, 0), Along.WithTrack, new StretchId(pass, 1), Along.WithTrack);
        var east = Ask(inputs, new StretchId(pass, 1), Along.AgainstTrack, new StretchId(pass, 0), Along.AgainstTrack);
        Assert.That(west.Answer.Refusal, Is.Null, west.Answer.Refusal?.Sentence());
        Assert.That(east.Answer.Refusal, Is.Null, east.Answer.Refusal?.Sentence());
        Console.WriteLine(F($"pass {pass}: {west.Answer.Length:F0} m driven west, {east.Answer.Length:F0} m driven east"));
        Assert.That(west.Answer.Length, Is.EqualTo(east.Answer.Length).Within(10).Percent, "the same obstacle, the same way round");
        if (pass == -15) Assert.That(west.Answer.Length, Is.LessThan(110), "round the south corner");
    }

    [Test]
    public void The_ways_round_one_obstacle_are_on_one_line([Values] Along way)
    {
        // Thirteen passes are cut by this obstacle, and each way round was searched on its own: beside the obstacle
        // their lines lay metres apart, one cutting back to its pass sooner than the next (a bug report of 15 Dec
        // 2026: "cut back a little closer on 14L, went in between 15L and 14L on 13L"). A pass follows the line of
        // the pass beside it whose gap is wider, with its own curves onto it and off it. Since #1309 the line is the
        // obstacle's outline where that is worth it: each pass has its own curve onto it and off it, so the measure
        // is the share of a way round within half a metre of the one beside it.
        var inputs = ObstacleByTheCorner();
        var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
        var search = new TurnSearch(table); var judge = new TurnJudge(inputs);
        var paths = new Dictionary<int, IReadOnlyList<Vec3>>();
        for (int pass = -18; pass <= -6; pass++)
        {
            var st = table.Stretches(pass);
            var (from, to) = way == Along.WithTrack ? (st[0], st[1]) : (st[1], st[0]);
            var answer = search.Find(from, way, null, to, way);
            Assert.That(answer.Refusal, Is.Null, answer.Refusal?.Sentence());
            var verdict = judge.Judge(new JudgedTurn(answer.Path!, pass, way, pass, way, table.PointOn(pass, from.Exit(way) - (int)way * Math.Min(60, from.Length), way)));
            Assert.That(verdict.Clean, Is.True, F($"pass {pass}: {verdict}"));
            paths[pass] = answer.Path!;
        }
        // How much of a way round lies on the line of a pass beside it, to half a metre.
        double Shared(int pass)
        {
            int on = 0;
            foreach (var p in paths[pass])
                if (new[] { pass - 1, pass + 1 }.Any(n => paths.TryGetValue(n, out var other) && other.Any(q => GeometryMath.Distance(p, q) < 0.5))) on++;
            return (double)on / paths[pass].Count;
        }
        var shares = paths.Keys.OrderBy(k => k).Select(k => (Pass: k, Share: Shared(k))).ToList();
        Console.WriteLine(string.Join("  ", shares.Select(x => F($"{x.Pass}: {x.Share * 100:F0} %"))));
        // The passes at the two edges of the obstacle only clip a corner of it, and where the ways round part to
        // the two sides of it a pass has its own line.
        Assert.That(shares.Count(x => x.Share >= 0.75), Is.GreaterThanOrEqualTo(10), "of the thirteen ways round, on a line shared");
    }

    /// <summary>A field 700 by 1000 m with an AB line north along its west side and a long-tipped obstacle its passes
    /// cut on the slant: a 16 m trailed tool, radius 8 m, 2 m from the boundary.</summary>
    private static PlannerInputs LongTip() => new(
        new PlannerField(Ring((0, 0), (700, 0), (700, 1000), (0, 1000)), false,
            new[] { Ring((300, 700), (420, 560), (320, 470), (250, 250), (180, 520)) }),
        new PlannerTrack(new List<Vec3> { new(20, 50, 0), new(20, 150, 0) }),
        new PlannerRig(new ToolGeometry(ToolMount.Trailing, 16, 0, -1.8, 2.5, 0, 0, 0), PassSpacing: 16),
        new TurnSettings(8, 2, 400, 20));

    /// <summary>The same with the obstacle leant 60 m east.</summary>
    private static PlannerInputs Leaning() => LongTip() with
    {
        Field = new PlannerField(Ring((0, 0), (700, 0), (700, 1000), (0, 1000)), false,
            new[] { Ring((360, 700), (480, 560), (350, 470), (280, 250), (210, 520)) }),
    };

    private static double FromObstacle(IReadOnlyList<Vec2> ob, Vec3 p)
    {
        double best = double.MaxValue;
        for (int i = 0; i < ob.Count; i++)
        {
            var a = ob[i]; var b = ob[(i + 1) % ob.Count];
            double dx = b.Easting - a.Easting, dy = b.Northing - a.Northing;
            double t = Math.Clamp(((p.Easting - a.Easting) * dx + (p.Northing - a.Northing) * dy) / (dx * dx + dy * dy), 0, 1);
            best = Math.Min(best, Math.Sqrt(Math.Pow(p.Easting - a.Easting - t * dx, 2) + Math.Pow(p.Northing - a.Northing - t * dy, 2)));
        }
        return best;
    }

    [Test]
    public void A_way_round_takes_the_line_the_other_way_of_driving_found()
    {
        // Each way of driving searches its own way round, and one may miss what the other found: round the long tip
        // of an obstacle the pass driven against the track kept 10 m off it and the same pass driven back swung 70 m
        // out, 354 m where the line back was 334 m (a bug report of 24 Dec 2026: "it made the first pass OK but then
        // didn't keep using it"). The way round takes the other way's line driven backwards where that is the cheaper.
        // Joining it, the cheapest way off the line did not fit the trailed tool, swung from the bend before, and the
        // line was given up where a way off it further along fits.
        var inputs = LongTip();
        var obstacle = inputs.Field.Obstacles[0];
        var with = Ask(inputs, new StretchId(13, 0), Along.WithTrack, new StretchId(13, 1), Along.WithTrack);
        var against = Ask(inputs, new StretchId(13, 1), Along.AgainstTrack, new StretchId(13, 0), Along.AgainstTrack);
        Assert.That(with.Answer.Refusal, Is.Null, with.Answer.Refusal?.Sentence());
        Assert.That(against.Answer.Refusal, Is.Null, against.Answer.Refusal?.Sentence());
        Assert.That(with.Verdict!.Clean, Is.True, with.Verdict.ToString());
        double outWith = with.Answer.Path!.Max(p => FromObstacle(obstacle, p)), outAgainst = against.Answer.Path!.Max(p => FromObstacle(obstacle, p));
        Console.WriteLine(F($"with the track {with.Answer.Length:F0} m, at most {outWith:F1} m out; against it {against.Answer.Length:F0} m, {outAgainst:F1} m out"));
        Assert.That(outWith, Is.LessThan(outAgainst + 2), "the same line beside the obstacle");
        Assert.That(with.Answer.Length, Is.LessThan(against.Answer.Length * 1.02));
    }

    [Test]
    public void A_kept_line_is_joined_where_its_cheapest_way_on_and_off_does_not_fit()
    {
        // The same obstacle leant 60 m east: the pass driven against the track has a shorter way round on its
        // neighbour's line than its own, but the cheapest way onto and off that line does not fit the trailed tool.
        // The next cheapest that fits is taken, not the line given up (a bug report of 24 Dec 2026).
        var lean = Leaning();
        var obstacle = lean.Field.Obstacles[0];
        var kept = Ask(lean, new StretchId(13, 1), Along.AgainstTrack, new StretchId(13, 0), Along.AgainstTrack);
        var alone = Ask(lean with { Search = lean.Search with { KeptLines = false } },
            new StretchId(13, 1), Along.AgainstTrack, new StretchId(13, 0), Along.AgainstTrack);
        Assert.That(kept.Answer.Refusal, Is.Null, kept.Answer.Refusal?.Sentence());
        Assert.That(kept.Verdict!.Clean, Is.True, kept.Verdict.ToString());
        double outKept = kept.Answer.Path!.Max(p => FromObstacle(obstacle, p)), outAlone = alone.Answer.Path!.Max(p => FromObstacle(obstacle, p));
        Console.WriteLine(F($"on the line {kept.Answer.Length:F0} m, at most {outKept:F1} m out; its own {alone.Answer.Length:F0} m, {outAlone:F1} m out"));
        Assert.That(kept.Answer.Length, Is.LessThan(alone.Answer.Length - 2), "the line beside, not its own way round");
    }

    [Test]
    public void A_way_round_takes_the_other_ways_line_moved_off_a_corner_it_clips()
    {
        // Pass 15 has the widest gap the turn limit allows. Driven against the track its way round keeps 12 m off the
        // obstacle; driven back, that line takes the trailed tool a metre too near the corner it swings round, and the
        // search's own ran a straight chord 35 m out, 393 m where a line 2 m wider is 387 m. The passes before it follow
        // that chord, pass 13 219 m where its own is 209 m. The line driven backwards is tried moved off to each side.
        var lean = Leaning();
        var obstacle = lean.Field.Obstacles[0];
        double Out(Asked a) => a.Answer.Path!.Max(p => FromObstacle(obstacle, p));
        var with = Ask(lean, new StretchId(15, 0), Along.WithTrack, new StretchId(15, 1), Along.WithTrack);
        var against = Ask(lean, new StretchId(15, 1), Along.AgainstTrack, new StretchId(15, 0), Along.AgainstTrack);
        var thirteen = Ask(lean, new StretchId(13, 0), Along.WithTrack, new StretchId(13, 1), Along.WithTrack);
        foreach (var a in new[] { with, against, thirteen })
        {
            Assert.That(a.Answer.Refusal, Is.Null, a.Answer.Refusal?.Sentence());
            Assert.That(a.Verdict!.Clean, Is.True, a.Verdict.ToString());
        }
        Console.WriteLine(F($"pass 15 with the track {with.Answer.Length:F0} m, at most {Out(with):F1} m out; against it {against.Answer.Length:F0} m, {Out(against):F1} m out; pass 13 {thirteen.Answer.Length:F0} m, {Out(thirteen):F1} m out"));
        Assert.That(Out(with), Is.LessThan(Out(against) + 5), "pass 15 on the line beside the obstacle");
        Assert.That(Out(thirteen), Is.LessThan(Out(against) + 5), "pass 13 on it too");
        Assert.That(with.Answer.Length, Is.LessThan(390));
    }

    /// <summary>The two obstacles of a bug report of 30 Dec 2026 (#1309) in a field of 1400 by 1030 m, the AB line
    /// 23.4 degrees east of north with pass 5 where it was driven: a 16 m trailed tool, radius 8 m, 2 m from the
    /// boundary. Pass 5 is the first the western obstacle cuts, passes 22 and 23 go round the eastern one's long tip.</summary>
    private static PlannerInputs TwoObstacles()
    {
        const double heading = 0.4085112943383336;
        // Pass 5 runs through (309.66, 380.03); pass 0 is half a pass to the right of the line.
        double e = 309.66 - 88 * Math.Cos(heading), n = 380.03 + 88 * Math.Sin(heading);
        return new(
            new PlannerField(Ring((-300, -80), (1100, -80), (1100, 950), (-300, 950)), false, new[]
            {
                Ring((301.61, 477.70), (282.32, 393.46), (366.77, 370.04), (450.30, 403.41), (450.11, 501.57)),
                Ring((630.60, 353.69), (567.34, 444.80), (484.75, 310.80), (552.64, 133.43), (575.51, 283.31), (603.06, 318.50)),
            }),
            new PlannerTrack(new List<Vec3> { new(e, n, heading), new(e + 100 * Math.Sin(heading), n + 100 * Math.Cos(heading), heading) }),
            new PlannerRig(new ToolGeometry(ToolMount.Trailing, 16, 0, -1.8, 2.5, 0, 0, 0), PassSpacing: 16),
            new TurnSettings(8, 2, 400, 20));
    }

    [Test]
    public void A_way_round_comes_back_onto_the_pass_where_the_work_starts_whichever_way_it_is_driven()
    {
        // Pass 5 driven with the track came back onto the pass 8 m after the obstacle. Driven against it the search
        // found nothing in its poses, the way round was the other way's line backwards, and that came back 60 m late:
        // a strip 60 m by 16 m left unworked beside the obstacle (#1309). Along the obstacle's outline either way
        // comes back within the landing room.
        var inputs = TwoObstacles();
        var with = Ask(inputs, new StretchId(5, 0), Along.WithTrack, new StretchId(5, 1), Along.WithTrack);
        var against = Ask(inputs, new StretchId(5, 1), Along.AgainstTrack, new StretchId(5, 0), Along.AgainstTrack);
        Assert.That(with.Answer.Refusal, Is.Null, with.Answer.Refusal?.Sentence());
        Assert.That(against.Answer.Refusal, Is.Null, against.Answer.Refusal?.Sentence());
        Assert.That(with.Verdict!.Clean, Is.True, with.Verdict.ToString());
        Assert.That(against.Verdict!.Clean, Is.True, against.Verdict.ToString());
        var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
        var st = table.Stretches(5);
        double lateWith = with.Answer.LandsAt - st[1].From, lateAgainst = st[0].To - against.Answer.LandsAt;
        Console.WriteLine(F($"with the track {with.Answer.Length:F0} m, back on the pass {lateWith:F1} m late; against it {against.Answer.Length:F0} m, {lateAgainst:F1} m late"));
        Assert.That(lateWith, Is.LessThanOrEqualTo(inputs.Settings.LandingRoom));
        Assert.That(lateAgainst, Is.LessThanOrEqualTo(inputs.Settings.LandingRoom));
        Assert.That(against.Answer.Length, Is.LessThan(with.Answer.Length * 1.05), "the same way round, driven back");
    }

    [Test]
    public void A_way_round_keeps_to_the_obstacle()
    {
        // Round the eastern obstacle's long tip the search's own way round ran up to 70 m off it, 391 m and 349 m,
        // where with the passes 0.4 m over it had kept within 30 m at 383 m and 340 m: which of the two a search
        // finds is its luck, and the passes beside follow it (#1309). The obstacle's outline is the line, for every
        // pass and either way of driving.
        var inputs = TwoObstacles();
        var obstacle = inputs.Field.Obstacles[1];
        foreach (int pass in new[] { 22, 23 })
        {
            var with = Ask(inputs, new StretchId(pass, 0), Along.WithTrack, new StretchId(pass, 1), Along.WithTrack);
            var against = Ask(inputs, new StretchId(pass, 1), Along.AgainstTrack, new StretchId(pass, 0), Along.AgainstTrack);
            foreach (var (name, asked) in new[] { ("with the track", with), ("against it", against) })
            {
                Assert.That(asked.Answer.Refusal, Is.Null, F($"pass {pass} {name}: ") + asked.Answer.Refusal?.Sentence());
                Assert.That(asked.Verdict!.Clean, Is.True, F($"pass {pass} {name}: ") + asked.Verdict);
                double farthest = asked.Answer.Path!.Max(p => FromObstacle(obstacle, p));
                Console.WriteLine(F($"pass {pass} {name}: {asked.Answer.Length:F0} m, at most {farthest:F1} m from the obstacle"));
                Assert.That(farthest, Is.LessThan(30), F($"pass {pass} {name}"));
            }
        }
    }

    [Test]
    public void A_tractor_waiting_on_a_way_round_does_not_wait_for_the_passes_beside_it()
    {
        // A way round follows the line of the pass beside it, which follows the next: the first asked at an obstacle
        // would wait for a search a pass (over the corpus up to 35 s where the longest wait was 4 s). Asked by the
        // drive, with the table not yet filled, it is the pass's own search and nothing more; once the line beside
        // it is known (the filling, with nothing waiting on it) the turn is on that line.
        var inputs = ObstacleByTheCorner();
        var alone = TurnPlanner.Make(inputs with { Search = inputs.Search with { KeptLines = false } });
        var planner = TurnPlanner.Make(inputs);
        // Pass -14 is one the obstacle's outline is not worth taking for (#1309): it follows the pass beside it.
        var request = new TurnRequest(new StretchId(-14, 0), Along.WithTrack, new StretchId(-14, 1), Along.WithTrack);
        var own = alone.Turn(request);

        var asked = planner.Turns.Search(request);
        Assert.That(asked.Path, Is.EqualTo(own.Path), "the pass's own way round");
        Assert.That(asked.Report.Poses, Is.EqualTo(own.Report.Poses), "and no other pass searched");
        Assert.That(planner.Settled(request), Is.False);

        var settled = planner.Turn(request);
        Assert.That(planner.Settled(request), Is.True);
        Assert.That(settled.Path, Is.Not.EqualTo(own.Path), "on the line of the pass beside it");
        Assert.That(planner.Turns.Search(request).Path, Is.EqualTo(settled.Path), "asked again: the line now known");
        Assert.That(planner.Turns.Lookup(request)?.Path, Is.EqualTo(settled.Path), "and kept as the end's turn");
    }

    [Test]
    public void A_tractor_waiting_on_a_way_round_along_the_outline_has_it_at_once()
    {
        // The outline is the obstacle's and needs no other pass searched: asked by the drive with the table not yet
        // filled, the way round is on it already and is the end's turn.
        var inputs = ObstacleByTheCorner();
        var planner = TurnPlanner.Make(inputs);
        var request = new TurnRequest(new StretchId(-9, 0), Along.WithTrack, new StretchId(-9, 1), Along.WithTrack);
        var asked = planner.Turns.Search(request);
        Assert.That(asked.Refusal, Is.Null, asked.Refusal?.Sentence());
        Assert.That(planner.Settled(request), Is.True);
        Assert.That(planner.Turn(request).Path, Is.EqualTo(asked.Path));
        var own = TurnPlanner.Make(inputs with { Search = inputs.Search with { KeptLines = false } }).Turn(request);
        Assert.That(asked.Path, Is.Not.EqualTo(own.Path), "on the outline, not the search's own line");
        Assert.That(asked.Report.Poses, Is.EqualTo(own.Report.Poses), "and no other pass searched");
    }

    [Test]
    public void A_pass_along_the_turn_line_is_in_the_field_and_is_turned_onto([Values] Along way)
    {
        // The track is an edge of the field and the tool 4 m: pass -1 is 2 m in from the fence, and so is the turn
        // line. The pass read a centimetre or two outside it nearly all its length: 0.8 m of 300 m was a stretch,
        // "the next pass has only 1 m in the field at this end", and the pass along the edge was left unworked for
        // the pass 19 further on (a bug report of 15 Dec 2026).
        var inputs = ObstacleByTheCorner();
        var asked = Ask(inputs, new StretchId(-2, 0), way, new StretchId(-1, 0), way == Along.WithTrack ? Along.AgainstTrack : Along.WithTrack);
        var edge = asked.Table.Stretches(-1);
        Assert.That(edge, Has.Count.EqualTo(1));
        Assert.That(edge[0].Length, Is.GreaterThan(290), "the pass along the edge, from one end of the field to the other");
        Assert.That(asked.Answer.Refusal, Is.Null, asked.Answer.Refusal?.Sentence());
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
    }

    // ── The same question, the same answer ──────────────────────────────────────────────────────

    [Test]
    public void The_same_question_has_the_same_answer_asked_again_and_asked_by_two_at_once()
    {
        var inputs = Harness("Olival", 0);
        var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
        var search = new TurnSearch(table);
        var from = table.Stretches(3)[0]; var to = table.Stretches(4)[0];
        TurnAnswer One() => search.Find(from, Along.AgainstTrack, from.From + 60, to, Along.WithTrack);
        var first = One();
        var others = new TurnAnswer[8];
        Parallel.For(0, others.Length, i => others[i] = One());
        // Another planner made from the same inputs answers the same too.
        var again = new TurnSearch(PassTable.Build(inputs, AllowedArea.Build(inputs.Field))).Find(from, Along.AgainstTrack, from.From + 60, to, Along.WithTrack);
        foreach (var other in others.Append(again))
        {
            Assert.That(other.Report, Is.EqualTo(first.Report));
            Assert.That(other.Path, Is.EqualTo(first.Path));
        }
    }

    // ── The two long turns of the round of 4 December 2026 ──────────────────────────────────────

    [Test]
    public void Olival_pass_3_onto_4_is_long_because_pass_4_begins_85_m_further_back()
    {
        // The round: "a 133 m turn onto the neighbouring pass (16 m the wrong way, then 85 m across worked ground)".
        var asked = Ask(Harness("Olival", 0), new StretchId(3, 0), Along.AgainstTrack, new StretchId(4, 0), Along.WithTrack);
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
        Assert.That(asked.Answer.Length, Is.InRange(110, 125));
        Assert.That(asked.Verdict.TimesPlain, Is.GreaterThan(2), "the judge shows such a turn without a harness");
        // The fence runs beside pass 3 to its end, 2 m off: beside that end pass 4's line is outside the field, and
        // pass 4 begins where the fence steps back. From the end of pass 3 to the first place on pass 4 is 85 m in a
        // straight line; no turn between the two is shorter, and half a circle (25 m) must be turned first.
        var end3 = asked.Table.PointOn(3, asked.Table.Stretches(3)[0].From, Along.AgainstTrack);
        var start4 = asked.Table.PointOn(4, asked.Table.Stretches(4)[0].From, Along.WithTrack);
        Assert.That(GeometryMath.Distance(end3, start4), Is.InRange(80, 90));
        var beside = asked.Table.PointOn(4, asked.Table.Stretches(3)[0].From, Along.WithTrack);
        Assert.That(new TurnJudge(asked.Table.Inputs).FenceDistance(beside.Easting, beside.Northing), Is.LessThan(0), "pass 4 beside the end of pass 3 is outside the fence");
        Assert.That(asked.Answer.Length, Is.LessThan(Math.PI * 8 + GeometryMath.Distance(end3, start4) + 10), "half a circle and the way there: no longer than it must be");
        // The pass is worked to its end first: a turn begun 85 m earlier, as the present method's, would be 74 m.
        Assert.That(Math.Abs(asked.Answer.LeavesAt - asked.Table.Stretches(3)[0].From), Is.LessThan(2));
    }

    /// <summary>How far a path turns the tractor in all, radians, either way counted alike.</summary>
    private static double Turning(IReadOnlyList<Vec3> path)
    {
        double turned = 0;
        for (int i = 1; i < path.Count; i++) turned += Math.Abs(Math.IEEERemainder(path[i].Heading - path[i - 1].Heading, 2 * Math.PI));
        return turned;
    }

    [Test]
    public void Quinta_Torta_a_turn_onto_the_next_pass_at_a_slanted_fence_is_the_loop_begun_earlier()
    {
        // The round: "one on another field crosses itself". Passes 8 m apart and a radius of 8 m: the turn is a loop.
        // Where the fence slants across the end there is no room to swing out first on the fence's side at the end
        // of the pass. The search then bent 118 degrees away from the next pass and came 312 round over its own
        // line, which was taken for a keyhole as a driver makes it; no driver does (the test below). The loop of
        // three arcs is the turn, where it fits.
        var asked = Ask(Harness("Quinta Torta", 0), new StretchId(-20, 1), Along.WithTrack, new StretchId(-19, 0), Along.AgainstTrack);
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
        Assert.That(asked.Verdict.CrossesItself, Is.False);
        Assert.That(Turning(asked.Answer.Path!), Is.LessThan(TurnSearch.PlainTurnTurning(8, 8) + 0.05));
        Assert.That(asked.Answer.Length, Is.LessThan(asked.Answer.PlainLength * 1.1));
        // On a square end the same rig turns without crossing.
        var square = Ask(Box(Harness("Olival", 0).Rig.Tool, 8, 2), new StretchId(5, 0), Along.WithTrack, new StretchId(6, 0), Along.AgainstTrack);
        Assert.That(square.Verdict!.CrossesItself, Is.False);
    }

    [Test]
    public void A_turn_turns_no_further_than_the_plain_turn_where_it_fits_earlier_on_the_pass([Values(-2, 0)] int to)
    {
        // A bug report of 10 Dec 2026 (the side bay field on a Pi 4B: an 8 m tool, a radius of 8 m, 2 m from the
        // fence, which slants across this end). The turn from pass -1 onto pass -2, on the right, left the pass 3 m
        // before its end, went 290 degrees round to the left and then 110 to the right (400 in all; the loop of
        // three arcs turns 346): the cheapest, as it gave up the least of the two passes, and a turn no driver
        // makes. Onto pass 0 it was 118 one way, 312 the other and 14 back.
        var asked = Ask(Harness("G04 sidebay", 0), new StretchId(-1, 0), Along.AgainstTrack, new StretchId(to, 0), Along.WithTrack);
        Assert.That(asked.Answer.Refusal, Is.Null);
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
        Assert.That(Turning(asked.Answer.Path!), Is.LessThan(TurnSearch.PlainTurnTurning(8, 8) + 0.05));
        Assert.That(asked.Answer.Length, Is.LessThan(asked.Answer.PlainLength * 1.1));
    }

    [Test]
    public void A_turn_turns_no_further_than_the_plain_turn_at_a_smaller_radius_too([Values(3, 4, 5)] int from)
    {
        // The same field driven again that evening with the radius at 6 m, in its far bay (the second stretch of
        // each pass), where the fence slants across the ends. Onto the next pass the turn left 3 m before the end,
        // bent 91 degrees towards the next pass, went 7 m along the fence and came 271 round the other way: 362
        // degrees and 46 m, the loop of three arcs there turning 314 in 33 m. The cost of the excess was counted
        // by the metre of bend, so the same angle cost less at a smaller radius: 5 m of bend here against 7.5 m at
        // a radius of 8, and the turn that throws the operator left and right was the cheapest again.
        var inputs = Harness("G04 sidebay", 0);
        inputs = inputs with { Settings = inputs.Settings with { Radius = 6 } };
        var asked = Ask(inputs, new StretchId(from, 1), Along.AgainstTrack, new StretchId(from + 1, 1), Along.WithTrack);
        Assert.That(asked.Answer.Refusal, Is.Null);
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
        Assert.That(Turning(asked.Answer.Path!), Is.LessThan(TurnSearch.PlainTurnTurning(6, 8) + 0.05));
        Assert.That(asked.Answer.Length, Is.LessThan(asked.Answer.PlainLength * 1.1));
    }

    /// <summary>How far a path turns the tractor away from where the turn takes it (from its heading to the opposite
    /// one, by the left or by the right), at either end, radians: the swing out.</summary>
    private static double SwingOut(IReadOnlyList<Vec3> path)
    {
        double th = 0, lo = 0, hi = 0;
        for (int i = 1; i < path.Count; i++)
        {
            th += Math.IEEERemainder(path[i].Heading - path[i - 1].Heading, 2 * Math.PI);
            lo = Math.Min(lo, th); hi = Math.Max(hi, th);
        }
        return Math.Min(Math.Max(-lo, hi - Math.PI), Math.Max(hi, -lo - Math.PI));
    }

    [Test]
    public void A_turn_swings_out_no_further_than_a_driver_does([Values] Along way, [Values(5000, 200000)] int poses)
    {
        // The same drive (the maintainer, 2026-12-11): pass -3 has 11 m in the far bay, too short for the loop to
        // begin earlier, and the turn onto the next pass swung 103 degrees one way and came 283 round the other
        // (the other way along it, 67 and 247, over the pass it lands on). "This should be considered a fail and
        // be a handback. Making long turns in one direction and then back the other way is very uncomfortable for
        // a human operator." And of the turns that curl: "not realistic: I don't know anyone who does them when
        // driving by hand. If it gets that tight folks usually change to skip passes." The loop here swings out
        // 34 degrees each side; a turn may swing 30 more, and what swings further is no turn.
        var inputs = Harness("G04 sidebay", 0);
        inputs = inputs with { Settings = inputs.Settings with { Radius = 6 } };
        var land = way == Along.WithTrack ? Along.AgainstTrack : Along.WithTrack;
        var asked = Ask(inputs, new StretchId(-3, 1), way, new StretchId(-2, 1), land, maxPoses: poses);
        double plainSwing = (TurnSearch.PlainTurnTurning(6, 8) - Math.PI) / 4;
        Assert.That(plainSwing * 180 / Math.PI, Is.EqualTo(33.6).Within(0.1));
        if (asked.Answer.Path == null) { Assert.That(asked.Answer.Refusal!.Reason, Is.AnyOf(RefusalReason.BudgetSpent, RefusalReason.NoTurnADriverMakes)); return; }
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
        Assert.That(SwingOut(asked.Answer.Path), Is.LessThan(plainSwing + inputs.Search.MostSwingOut + 0.02));
    }

    /// <summary>How many times a path goes from bending one way to bending the other (a straight between the two or
    /// not): a plain turn onto the next pass does once or not at all, a wave at every crest.</summary>
    private static int ChangesOfHand(IReadOnlyList<Vec3> path)
    {
        int hand = 0, changes = 0;
        for (int i = 1; i < path.Count; i++)
        {
            double bend = Math.IEEERemainder(path[i].Heading - path[i - 1].Heading, 2 * Math.PI);
            if (Math.Abs(bend) < 1e-6) continue;
            if (hand != 0 && Math.Sign(bend) != hand) changes++;
            hand = Math.Sign(bend);
        }
        return changes;
    }

    [Test]
    public void A_turn_that_goes_along_a_fence_goes_straight_along_it()
    {
        // The maintainer's drive of 2026-12-11 on this field, radius 6: "The turn to reach the other bay has a
        // strange wave in it on one but straight on the other leg." The turn from pass 3 goes right, along the
        // fence to the corner, left round it, up the other bay and right onto pass 2. The leg along the fence was
        // the search's own steps (1.5 m, each straight or at the tightest bend): eight bends of 14 degrees, left
        // and right in turn, where a driver goes straight; the other leg was one direct curve. A driver changes
        // hand twice on this turn.
        var inputs = Harness("G04 sidebay", 0);
        inputs = inputs with { Settings = inputs.Settings with { Radius = 6 } };
        var asked = Ask(inputs, new StretchId(3, 0), Along.WithTrack, new StretchId(2, 1), Along.AgainstTrack);
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
        Assert.That(ChangesOfHand(asked.Answer.Path!), Is.EqualTo(2));
        // Right off the pass and left round the corner, a quarter turn each at the most, and round onto the pass:
        // 328 degrees. The wave turned 446. A turn this far (206 m) is found by the weighted way
        // (SearchOptions.FarWayWeight) and is not the cheapest to the metre: 207 m, turning 340 degrees.
        Assert.That(Turning(asked.Answer.Path!) * 180 / Math.PI, Is.LessThan(360));
    }

    [Test]
    public void A_turn_leaves_the_pass_where_its_line_does()
    {
        // A pass 3 m from the next at a radius of 6: the turn is a loop, begun where it fits before the fence. The
        // search's steps made it a bend of 14 degrees left 12 m before the end, 32 right and 274 round; straightened,
        // the first 8 m of that are a straight run along the pass, and the turn is the loop: 255 degrees left and
        // 77 right onto the pass. It leaves the pass where the loop begins (the pass is worked to there, 8 m
        // further), and its length is the loop's.
        var inputs = PlannerCorpus.AllCases().First(c => c.Id.StartsWith("I13 blob|AB 127 deg|3m-r6|soft")).Inputs;
        var asked = Ask(inputs, new StretchId(33, 0), Along.WithTrack, new StretchId(32, 0), Along.AgainstTrack);
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
        Assert.That(ChangesOfHand(asked.Answer.Path!), Is.EqualTo(1));
        Assert.That(asked.Table.Stretches(33)[0].Exit(Along.WithTrack) - asked.Answer.LeavesAt, Is.InRange(0, 5), "left 12 m before the end, with the run along the pass counted as turn");
        var first = asked.Answer.Path![0]; var on = asked.Table.PointOn(33, asked.Answer.LeavesAt, Along.WithTrack);
        Assert.That(GeometryMath.Distance(first, on), Is.LessThan(0.3), "the turn begins on the pass where it says it leaves it");
        Assert.That(Math.Abs(asked.Answer.Length - asked.Verdict.Length), Is.LessThan(1), "and is as long as the judge measures it");
    }

    [Test]
    public void The_end_of_a_wide_boom_keeps_the_distance_set_from_an_obstacle_between_the_poses_of_a_turn()
    {
        // Tapada da Casa, a 36 m boom at radius 10, 1 m from the boundary, the fence hard (the settings sweep of
        // 10 Dec 2026). The path was looked at every half metre, and on that radius the boom's end goes 1.4 m in a
        // half metre of path: at two poses it was 0.92 m and 0.94 m from an obstacle's corner, between them 0.64 m.
        var field = PlannerCorpus.Field("Tapada da Casa");
        int track = Enumerable.Range(0, field.Tracks.Count).First(i => field.Tracks[i].Name == "1 Principal AB 162 deg");
        var inputs = PlannerCorpus.Inputs(field, track, PlannerCorpus.BigRigs[0], hard: true);
        inputs = inputs with { Settings = inputs.Settings with { DistanceFromBoundary = 1, LandingRoom = 20 } };
        var answer = TurnPlanner.Make(inputs).Turn(new TurnRequest(new StretchId(-1, 0), Along.AgainstTrack, new StretchId(-3, 1), Along.WithTrack));
        Assert.That(answer.Refusal, Is.Null);
        var verdict = new TurnJudge(inputs).Judge(new JudgedTurn(answer.Path!, -1, Along.AgainstTrack, -3, Along.WithTrack));
        Assert.That(verdict.Clean, Is.True, verdict.ToString());
        Assert.That(verdict.MinImplementObstacle, Is.GreaterThan(1 - TurnJudge.Tolerance));
    }

    // ── No turn, and why ────────────────────────────────────────────────────────────────────────

    [Test]
    public void A_turn_longer_than_Max_Turn_Length_is_refused_with_the_length_it_needs()
    {
        // Two squares joined by a neck 12 m wide, and a pass that is cut by the fence between them: the turn from
        // its first stretch onto its second goes through the neck.
        Asked Through(double maxTurn) => Ask(TwoSquares(neck: 12, maxTurn), new StretchId(1, 0), Along.WithTrack, new StretchId(1, 1), Along.WithTrack);

        var free = Through(400);
        Assert.That(free.Answer.Path, Is.Not.Null, free.Answer.Refusal?.Sentence());
        Assert.That(free.Verdict!.Clean, Is.True, free.Verdict.ToString());
        Console.WriteLine(F($"through the neck: {free.Answer.Length:F1} m, {free.Answer.Report}"));

        // A setting under that length: no turn, the reason, the setting and the length the turn needs.
        double under = Math.Floor(free.Answer.Length) - 10;
        var refused = Through(under);
        Assert.That(refused.Answer.Path, Is.Null);
        Assert.That(refused.Answer.Refusal!.Reason, Is.EqualTo(RefusalReason.LongerThanMaxTurnLength));
        Assert.That(refused.Answer.Refusal.Have, Is.EqualTo(under));
        Assert.That(refused.Answer.Refusal.Needed, Is.EqualTo(free.Answer.Length).Within(3));
        Assert.That(refused.Answer.Refusal.Sentence(), Does.Contain(F($"Max Turn Length is {under:F0} m")));

        // Further off in a straight line than the longest turn: said without a search, with that distance.
        var far = Through(15);
        Assert.That(far.Answer.Refusal!.Reason, Is.EqualTo(RefusalReason.LongerThanMaxTurnLength));
        Assert.That(far.Answer.Report, Is.EqualTo(new SearchReport(0, 0, far.Answer.Report.Landings, SearchStop.NotSearched)));
        Assert.That(far.Answer.Refusal.Needed, Is.InRange(20, 30));
    }

    [Test]
    public void A_turn_within_Max_Turn_Length_found_only_with_the_limit_lifted_is_made()
    {
        // #1174 (a tester's field): two parts of 46 x 100 m joined by a neck 10 m wide and 20 m long near the east
        // side, the fence hard, a 6 m implement, Max Turn Length 70 m. From pass 2 onto pass -3 in the north part,
        // the search with the limit stopped some of its looking and found nothing; the one with no limit, asked only
        // to say how long the turn would be, found one of 68 m, and that was refused as longer than 70 m.
        var inputs = new PlannerInputs(
            new PlannerField(Ring((-23, -20), (23, -20), (23, 80), (22, 80), (22, 100), (23, 100), (23, 200), (-23, 200), (-23, 100), (12, 100), (12, 80), (-23, 80)),
                true, Array.Empty<IReadOnlyList<Vec2>>()),
            new PlannerTrack(new List<Vec3> { new(0, 0, 0), new(0, 100, 0) }),
            new PlannerRig(new ToolGeometry(ToolMount.RearFixed, 6, 0, -1.8, 0, 0, 0), 6),
            new TurnSettings(8, 2, 70, 20));
        var asked = Ask(inputs, new StretchId(2, 0), Along.WithTrack, new StretchId(-3, 1), Along.WithTrack);
        Assert.That(asked.Answer.Path, Is.Not.Null, asked.Answer.Refusal?.Sentence());
        Assert.That(asked.Answer.Length, Is.LessThanOrEqualTo(70));
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
    }

    [Test]
    public void On_Olival_a_lower_Max_Turn_Length_gives_the_turn_begun_early()
    {
        // The 117 m turn works pass 3 to its end. With Max Turn Length at 100 m that turn is not made, and the one
        // that is leaves pass 3 before its end: the operator's setting chooses between the two.
        var inputs = Harness("Olival", 0);
        inputs = inputs with { Settings = inputs.Settings with { MaxTurnLength = 100 } };
        var asked = Ask(inputs, new StretchId(3, 0), Along.AgainstTrack, new StretchId(4, 0), Along.WithTrack);
        Assert.That(asked.Answer.Path, Is.Not.Null, asked.Answer.Refusal?.Sentence());
        Assert.That(asked.Verdict!.Clean, Is.True, asked.Verdict.ToString());
        Assert.That(asked.Answer.Length, Is.LessThanOrEqualTo(100));
        Console.WriteLine(F($"{asked.Answer.Length:F1} m, leaving pass 3 {asked.Answer.LeavesAt - asked.Table.Stretches(3)[0].From:F1} m before its end"));
        Assert.That(asked.Answer.LeavesAt - asked.Table.Stretches(3)[0].From, Is.GreaterThan(10));
    }

    [Test]
    public void A_short_stretch_is_worked_though_the_turn_that_gives_it_up_is_shorter()
    {
        // Baetas, a 3 m rig, 20 m stretches side by side between an obstacle and the fence, a landing room of 6 m.
        // A 38 m turn leaves pass 47's stretch 2 m in and lands 12 m into pass 46's: 30 m of the two unworked. A
        // metre of pass unworked priced as a metre of turn throughout, that turn was taken, and so along the whole
        // row. Beyond half a stretch the metre costs 3, and the turn made is the longer one that works them. (It was
        // then a turn of 75 m that turned the tractor 633 degrees, with 12 m unworked; a bend beyond the plain turn's
        // counted three times, it was 55 m and 466 degrees with 18 m unworked; the turning beyond it counted by the
        // angle, it is 41 m with 22.5 m unworked.)
        var c = PlannerCorpus.AllCases().First(x => x.Id == "Baetas|2 Norte AB 63 deg|3m-r6|soft|normal");
        // (The turn that works them comes round over its own pass, and is no turn since: where it is that tight the
        // operator skips passes. The price of the pass is shown here on a search that may curl and swing.)
        var inputs = c.Inputs with { Settings = c.Inputs.Settings with { LandingRoom = 6 }, Search = c.Inputs.Search with { Curls = true, MostSwingOut = 10 } };

        double Unworked(PlannerInputs with)
        {
            var table = PassTable.Build(with, AllowedArea.Build(with.Field));
            var from = table.Stretches(47)[1]; var to = table.Stretches(46)[1];
            Assume.That(from.Length, Is.InRange(15, 25));
            var answer = new TurnSearch(table).Find(from, Along.WithTrack, null, to, Along.AgainstTrack);
            Assert.That(answer.Path, Is.Not.Null, answer.Refusal?.Sentence());
            double unworked = Math.Abs(from.Exit(Along.WithTrack) - answer.LeavesAt) + Math.Abs(answer.LandsAt - to.Entry(Along.AgainstTrack));
            Console.WriteLine(F($"pass cost {with.Search.EarlyTurnCost}: a {answer.Length:F1} m turn, {unworked:F1} m of the two stretches unworked"));
            return unworked;
        }

        Assert.That(Unworked(inputs), Is.LessThan(25), "as the planner is made");
        Assert.That(Unworked(inputs with { Search = inputs.Search with { EarlyTurnCost = 1 } }), Is.GreaterThan(25), "a metre of pass priced as a metre of turn");
    }

    private static readonly ToolGeometry Rear6 = new(ToolMount.RearFixed, 6, 0, -1, 0, 0, 0);

    /// <summary>Two squares joined by a neck, and pass 1 cut by the fence between them.</summary>
    private static PlannerInputs TwoSquares(double neck, double maxTurn = PlannerCorpus.MaxTurnLength) => Box(Rear6, 6, 2, maxTurn: maxTurn,
        fence: Ring((0, 0), (100, 0), (100, 100), (50 + neck / 2, 100), (50 + neck / 2, 120), (100, 120), (100, 220), (0, 220), (0, 120), (50 - neck / 2, 120), (50 - neck / 2, 100), (0, 100)));

    [Test]
    public void A_budget_that_runs_out_and_a_question_called_off_say_so()
    {
        // Through the neck the turn is found after some 1,200 poses.
        var inputs = TwoSquares(neck: 12);
        var spent = Ask(inputs, new StretchId(1, 0), Along.WithTrack, new StretchId(1, 1), Along.WithTrack, maxPoses: 100);
        Assert.That(spent.Answer.Refusal!.Reason, Is.EqualTo(RefusalReason.BudgetSpent));
        Assert.That(spent.Answer.Report, Is.EqualTo(new SearchReport(100, 0, spent.Answer.Report.Landings, SearchStop.Budget)));

        using var called = new CancellationTokenSource();
        called.Cancel();
        var off = Ask(inputs, new StretchId(1, 0), Along.WithTrack, new StretchId(1, 1), Along.WithTrack, cancel: called.Token);
        Assert.That(off.Answer.Refusal!.Reason, Is.EqualTo(RefusalReason.Cancelled));
        Assert.That(off.Answer.Report.Poses, Is.LessThanOrEqualTo(32));

        // A budget that runs out with a turn in hand gives that turn: the best found so far.
        var olival = Ask(Harness("Olival", 0), new StretchId(3, 0), Along.AgainstTrack, new StretchId(4, 0), Along.WithTrack, maxPoses: 10);
        Assert.That(olival.Answer.Path, Is.Not.Null);
        Assert.That(olival.Answer.Report.Stop, Is.EqualTo(SearchStop.Budget));
        Assert.That(olival.Verdict!.Clean, Is.True, olival.Verdict.ToString());
    }

    [Test]
    public void A_stretch_with_no_room_to_land_is_refused_before_any_search()
    {
        var inputs = Harness("Olival", 0);
        var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
        var short11 = table.Stretches(11)[0];
        Assert.That(short11.High.CanLand, Is.False, "pass 11 is a corner of the field");
        var asked = Ask(inputs, new StretchId(10, 0), Along.WithTrack, new StretchId(11, 0), Along.AgainstTrack);
        Assert.That(asked.Answer.Refusal, Is.EqualTo(short11.High.WhyNot));
        Assert.That(asked.Answer.Refusal!.Reason, Is.EqualTo(RefusalReason.NoRoomToLand));
        Assert.That(asked.Answer.Report.Poses, Is.Zero);
    }

    [Test]
    public void A_tractor_past_the_end_of_its_stretch_is_too_late()
    {
        var inputs = Box(Rear6, 6, 2);
        var asked = Ask(inputs, new StretchId(5, 0), Along.WithTrack, new StretchId(6, 0), Along.AgainstTrack, tractorAt: 247);
        Assert.That(asked.Answer.Refusal!.Reason, Is.EqualTo(RefusalReason.TooLateToStart));
        // Two metres ahead of the tractor is the soonest a turn begins.
        var justInTime = Ask(inputs, new StretchId(5, 0), Along.WithTrack, new StretchId(6, 0), Along.AgainstTrack, tractorAt: 230);
        Assert.That(justInTime.Answer.Path, Is.Not.Null);
        Assert.That(justInTime.Answer.LeavesAt, Is.GreaterThanOrEqualTo(232));
        Assert.That(justInTime.Verdict!.Clean, Is.True, justInTime.Verdict.ToString());
    }

    [Test]
    public void Ground_beyond_a_slit_nothing_can_pass_is_not_reachable_and_not_searched_for()
    {
        var asked = Ask(TwoSquares(neck: 0.6), new StretchId(1, 0), Along.WithTrack, new StretchId(1, 1), Along.WithTrack);
        Assert.That(asked.Answer.Refusal!.Reason, Is.EqualTo(RefusalReason.NotReachable));
        Assert.That(asked.Answer.Report.Poses, Is.Zero);
        // With the neck 12 m wide the same turn is made, through it.
        var through = Ask(TwoSquares(neck: 12), new StretchId(1, 0), Along.WithTrack, new StretchId(1, 1), Along.WithTrack);
        Assert.That(through.Answer.Path, Is.Not.Null, through.Answer.Refusal?.Sentence());
        Assert.That(through.Verdict!.Clean, Is.True, through.Verdict.ToString());
        Assert.That(through.Verdict.MinFence, Is.GreaterThan(2 - TurnJudge.Tolerance));
    }

    // ── The corpus ──────────────────────────────────────────────────────────────────────────────

    private sealed record Swept(string Id, TurnAnswer Answer, Verdict? Verdict, double Gap, double Ms);

    /// <summary>One question in <paramref name="every"/> of: each field, track, rig, fence soft and hard, from the end of
    /// every stretch either way onto the nearest stretch of the pass on either side.</summary>
    private static List<Swept> Sweep(int every)
    {
        var cases = (from field in PlannerCorpus.Fields
                     from track in Enumerable.Range(0, field.Tracks.Count)
                     from rig in PlannerCorpus.Rigs
                     from hard in new[] { false, true }
                     select (field, track, rig, hard)).ToList();
        var all = new System.Collections.Concurrent.ConcurrentBag<Swept>();
        Parallel.For(0, cases.Count, ci =>
        {
            var c = cases[ci];
            var inputs = PlannerCorpus.Inputs(c.field, c.track, c.rig, c.hard);
            var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
            if (table.PassRange is not { } range) return;
            var search = new TurnSearch(table); var judge = new TurnJudge(inputs);
            int n = ci;
            for (int k = range.Lowest; k <= range.Highest; k++)
                foreach (var from in table.Stretches(k))
                    foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                        foreach (int step in new[] { -1, 1 })
                        {
                            if (from.Low.Cause == EndCause.NoEnd || n++ % every != 0) continue;
                            var landWay = (Along)(-(int)way);
                            var end = table.PointOn(k, from.Exit(way), way);
                            Stretch? to = null; double gap = double.MaxValue;
                            foreach (var s in table.Stretches(k + step))
                            {
                                double d = GeometryMath.Distance(table.PointOn(k + step, s.Entry(landWay), landWay), end);
                                if (d < gap) { gap = d; to = s; }
                            }
                            if (to == null) continue;
                            double at = from.Exit(way) - (int)way * Math.Min(60, from.Length);
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            var a = search.Find(from, way, at, to, landWay);
                            double ms = sw.Elapsed.TotalMilliseconds;
                            var v = a.Path == null ? null : judge.Judge(new JudgedTurn(a.Path, k, way, k + step, landWay, table.PointOn(k, at, way), JudgedTurn.ShortRuns(from, way, to, landWay)));
                            all.Add(new Swept(F($"{c.field.Name}|{c.field.Tracks[c.track].Name}|{c.rig.Name}|{(c.hard ? "hard" : "soft")}: {from.Id} {way} -> {to.Id}"), a, v, gap, ms));
                        }
        });
        return all.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
    }

    [Test, Category("Corpus")] // the whole corpus: nightly, not in PR CI (Docs/CI.md)
    public void Every_turn_found_on_the_corpus_keeps_every_rule() => Judged(Sweep(every: 200), atLeast: 1200);

    [Test, Explicit("eight minutes of processor time: one question in twenty, for the figures")]
    public void The_corpus_one_question_in_twenty() => Judged(Sweep(every: 20), atLeast: 12000);

    private static void Judged(List<Swept> all, int atLeast)
    {
        var found = all.Where(s => s.Answer.Path != null).ToList();
        static double Pct(IEnumerable<double> values, double p) { var v = values.OrderBy(x => x).ToList(); return v.Count == 0 ? 0 : v[(int)Math.Min(v.Count - 1, p * v.Count)]; }
        Console.WriteLine(F($"{all.Count} turns asked for, {found.Count} found, {found.Count(s => s.Verdict!.CrossesItself)} of them over their own line"));
        foreach (var g in all.Where(s => s.Answer.Path == null).GroupBy(s => (s.Answer.Refusal!.Reason, s.Answer.Report.Stop)).OrderByDescending(g => g.Count()))
            Console.WriteLine(F($"  no turn, {g.Key.Reason} ({g.Key.Stop}): {g.Count()}"));
        Console.WriteLine(F($"  length: half under {Pct(found.Select(s => s.Answer.Length), 0.5):F0} m, 99 % under {Pct(found.Select(s => s.Answer.Length), 0.99):F0} m, the longest {found.Max(s => s.Answer.Length):F0} m"));
        Console.WriteLine(F($"  times the plain turn: half under {Pct(found.Select(s => s.Verdict!.TimesPlain), 0.5):F2}, 90 % under {Pct(found.Select(s => s.Verdict!.TimesPlain), 0.9):F2}, 99 % under {Pct(found.Select(s => s.Verdict!.TimesPlain), 0.99):F2}"));
        Console.WriteLine(F($"  poses: half under {Pct(all.Select(s => (double)s.Answer.Report.Poses), 0.5):F0}, 99 % under {Pct(all.Select(s => (double)s.Answer.Report.Poses), 0.99):F0}; ended by {string.Join(", ", all.GroupBy(s => s.Answer.Report.Stop).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}"))}"));
        Console.WriteLine(F($"  time on this machine, all cores busy: half under {Pct(all.Select(s => s.Ms), 0.5):F0} ms, 99 % under {Pct(all.Select(s => s.Ms), 0.99):F0} ms, the longest {all.Max(s => s.Ms):F0} ms"));
        // How near the rules the turns come, by the judge's own measure: the planner reads a grid and knows the
        // tractor's heading, the judge measures the fence itself and takes the heading from point to point.
        double Short(Swept s, double measured) => s.Id.Contains('|') ? PlannerCorpus.Rigs.First(r => s.Id.Contains("|" + r.Name + "|")).FromBoundary - measured : 0;
        var hard = found.Where(s => s.Id.Contains("|hard:")).ToList();
        Console.WriteLine(F($"  short of the U-turn distance at the worst: the tractor from the fence {found.Max(s => Short(s, s.Verdict!.MinFence)):F2} m, from an obstacle {found.Max(s => Short(s, s.Verdict!.MinObstacle)):F2} m; the implement from a hard fence {(hard.Count == 0 ? 0 : hard.Max(s => Short(s, s.Verdict!.MinImplementFence))):F2} m, from an obstacle {found.Max(s => Short(s, s.Verdict!.MinImplementObstacle)):F2} m (the judge allows {TurnJudge.Tolerance} m)"));
        var broken = found.Where(s => !s.Verdict!.Clean).ToList();
        foreach (var g in broken.SelectMany(s => s.Verdict!.Breaches.Select(b => (b.Rule, b.By, s.Id))).GroupBy(b => b.Rule))
            Console.WriteLine(F($"  BREAKS {g.Key}: {g.Count()}, the worst by {g.Max(b => b.By):F2} ({g.OrderByDescending(b => b.By).First().Id})"));
        Assert.That(found.Count, Is.GreaterThan(atLeast));
        Assert.That(broken.Select(s => s.Id + ": " + s.Verdict), Is.Empty);
        // No turn is longer than Max Turn Length, and each says the length the judge measures.
        Assert.That(found.Max(s => s.Answer.Length), Is.LessThanOrEqualTo(PlannerCorpus.MaxTurnLength));
        Assert.That(found.Max(s => Math.Abs(s.Answer.Length - s.Verdict!.Length)), Is.LessThan(5));
    }

    [Test, Explicit("looks at every turn onto the neighbouring pass of a field")]
    [TestCase("Olival", 0)]
    [TestCase("Quinta Torta", 0)]
    public void Look(string field, int track)
    {
        var inputs = Harness(field, track);
        var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
        var search = new TurnSearch(table);
        var judge = new TurnJudge(inputs);
        var (lo, hi) = table.PassRange!.Value;
        if (Environment.GetEnvironmentVariable("PLANNER_DUMP") is { } dumpTo)
        {
            File.WriteAllLines(Path.Combine(dumpTo, field.Replace(' ', '_') + "_fence.csv"), inputs.Field.Fence.Select(p => F($"{p.Easting:F2},{p.Northing:F2}")));
            File.WriteAllLines(Path.Combine(dumpTo, field.Replace(' ', '_') + "_passes.csv"), Enumerable.Range(lo, hi - lo + 1).SelectMany(k => table.Stretches(k).Select(st =>
            { var p = table.PointOn(k, st.From, Along.WithTrack); var q = table.PointOn(k, st.To, Along.WithTrack); return F($"{k},{p.Easting:F2},{p.Northing:F2},{q.Easting:F2},{q.Northing:F2}"); })));
        }
        for (int k = lo; k <= hi; k++)
            foreach (var from in table.Stretches(k))
                foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                    foreach (int step in new[] { -1, 1 })
                    {
                        var landWay = (Along)(-(int)way);
                        var end = table.PointOn(k, from.Exit(way), way);
                        var to = table.Stretches(k + step).OrderBy(s => { var p = table.PointOn(k + step, s.Entry(landWay), landWay); return GeometryMath.Distance(p, end); }).FirstOrDefault();
                        if (to == null) continue;
                        double at = from.Exit(way) - (int)way * Math.Min(60, from.Length);
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        var a = search.Find(from, way, at, to, landWay);
                        double ms = sw.Elapsed.TotalMilliseconds;
                        string verdict = a.Path == null ? a.Refusal!.Reason.ToString() : judge.Judge(new JudgedTurn(a.Path, k, way, k + step, landWay, table.PointOn(k, at, way), JudgedTurn.ShortRuns(from, way, to, landWay))).ToString();
                        Console.WriteLine(F($"{from.Id} {way} -> {to.Id}: {a.Length,6:F1} m plain {a.PlainLength,5:F1} leaves {from.Exit(way) - a.LeavesAt:F1} lands {a.LandsAt - to.Entry(landWay):F1} poses {a.Report.Poses,5} at {a.Report.FoundAt,4} {a.Report.Stop} {ms,6:F1} ms  {verdict}"));
                        if (a.Path != null && Environment.GetEnvironmentVariable("PLANNER_DUMP") is { } dir)
                            File.WriteAllLines(Path.Combine(dir, F($"{field.Replace(' ', '_')}_{k}.{from.Id.Index}_{(int)way}_{step}.csv")), a.Path.Select(p => F($"{p.Easting:F2},{p.Northing:F2}")));
                    }
    }

    [Test]
    public void A_turn_the_long_way_round_out_of_a_bay_is_found_in_the_time_allowed()
    {
        // The maintainer's drive of 2026-12-11 (G04 sidebay, an 8 m tool at a radius of 6): the side bay worked to
        // its last pass, and the passes left were across the field, 330 m round the corner. Every search spent its
        // budget ("No turn was found in the time allowed") and the drive ended there; the turn is there, and was
        // found at six times the budget.
        var inputs = Harness("G04 sidebay", 0);
        inputs = inputs with { Settings = inputs.Settings with { Radius = 6 } };
        var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
        var bay = table.Stretches(-2)[1];
        foreach (int onto in new[] { -4, -5, -6, -8 })
        {
            var a = new TurnSearch(table).Find(bay, Along.WithTrack, null, table.Stretches(onto)[0], Along.WithTrack);
            Assert.That(a.Path, Is.Not.Null, $"onto pass {onto}: {a.Refusal?.Reason}, {a.Report.Poses} poses");
            // The cheapest turn onto pass -4 is 338 m (found with no budget): the one taken is not much longer.
            Assert.That(a.Length, Is.LessThan(355), $"onto pass {onto}");
        }
    }
}
