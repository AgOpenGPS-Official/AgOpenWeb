// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>Step 1.2 of Plans/UTURN_PLANNER_BUILD_PLAN.md: the allowed area, held against distances
/// worked out the long way (the judge's own geometry, which shares no code with it).</summary>
[TestFixture]
public class AllowedAreaTests
{
    private static List<Vec2> Square(double e, double n, double size) =>
        new() { new(e, n), new(e + size, n), new(e + size, n + size), new(e, n + size) };

    private static PlannerField Rectangle(params IReadOnlyList<Vec2>[] obstacles) =>
        new(new List<Vec2> { new(0, 0), new(100, 0), new(100, 200), new(0, 200) }, false, obstacles);

    [Test]
    public void In_a_rectangle_the_distances_are_the_ones_anyone_can_work_out()
    {
        var area = AllowedArea.Build(Rectangle(Square(40, 90, 20)));
        Assert.That(area.ToFence(10, 100), Is.EqualTo(10).Within(0.01));
        Assert.That(area.ToFence(97.3, 100.2), Is.EqualTo(2.7).Within(0.01));
        Assert.That(area.ToFence(3.25, 1.75), Is.EqualTo(1.75).Within(0.01));
        Assert.That(area.ToFence(-2, 100), Is.EqualTo(-2).Within(0.01), "outside is negative");
        Assert.That(area.ToFence(50, 100), Is.EqualTo(AllowedArea.Reach), "further in than the reach reads as the reach");
        Assert.That(area.ToFence(-500, 100), Is.EqualTo(-AllowedArea.Reach), "off the grid is far outside");

        Assert.That(area.ToObstacle(30, 100), Is.EqualTo(10).Within(0.01));
        Assert.That(area.ToObstacle(50, 100), Is.EqualTo(-10).Within(0.01), "on the obstacle is negative");
        Assert.That(area.ToObstacle(63, 114), Is.EqualTo(5).Within(0.01), "from its corner");
        Assert.That(area.ToObstacle(50, 20), Is.EqualTo(AllowedArea.Reach));
        Assert.That(area.Clearance(30, 100), Is.EqualTo(10).Within(0.01));
        Assert.That(area.Clearance(5, 100), Is.EqualTo(5).Within(0.01));
    }

    [Test]
    public void Without_obstacles_nothing_is_near_one()
    {
        var area = AllowedArea.Build(Rectangle());
        Assert.That(area.ToObstacle(50, 100), Is.EqualTo(AllowedArea.Reach));
        Assert.That(area.Clearance(50, 199), Is.EqualTo(1).Within(0.01));
    }

    /// <summary>
    /// On every field of the corpus, at points all over it: what the area reads against the distance to the
    /// nearest edge worked out edge by edge. Read between grid points half a metre apart, a distance is out by a
    /// few centimetres along a straight side and by most where two sides are equally near (the line into a
    /// corner), and there it reads short: the rig is kept a little further off, never let nearer. What decides
    /// anything is on allowed ground within 15 m of a fence or an obstacle (the largest U-turn distance of the
    /// rigs is 10.5 m).
    /// </summary>
    [Test]
    public void On_every_field_of_the_corpus_the_area_agrees_with_distances_worked_out_the_long_way()
    {
        double worst = 0, worstNear = 0, worstOver = 0; string where = "", whereNear = "", whereOver = "";
        int points = 0;
        void Hold(string name, double e, double n, double read, double exact)
        {
            exact = Math.Clamp(exact, -AllowedArea.Reach, AllowedArea.Reach);
            double off = Math.Abs(read - exact);
            string at = $"{name} at {e:F1},{n:F1}: {read:F2} read, {exact:F2} exact";
            if (off > worst) { worst = off; where = at; }
            if (exact < 0 || exact > 15) return;   // outside the fence or on an obstacle nothing is decided by how far
            if (off > worstNear) { worstNear = off; whereNear = at; }
            if (read - exact > worstOver) { worstOver = read - exact; whereOver = at; }
        }
        foreach (var field in PlannerCorpus.Fields)
        {
            var inputs = PlannerCorpus.Inputs(field, 0, PlannerCorpus.Rigs[0], hard: false);
            var area = AllowedArea.Build(inputs.Field);
            var judge = new TurnJudge(inputs);
            var rnd = new Random(field.Name.Length * 7919 + field.Fence.Count);
            double e0 = field.Fence.Min(p => p.Easting) - 3, e1 = field.Fence.Max(p => p.Easting) + 3;
            double n0 = field.Fence.Min(p => p.Northing) - 3, n1 = field.Fence.Max(p => p.Northing) + 3;
            for (int i = 0; i < 4000; i++, points++)
            {
                double e = e0 + rnd.NextDouble() * (e1 - e0), n = n0 + rnd.NextDouble() * (n1 - n0);
                Hold(field.Name + " fence", e, n, area.ToFence(e, n), judge.FenceDistance(e, n));
                if (field.Obstacles.Count > 0) Hold(field.Name + " obstacle", e, n, area.ToObstacle(e, n), judge.ObstacleDistance(e, n));
            }
        }
        TestContext.Out.WriteLine($"{points} points. Anywhere: {worst:F3} m ({where}). Within 15 m: {worstNear:F3} m ({whereNear}). Read too far, within 15 m: {worstOver:F3} m ({whereOver}).");
        Assert.That(worst, Is.LessThan(0.30), where);
        Assert.That(worstNear, Is.LessThan(AllowedArea.ReadsShortBy), whereNear);
        Assert.That(worstOver, Is.LessThan(AllowedArea.ReadsTooFarBy), whereOver);
    }

