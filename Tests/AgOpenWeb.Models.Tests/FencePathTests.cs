// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Guidance;

namespace AgOpenWeb.Models.Tests;

/// <summary>
/// A curve drawn between two taps on the fence follows the fence the shorter way round, as
/// AgOpenGPS's FormABDraw makes a curve from two picks on the boundary.
/// </summary>
[TestFixture]
public class FencePathTests
{
    // A 100 x 60 m field, clockwise from the south-west corner.
    private static readonly List<Vec2> Ring = new() { new(0, 0), new(0, 60), new(100, 60), new(100, 0) };

    private static double ToFence(Vec3 p) => FencePath.Project(Ring, new Vec2(p.Easting, p.Northing)).Distance;

    [Test]
    public void Run_round_a_corner_takes_the_fence_the_shorter_way()
    {
        // West side to north side: round the north-west corner (40 m), not the other three sides (280 m).
        var run = FencePath.ShorterRun(Ring, new Vec2(0, 40), new Vec2(20, 60));

        Assert.Multiple(() =>
        {
            Assert.That(run.All(p => ToFence(p) < 1e-9), "on the fence");
            Assert.That(run.Any(p => p.Easting == 0 && p.Northing == 60), "through the corner");
            Assert.That(run.Zip(run.Skip(1), (a, b) => Math.Sqrt(Math.Pow(b.Easting - a.Easting, 2) + Math.Pow(b.Northing - a.Northing, 2))).Max(),
                Is.LessThanOrEqualTo(1.0 + 1e-9), "a point every metre");
            Assert.That(run[0].Northing, Is.EqualTo(40).Within(1e-9));
            Assert.That(run[^1].Easting, Is.EqualTo(20).Within(1e-9));
        });
    }

    [Test]
    public void Run_the_other_way_round_when_that_is_shorter()
    {
        // North side near the east end to the east side: round the north-east corner, against the ring order.
        var run = FencePath.ShorterRun(Ring, new Vec2(100, 30), new Vec2(80, 60));
        Assert.That(run.Any(p => p.Easting == 100 && p.Northing == 60), "through the north-east corner");
        Assert.That(run.All(p => p.Easting >= 80 - 1e-9), "not round the west end");
    }

    [Test]
    public void Run_along_one_side_stays_on_it()
    {
        var run = FencePath.ShorterRun(Ring, new Vec2(10, 60), new Vec2(70, 60));
        Assert.That(run.All(p => Math.Abs(p.Northing - 60) < 1e-9 && p.Easting >= 10 - 1e-9 && p.Easting <= 70 + 1e-9));
    }

    // A rounded outline as driven round: a point every few metres, bending everywhere.
    private static List<Vec2> Rounded() => Enumerable.Range(0, 90)
        .Select(i => 2 * Math.PI * i / 90)
        .Select(a => (a, r: 90 + 25 * Math.Cos(2 * a) + 12 * Math.Sin(3 * a)))
        .Select(q => new Vec2(q.r * Math.Sin(q.a), q.r * Math.Cos(q.a)))
        .ToList();

    // The page sends a tap to the millimetre.
    private static Vec3 Tap(Vec2 at) => new(Math.Round(at.Easting, 3), Math.Round(at.Northing, 3), 0);

    private static double Heading(Vec3 a, Vec3 b) => Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing);

    private static double DegreesApart(double a, double b) => Math.Abs(Math.IEEERemainder(a - b, 2 * Math.PI)) * 180 / Math.PI;

    [Test]
    public void A_line_drawn_from_corner_to_corner_of_the_fence_starts_and_ends_the_way_the_fence_goes()
    {
        var ring = Rounded();
        Assert.Multiple(() =>
        {
            for (int a = 0; a < ring.Count; a++)
            {
                // 20 corners on, clockwise as the ring is, then the same two taps the other way.
                int b = (a + 20) % ring.Count;
                double out_ = Math.Atan2(ring[(a + 1) % ring.Count].Easting - ring[a].Easting, ring[(a + 1) % ring.Count].Northing - ring[a].Northing);
                double in_ = Math.Atan2(ring[b].Easting - ring[b - 1 < 0 ? ring.Count - 1 : b - 1].Easting, ring[b].Northing - ring[b - 1 < 0 ? ring.Count - 1 : b - 1].Northing);

                var there = FencePath.Follow(ring, new[] { Tap(ring[a]), Tap(ring[b]) })!;
                Assert.That(DegreesApart(Heading(there[0], there[1]), out_), Is.LessThan(1), $"start at corner {a}");
                Assert.That(DegreesApart(Heading(there[^2], there[^1]), in_), Is.LessThan(1), $"end at corner {b}");

                var back = FencePath.Follow(ring, new[] { Tap(ring[b]), Tap(ring[a]) })!;
                Assert.That(DegreesApart(Heading(back[0], back[1]), in_ + Math.PI), Is.LessThan(1), $"start at corner {b}, back");
                Assert.That(DegreesApart(Heading(back[^2], back[^1]), out_ + Math.PI), Is.LessThan(1), $"end at corner {a}, back");
            }
        });
    }

    [Test]
    public void The_same_corner_tapped_twice_at_the_end_does_not_turn_the_line_there()
    {
        var ring = Rounded();
        var once = FencePath.Follow(ring, new[] { Tap(ring[10]), Tap(ring[30]) })!;
        var twice = FencePath.Follow(ring, new[] { Tap(ring[10]), Tap(ring[30]), Tap(ring[30]) })!;
        Assert.That(twice, Is.EqualTo(once));
    }

    [Test]
    public void Only_the_taps_on_the_fence_are_joined_along_it()
    {
        var path = FencePath.Follow(Ring, new[] { new Vec3(0, 40, 0), new Vec3(20, 60, 0), new Vec3(50, 30, 0) })!;
        Assert.Multiple(() =>
        {
            Assert.That(path.Any(p => p.Easting == 0 && p.Northing == 60), "through the corner between the two on the fence");
            Assert.That((path[^1].Easting, path[^1].Northing), Is.EqualTo((50.0, 30.0)));
            Assert.That((path[^2].Easting, path[^2].Northing), Is.EqualTo((20.0, 60.0)), "straight from the fence to the one inside");
            Assert.That(FencePath.Follow(Ring, new[] { new Vec3(0, 40, 0), new Vec3(50, 30, 0) }), Is.Null, "one on the fence only");
        });
    }
}
