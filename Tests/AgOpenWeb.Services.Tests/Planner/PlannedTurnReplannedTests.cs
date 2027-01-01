// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// A turn of the search planner and what changes while it waits to be driven (#1315): planned up to a pass ahead, it was kept
/// and driven when an obstacle had been marked on it, or the U-turn radius, the distance from the boundary, the implement or
/// the fence had changed since. The planner is made again for each; the turn was not. Through the app's GPS pipeline
/// (<see cref="PlannedTurnRig"/>).
/// </summary>
[TestFixture]
public class PlannedTurnReplannedTests
{
    private ConfigurationStore _config = null!;

    private PlannedTurnRig WithATurnPlanned(bool inline = true)
    {
        var rig = new PlannedTurnRig(PlannerCorpus.Cases().Single(c => c.Id == "Olival|AB 159 deg|6m-r6|hard|normal"),
            inline: inline, configure: c => _config = c);
        var start = rig.Planner!.Stretches(-6)[^1];
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        // On the planner's own worker the tractor all but stands while an answer is waited for: at a fix every 5 ms it was at
        // the end of its pass before a slow computer had answered.
        for (int i = 0; i < 4000 && rig.Last?.YouTurn?.TurnPath is not { Count: > 2 }; i++)
        {
            rig.Fix();
            if (!inline) Thread.Sleep(rig.Planner == null || rig.Pipeline.PlannerDrive?.End == EndOutcome.Asking ? 200 : 5);
        }
        Assert.That(rig.Last!.YouTurn?.TurnPath, Has.Count.GreaterThan(2), "a turn is planned");
        Assert.That(rig.Last.YouTurn!.IsExecuting, Is.False, "and not yet driven");
        return rig;
    }

    [Test]
    public void An_obstacle_marked_on_the_planned_turn_is_not_driven_through()
    {
        using var rig = WithATurnPlanned();
        var old = rig.Last!.YouTurn!.TurnPath!;
        var middle = new Vec2(old[old.Count / 2].Easting, old[old.Count / 2].Northing);

        rig.MarkObstacle(middle, radius: 2);
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true || !rig.AutoSteerOn, 4000), Is.True, "a turn is driven, or none fits");

        double nearest = rig.Last!.YouTurn?.TurnPath?.Min(p => Math.Sqrt(Math.Pow(p.Easting - middle.Easting, 2) + Math.Pow(p.Northing - middle.Northing, 2))) ?? double.MaxValue;
        Assert.That(nearest, Is.GreaterThan(2));
    }

    [Test]
    public void A_radius_changed_after_the_turn_was_planned_is_the_one_driven()
    {
        using var rig = WithATurnPlanned();
        Assume.That(TightestBend(rig.Last!.YouTurn!.TurnPath!), Is.LessThan(8));

        _config.Guidance.UTurnRadius = 10;
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 4000), Is.True, "a turn is driven");

        Assert.That(TightestBend(rig.Last.YouTurn!.TurnPath!), Is.GreaterThan(9.5));
    }

    /// <summary>A setting touched and put back while the turn waits: the planner is the one there was, and so is the turn.
    /// Dropped as the planner was looked at again, it could be too late to plan another before the end of the pass.</summary>
    [Test]
    public void The_turn_waits_while_a_setting_is_changed_and_put_back()
    {
        using var rig = WithATurnPlanned(inline: false);
        var planned = rig.Last!.YouTurn!.TurnPath;
        double was = _config.Guidance.UTurnExtension;

        rig.Service.HoldWorker(); // or the planner for the changed setting could be ready before it is put back
        _config.Guidance.UTurnExtension = was + 3;
        rig.Fix();
        _config.Guidance.UTurnExtension = was;
        rig.Fix();
        Assert.That(rig.Last!.YouTurn?.TurnPath, Is.SameAs(planned), "while the planner is made");
        rig.Service.ReleaseWorker();
        rig.Service.WaitIdle();
        rig.Fix();

        Assert.That(rig.Last!.YouTurn?.TurnPath, Is.SameAs(planned));
    }

    /// <summary>The tightest circle through three points of the path 2 m apart, m.</summary>
    private static double TightestBend(IReadOnlyList<Vec3> path)
    {
        double tightest = double.MaxValue;
        for (int i = 4; i + 4 < path.Count; i++)
        {
            double a = GeometryMath.Distance(path[i - 4], path[i]), b = GeometryMath.Distance(path[i], path[i + 4]), c = GeometryMath.Distance(path[i - 4], path[i + 4]);
            double area = Math.Abs((path[i].Easting - path[i - 4].Easting) * (path[i + 4].Northing - path[i - 4].Northing)
                - (path[i + 4].Easting - path[i - 4].Easting) * (path[i].Northing - path[i - 4].Northing)) / 2;
            if (area > 1e-6) tightest = Math.Min(tightest, a * b * c / 4 / area);
        }
        return tightest;
    }
}
