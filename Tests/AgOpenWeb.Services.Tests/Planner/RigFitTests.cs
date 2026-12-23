// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>Step 1.4 of Plans/UTURN_PLANNER_BUILD_PLAN.md: the rig, against where the app itself puts
/// an implement behind a tractor on a path (<see cref="ImplementSweptPath"/>, which the judge reads),
/// and on ground whose answers anyone can work out.</summary>
[TestFixture]
public class RigFitTests
{
    private static readonly List<Vec2> Field = new() { new(0, 0), new(100, 0), new(100, 200), new(0, 200) };

    private static RigFit Rig(ToolGeometry tool, bool hard = false, params IReadOnlyList<Vec2>[] obstacles)
    {
        var inputs = new PlannerInputs(
            new PlannerField(Field, hard, obstacles),
            new PlannerTrack(new List<Vec3> { new(0, 0, 0), new(0, 100, 0) }),
            new PlannerRig(tool, tool.Width),
            new TurnSettings(6, 6, TurnSettings.DefaultMaxTurnLength));
        return new RigFit(inputs, AllowedArea.Build(inputs.Field));
    }

    private static ToolGeometry Mounted(double width, double side = 0, double length = 0) => new(ToolMount.RearFixed, width, side, -1, 0, 0, 0, length);

    public static readonly (string Name, ToolGeometry Tool)[] Tools =
    {
        ("mounted behind", Mounted(6)),
        ("mounted behind, 2 m to the right, 1.5 m long", Mounted(6, 2, 1.5)),
        ("mounted ahead, 2 m long", new ToolGeometry(ToolMount.FrontFixed, 9, 0, 1.5, 0, 0, 0, 2)),
        ("trailed", new ToolGeometry(ToolMount.Trailing, 12, 0, -0.8, 4, 1.5, 0, 0)),
        ("trailed, 1 m to the left, 3 m long", new ToolGeometry(ToolMount.Trailing, 6, -1, -0.8, 3, -0.5, 0, 3)),
        ("tow-between", new ToolGeometry(ToolMount.TBT, 12, 0, -0.8, 3, 1, 4, 2)),
    };

    /// <summary>A pass north, a half circle to the right at 6 m, a pass south, a point every 5 cm, each with its heading.</summary>
    private static List<Vec3> Turn(double step = 0.05)
    {
        var path = new List<Vec3>();
        for (double s = 0; s < 15; s += step) path.Add(new Vec3(50, 100 + s, 0));
        for (double a = 0; a < Math.PI; a += step / 6) path.Add(new Vec3(56 - 6 * Math.Cos(a), 115 + 6 * Math.Sin(a), a));
        for (double s = 0; s <= 25; s += step) path.Add(new Vec3(62, 115 - s, Math.PI));
        return path;
    }

    [Test]
    public void The_implement_is_where_the_app_puts_it_all_the_way_round_a_turn()
    {
        var path = Turn();
        foreach (var (name, tool) in Tools)
        {
            var rig = Rig(tool);
            var app = ImplementSweptPath.Compute(path, tool);
            var state = rig.Start(path[0]);
            double worst = 0;
            for (int i = 0; i < path.Count; i++)
            {
                if (i > 0) state = rig.Step(state, path[i]);
                var f = rig.Footprint(path[i], state);
                double Off(Vec2 mine, Vec3 theirs) => Math.Sqrt(Math.Pow(mine.Easting - theirs.Easting, 2) + Math.Pow(mine.Northing - theirs.Northing, 2));
                worst = Math.Max(worst, Math.Max(Off(f.WorkLeft, app.LeftEdge[i]), Off(f.WorkRight, app.RightEdge[i])));
                worst = Math.Max(worst, Math.Max(Off(f.FrontLeft, app.FrontLeft[i]), Off(f.FrontRight, app.FrontRight[i])));
                worst = Math.Max(worst, Math.Max(Off(f.RearLeft, app.RearLeft[i]), Off(f.RearRight, app.RearRight[i])));
            }
            TestContext.Out.WriteLine(FormattableString.Invariant($"{name}: at most {worst * 100:F1} cm from the app's"));
            // The app takes the tractor's heading from one point to the next, 5 cm on: half that step's turn, over the implement's reach.
            Assert.That(worst, Is.LessThan(0.05), name);
        }
    }

    [Test]
    public void A_trailed_tool_settles_on_its_own_circle()
    {
        // Round and round at 8 m: the drawbar pin, 0.8 m behind the axle, runs at sqrt(8² + 0.8²) from the middle,
        // and the tool's pivot, 4 m behind the pin, at sqrt of that squared less 4².
        var tool = new ToolGeometry(ToolMount.Trailing, 12, 0, -0.8, 4, 0, 0, 0);
        var rig = Rig(tool);
        var state = rig.Start(new Vec3(42, 100, 0));
        for (double a = 0; a < 6 * Math.PI; a += 0.005)
            state = rig.Step(state, new Vec3(50 - 8 * Math.Cos(a), 100 + 8 * Math.Sin(a), a));
        double fromMiddle = Math.Sqrt(Math.Pow(state.PivotE - 50, 2) + Math.Pow(state.PivotN - 100, 2));
        Assert.That(fromMiddle, Is.EqualTo(Math.Sqrt(64 + 0.64 - 16)).Within(0.02));
    }

