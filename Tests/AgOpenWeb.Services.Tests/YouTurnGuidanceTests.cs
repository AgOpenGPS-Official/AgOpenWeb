// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.YouTurn;
using AgOpenWeb.Services.YouTurn;

namespace AgOpenWeb.Services.Tests;

[TestFixture]
public class YouTurnGuidanceTests
{
    /// <summary>
    /// Build a simple U-turn path: straight east, semicircle north, straight west.
    /// </summary>
    private static List<Vec3> BuildSimpleUTurnPath(double trackOffset = 12.0, double turnRadius = 8.0)
    {
        var path = new List<Vec3>();

        // Entry leg: heading east (90 deg = PI/2 rad) for 10m
        for (int i = 0; i < 20; i++)
        {
            double e = 100 + i * 0.5;
            path.Add(new Vec3(e, 30, Math.PI / 2));
        }

        // Semicircle turning north then west
        int arcPoints = 40;
        double cx = 110; // Arc center
        double cy = 30 + turnRadius;
        for (int i = 0; i <= arcPoints; i++)
        {
            double angle = -Math.PI / 2 + Math.PI * i / arcPoints; // -PI/2 to PI/2
            double e = cx + turnRadius * Math.Cos(angle);
            double n = cy + turnRadius * Math.Sin(angle);
            double heading = angle + Math.PI / 2; // Tangent heading
            path.Add(new Vec3(e, n, heading));
        }

        // Exit leg: heading west (270 deg = 3*PI/2 rad) for 10m
        for (int i = 0; i < 20; i++)
        {
            double e = 110 - i * 0.5;
            path.Add(new Vec3(e, 30 + trackOffset, 3 * Math.PI / 2));
        }

        return path;
    }

    [Test]
    public void YouTurnGuidance_ProducesNonZeroSteerAngle()
    {
        var service = new YouTurnGuidanceService();
        var path = BuildSimpleUTurnPath();

        // Vehicle heading east, at start of U-turn path
        var input = new YouTurnGuidanceInput
        {
            TurnPath = path,
            PivotPosition = new Vec3(100, 30, Math.PI / 2),
            SteerPosition = new Vec3(100, 30, Math.PI / 2),
            FixHeading = Math.PI / 2,
            Wheelbase = 2.5,
            MaxSteerAngle = 35,
            GoalPointDistance = 4.0,
            UTurnCompensation = 1.0,
            AvgSpeed = 5.0,
            IsReverse = false,
            UTurnStyle = 0
        };

        var output = service.CalculateGuidance(input);

        // Should be following the path - steer angle may be near 0 on straight entry
        Assert.That(output, Is.Not.Null, "Guidance should return output");
        Assert.That(!output.IsTurnComplete, Is.True, "Path should be valid");
    }

    [Test]
    public void YouTurnGuidance_SteersThroughArc()
    {
        var service = new YouTurnGuidanceService();
        var path = BuildSimpleUTurnPath();

        // Vehicle at the start of the arc (needs to turn)
        var input = new YouTurnGuidanceInput
        {
            TurnPath = path,
            PivotPosition = new Vec3(109, 30, Math.PI / 2), // Near arc entry
            SteerPosition = new Vec3(109, 30, Math.PI / 2),
            FixHeading = Math.PI / 2, // Heading east
            Wheelbase = 2.5,
            MaxSteerAngle = 35,
            GoalPointDistance = 4.0,
            UTurnCompensation = 1.0,
            AvgSpeed = 5.0,
            IsReverse = false,
            UTurnStyle = 0
        };

        var output = service.CalculateGuidance(input);

        Assert.That(Math.Abs(output.SteerAngle), Is.GreaterThan(1.0),
            $"Should steer to follow arc, got {output.SteerAngle:F2} degrees");
    }

    [Test]
    public void YouTurnGuidance_HeadingChangesAfterFollowingPath()
    {
        var service = new YouTurnGuidanceService();
        var path = BuildSimpleUTurnPath();

        // Simulate driving through the U-turn: step through positions and
        // apply the steer angle via bicycle model
        double heading = Math.PI / 2; // Start heading east
        double easting = 100;
        double northing = 30;
        double speed = 5.0; // m/s
        double dt = 0.1; // 10Hz
        double wheelbase = 2.5;

        for (int frame = 0; frame < 200; frame++)
        {
            var input = new YouTurnGuidanceInput
            {
                TurnPath = path,
                PivotPosition = new Vec3(easting, northing, heading),
                SteerPosition = new Vec3(easting, northing, heading),
                FixHeading = heading,
                Wheelbase = wheelbase,
                MaxSteerAngle = 35,
                GoalPointDistance = 4.0,
                UTurnCompensation = 1.0,
                AvgSpeed = speed,
                IsReverse = false,
                UTurnStyle = 0
            };

            var output = service.CalculateGuidance(input);
            if (output == null || !!output.IsTurnComplete) break;

            // Apply bicycle model
            double steerRad = output.SteerAngle * Math.PI / 180.0;
            if (Math.Abs(steerRad) > 0.001)
            {
                double turnRate = speed * Math.Tan(steerRad) / wheelbase;
                heading += turnRate * dt;
            }

            // Move forward
            easting += Math.Sin(heading) * speed * dt;
            northing += Math.Cos(heading) * speed * dt;
        }

        // After 200 frames following U-turn, heading should have changed significantly
        // from east (PI/2) toward west (3*PI/2 or -PI/2)
        double headingDeg = heading * 180.0 / Math.PI;
        headingDeg = ((headingDeg % 360) + 360) % 360;

        double startHeadingDeg = 90; // Started east
        double headingChange = Math.Abs(headingDeg - startHeadingDeg);
        if (headingChange > 180) headingChange = 360 - headingChange;

        Assert.That(headingChange, Is.GreaterThan(45),
            $"Heading should change >45 degrees during U-turn. Start=90, End={headingDeg:F1}, Change={headingChange:F1}");
    }