    [Test]
    public void What_has_not_changed_is_kept()
    {
        var bare = Rectangle();
        var first = AllowedArea.Build(bare);
        Assert.That(first.FenceKept, Is.False);

        // The same field again, its points copied: nothing is worked out.
        var again = AllowedArea.Build(new PlannerField(bare.Fence.ToList(), true, bare.Obstacles), first);
        Assert.That(again.FenceKept && again.ObstaclesKept);
        Assert.That(again.ToFence(10, 100), Is.EqualTo(first.ToFence(10, 100)));

        // An obstacle added: the fence's distances are kept, the obstacles' are new.
        var withPole = AllowedArea.Build(Rectangle(Square(40, 90, 2)), first);
        Assert.That(withPole.FenceKept, Is.True);
        Assert.That(withPole.ObstaclesKept, Is.False);
        Assert.That(withPole.ToObstacle(35, 91), Is.EqualTo(5).Within(0.01));
        Assert.That(first.ToObstacle(35, 91), Is.EqualTo(AllowedArea.Reach), "the earlier area is as it was");

        // The obstacle moved: the same again.
        var moved = AllowedArea.Build(Rectangle(Square(60, 90, 2)), withPole);
        Assert.That(moved.FenceKept && !moved.ObstaclesKept);
        Assert.That(moved.ToObstacle(35, 91), Is.EqualTo(25).Within(0.01));

        // The fence moved: everything is new.
        var wider = AllowedArea.Build(new PlannerField(new List<Vec2> { new(0, 0), new(120, 0), new(120, 200), new(0, 200) }, false, withPole.Field.Obstacles), withPole);
        Assert.That(wider.FenceKept || wider.ObstaclesKept, Is.False);
        Assert.That(wider.ToFence(110, 100), Is.EqualTo(10).Within(0.01));
    }

    [Test]
    public void The_same_field_gives_the_same_area_every_time()
    {
        var field = PlannerCorpus.Inputs(PlannerCorpus.Field("Olival"), 0, PlannerCorpus.Rigs[0], false).Field;
        var a = AllowedArea.Build(field);
        var b = AllowedArea.Build(field);
        var rnd = new Random(5);
        for (int i = 0; i < 5000; i++)
        {
            double e = -150 + rnd.NextDouble() * 300, n = -250 + rnd.NextDouble() * 500;
            Assert.That(b.ToFence(e, n), Is.EqualTo(a.ToFence(e, n)));
            Assert.That(b.ToObstacle(e, n), Is.EqualTo(a.ToObstacle(e, n)));
        }
    }

    /// <summary>What it costs, said not judged (step 1.9 sets the budgets): the biggest farm field with its 82
    /// obstacles, and the same with its fence as a recorded boundary has it, a point every 2 m.</summary>
    [Test]
    public void What_an_area_costs_to_build()
    {
        var field = PlannerCorpus.Inputs(PlannerCorpus.Field("Tapada da Casa"), 0, PlannerCorpus.Rigs[0], false).Field;
        var dense = new List<Vec2>();
        for (int i = 0; i < field.Fence.Count; i++)
        {
            var a = field.Fence[i]; var b = field.Fence[(i + 1) % field.Fence.Count];
            double len = Math.Sqrt(Math.Pow(b.Easting - a.Easting, 2) + Math.Pow(b.Northing - a.Northing, 2));
            int n = Math.Max(1, (int)Math.Ceiling(len / 2));
            for (int k = 0; k < n; k++) dense.Add(new Vec2(a.Easting + (b.Easting - a.Easting) * k / n, a.Northing + (b.Northing - a.Northing) * k / n));
        }
        AllowedArea.Build(Rectangle());   // the first call pays for the runtime's own start
        var sw = Stopwatch.StartNew();
        var plain = AllowedArea.Build(field);
        double plainMs = sw.Elapsed.TotalMilliseconds; sw.Restart();
        var fine = AllowedArea.Build(field with { Fence = dense });
        double fineMs = sw.Elapsed.TotalMilliseconds; sw.Restart();
        AllowedArea.Build(field with { Obstacles = field.Obstacles.Take(81).ToList() }, plain);
        double obstaclesMs = sw.Elapsed.TotalMilliseconds;
        TestContext.Out.WriteLine($"Tapada da Casa: {field.Fence.Count} fence points {plainMs:F0} ms; {dense.Count} fence points {fineMs:F0} ms; an obstacle taken out {obstaclesMs:F0} ms");
        Assert.That(fine.ToFence(0, 0), Is.EqualTo(plain.ToFence(0, 0)).Within(0.02));
    }
}