    [Test]
    public void In_a_turn_the_tractor_keeps_the_Uturn_distance_from_fence_and_obstacles()
    {
        var rig = Rig(Mounted(3), obstacles: new List<Vec2> { new(40, 90), new(60, 90), new(60, 110), new(40, 110) });
        bool Fits(double e, double n) { var p = new Vec3(e, n, 0); return rig.FitsInTurn(p, rig.Start(p)); }
        Assert.That(Fits(20, 50), Is.True);
        Assert.That(Fits(93.5, 50), Is.True, "6.5 m from the fence");
        Assert.That(Fits(94.5, 50), Is.False, "5.5 m from the fence");
        Assert.That(Fits(32, 100), Is.True, "8 m from the obstacle, the 3 m implement's end 6.5 m");
        Assert.That(Fits(35, 100), Is.False, "5 m from the obstacle");
    }

    [Test]
    public void Beside_a_hard_fence_the_whole_implement_keeps_it_and_beside_a_soft_one_only_the_tractor()
    {
        // The tractor 9 m from the east fence heading north, a 12 m implement behind: its end is 3 m from the fence.
        var pose = new Vec3(91, 100, 0);
        var soft = Rig(Mounted(12)); var hard = Rig(Mounted(12), hard: true);
        Assert.That(soft.FitsInTurn(pose, soft.Start(pose)), Is.True);
        Assert.That(hard.FitsInTurn(pose, hard.Start(pose)), Is.False);
        // Three metres further in, its end is 6 m off.
        var further = new Vec3(87.8, 100, 0);
        Assert.That(hard.FitsInTurn(further, hard.Start(further)), Is.True);
        // The same implement 2 m to the left reaches less far right: it fits where it did not.
        var toLeft = Rig(Mounted(12, side: -3.5), hard: true);
        Assert.That(toLeft.FitsInTurn(pose, toLeft.Start(pose)), Is.True);
    }

    [Test]
    public void A_wide_implement_is_looked_at_between_two_poses_where_its_end_moves_further_than_the_tractor()
    {
        // The tractor bends right on a 10 m radius, round (60, 100), half a radian: 5 m of path. The left end of a
        // 36 m boom, 28 m from that centre, goes 14 m, and a pole stands where it is half way: 7 m from the boom
        // before and after, 6 m set.
        var pole = new List<Vec2> { new(32.52, 105.86), new(32.72, 105.86), new(32.72, 106.06), new(32.52, 106.06) };
        var before = new Vec3(50, 100, 0);
        var pose = new Vec3(60 - 10 * Math.Cos(0.5), 100 + 10 * Math.Sin(0.5), 0.5);
        var wide = Rig(Mounted(36), obstacles: pole); var narrow = Rig(Mounted(12), obstacles: pole);
        Assert.That(wide.FitsInTurn(before, wide.Start(before)), Is.True);
        Assert.That(wide.FitsInTurn(pose, wide.Start(pose)), Is.True, "at the pose itself the boom is clear of the pole");
        Assert.That(wide.FitsInTurn(before, wide.Start(before), pose, wide.Start(pose)), Is.False, "between the two its end goes through the pole");
        Assert.That(narrow.FitsInTurn(before, narrow.Start(before), pose, narrow.Start(pose)), Is.True, "a 12 m boom's end is 12 m short of it");
        // The same two poses with no pole near: nothing between them to find.
        var open = Rig(Mounted(36));
        Assert.That(open.FitsInTurn(before, open.Start(before), pose, open.Start(pose)), Is.True);
    }

    [Test]
    public void The_whole_implement_keeps_the_Uturn_distance_from_an_obstacle_soft_fence_or_hard()
    {
        // A pole 10 m to the right of the tractor and a metre behind it: on the line of a 12 m implement, 4 m past its end.
        var pole = new List<Vec2> { new(59.9, 98.9), new(60.1, 98.9), new(60.1, 99.1), new(59.9, 99.1) };
        var pose = new Vec3(50, 100, 0);
        var wide = Rig(Mounted(12), obstacles: pole); var narrow = Rig(Mounted(6), obstacles: pole);
        Assert.That(wide.TractorFitsInTurn(pose), Is.True);
        Assert.That(wide.FitsInTurn(pose, wide.Start(pose)), Is.False, "the implement's end is 4 m from the pole");
        Assert.That(narrow.FitsInTurn(pose, narrow.Start(pose)), Is.True, "7 m from it");
    }

    [Test]
    public void A_trailed_tool_is_where_the_path_has_put_it()
    {
        // Out of the half circle and heading south at 62 m east, the tractor is the same whichever tool it has. A
        // mounted implement is square behind it; a trailed one on a long drawbar is still swinging in from the turn.
        var path = Turn(0.25);
        int justOut = path.FindIndex(p => p.Heading >= Math.PI && p.Easting > 61.9);
        var mounted = Rig(new ToolGeometry(ToolMount.RearFixed, 12, 0, -6.3, 0, 0, 0, 0));
        var trailed = Rig(new ToolGeometry(ToolMount.Trailing, 12, 0, -0.8, 4, 1.5, 0, 0));
        var state = trailed.Start(path[0]);
        for (int i = 1; i <= justOut; i++) state = trailed.Step(state, path[i]);
        var square = mounted.Footprint(path[justOut], mounted.Start(path[justOut]));
        var swung = trailed.Footprint(path[justOut], state);
        double apart = Math.Sqrt(Math.Pow(square.WorkLeft.Easting - swung.WorkLeft.Easting, 2) + Math.Pow(square.WorkLeft.Northing - swung.WorkLeft.Northing, 2));
        Assert.That(apart, Is.GreaterThan(1.0), "the trailed implement's end is not where a mounted one's would be");
        // Twenty metres on down the pass it has come in behind.
        for (int i = justOut + 1; i < path.Count; i++) state = trailed.Step(state, path[i]);
        Assert.That(Math.Abs(Math.IEEERemainder(state.ToolHeading - Math.PI, 2 * Math.PI)), Is.LessThan(0.02));
    }
}