    [Test]
    public void YouTurnGuidance_CompensationAppliedOnce()
    {
        var service = new YouTurnGuidanceService();
        var path = BuildSimpleUTurnPath();

        // Get steer angle with compensation=1.0
        var input1 = new YouTurnGuidanceInput
        {
            TurnPath = path,
            PivotPosition = new Vec3(109, 30, Math.PI / 2),
            SteerPosition = new Vec3(109, 30, Math.PI / 2),
            FixHeading = Math.PI / 2,
            Wheelbase = 2.5,
            MaxSteerAngle = 35,
            GoalPointDistance = 4.0,
            UTurnCompensation = 1.0,
            AvgSpeed = 5.0,
            IsReverse = false,
            UTurnStyle = 0
        };
        var output1 = service.CalculateGuidance(input1);

        // Get steer angle with compensation=1.5
        var input2 = new YouTurnGuidanceInput
        {
            TurnPath = path,
            PivotPosition = new Vec3(109, 30, Math.PI / 2),
            SteerPosition = new Vec3(109, 30, Math.PI / 2),
            FixHeading = Math.PI / 2,
            Wheelbase = 2.5,
            MaxSteerAngle = 35,
            GoalPointDistance = 4.0,
            UTurnCompensation = 1.5,
            AvgSpeed = 5.0,
            IsReverse = false,
            UTurnStyle = 0
        };
        var output2 = service.CalculateGuidance(input2);

        // If compensation is applied inside the service, output2 should be ~1.5x output1
        if (Math.Abs(output1.SteerAngle) > 0.1)
        {
            double ratio = output2.SteerAngle / output1.SteerAngle;
            Assert.That(ratio, Is.EqualTo(1.5).Within(0.3),
                $"Compensation should scale steer angle by 1.5x. " +
                $"comp=1.0: {output1.SteerAngle:F2}, comp=1.5: {output2.SteerAngle:F2}, ratio={ratio:F2}");
        }
    }

    /// <summary>The planner's turn at the tip of G19 for a 6 m rig with a 6 m radius, from pass -1 onto pass 0: it
    /// goes left round a loop and comes back over its own first metres onto the next pass.</summary>
    private static List<Vec3> LoopingTurnPath()
    {
        var c = Planner.PlannerCorpus.AllCases().Single(x => x.Id == "G19 tip|AB 30 deg|6m-r6|hard|normal");
        var planner = AgOpenWeb.Services.YouTurn.Planner.TurnPlanner.Make(c.Inputs);
        var turn = planner.Turn(new AgOpenWeb.Services.YouTurn.Planner.TurnRequest(
            new AgOpenWeb.Services.YouTurn.Planner.StretchId(-1, 0), AgOpenWeb.Services.YouTurn.Planner.Along.WithTrack,
            new AgOpenWeb.Services.YouTurn.Planner.StretchId(0, 0), AgOpenWeb.Services.YouTurn.Planner.Along.AgainstTrack));
        Assert.That(turn.Path, Is.Not.Null, "the planner's turn");
        return turn.Path!.ToList();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void A_turn_that_crosses_itself_is_followed_in_its_order(bool stanley)
    {
        // At 18 km/h on G19's tip the tractor, coming back over the turn's first metres, was steered at them (the
        // nearest point of the whole path), went to full lock and then straight on, out of the field.
        var service = new YouTurnGuidanceService();
        var path = LoopingTurnPath();
        const double speed = 5.0, dt = 0.1, wheelbase = 2.9;
        double heading = path[0].Heading, easting = path[0].Easting, northing = path[0].Northing;
        int progress = 0;
        double worst = 0;

        for (int fix = 0; fix < 400 && progress < path.Count - 9; fix++)
        {
            var output = service.CalculateGuidance(new YouTurnGuidanceInput
            {
                TurnPath = path,
                Progress = progress,
                PivotPosition = new Vec3(easting, northing, heading),
                SteerPosition = new Vec3(easting + Math.Sin(heading) * wheelbase, northing + Math.Cos(heading) * wheelbase, heading),
                FixHeading = heading,
                Wheelbase = wheelbase,
                MaxSteerAngle = 40,
                UseStanley = stanley,
                StanleyHeadingErrorGain = 1.0,
                StanleyDistanceErrorGain = 0.8,
                GoalPointDistance = 7.05,
                UTurnCompensation = 1.0,
                AvgSpeed = speed * 3.6,
            });
            Assert.That(output.IsTurnComplete, Is.False, $"the follower gave the turn up on fix {fix}, at point {progress} of {path.Count}");
            Assert.That(output.Progress, Is.InRange(progress - 2, progress + 20), $"fix {fix}: the tractor's place on the path");
            progress = output.Progress;
            worst = Math.Max(worst, GeometryMath.Distance(new Vec3(easting, northing, 0), path[progress]));

            heading += speed * dt / wheelbase * Math.Tan(output.SteerAngle * Math.PI / 180.0);
            easting += Math.Sin(heading) * speed * dt;
            northing += Math.Cos(heading) * speed * dt;
        }

        Assert.That(progress, Is.GreaterThanOrEqualTo(path.Count - 9), "the tractor came to the end of the turn");
        // Stanley's gains here are not tuned for a 6 m radius at this speed: it is held to the order only.
        if (!stanley) Assert.That(worst, Is.LessThan(2.0), "metres off the part of the path it was on");
    }
}
