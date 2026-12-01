// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.Geometry;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// RoundCorners: every corner becomes an arc of the given radius and nothing else moves, so a
/// curve along the fence cuts a corner only as much as a turn of that radius needs.
/// </summary>
[TestFixture]
public class PolygonRoundCornersTests
{
    private readonly PolygonOffsetService _service = new();

    private static double DistanceToRing(List<Vec2> ring, double e, double n)
    {
        double best = double.MaxValue;
        for (int i = 0; i < ring.Count; i++)
        {
            var a = ring[i]; var b = ring[(i + 1) % ring.Count];
            best = Math.Min(best, GeometryMath.PointToSegmentDistance(new Vec2(e, n), a, b));
        }
        return best;
    }

    [Test]
    public void ASquaresCorners_BecomeArcsOfTheRadius()
    {
        var square = new List<Vec2> { new(0, 0), new(200, 0), new(200, 200), new(0, 200) };

        var r = _service.RoundCorners(square, 8);

        Assert.That(r, Is.Not.Null);
        // A 90° corner rounded to radius R passes R(√2 − 1) from the corner.
        Assert.That(DistanceToRing(r!, 0, 0), Is.EqualTo(8 * (Math.Sqrt(2) - 1)).Within(0.05));
        Assert.That(DistanceToRing(r!, 200, 200), Is.EqualTo(8 * (Math.Sqrt(2) - 1)).Within(0.05));
        // The sides stay put away from the corners.
        Assert.That(DistanceToRing(r!, 100, 0), Is.LessThan(0.01));
        Assert.That(DistanceToRing(r!, 0, 100), Is.LessThan(0.01));
    }

    [Test]
    public void AnInsideCorner_IsRoundedToo()
    {
        // L-shape: the inside corner at (100, 100) is a turn the other way.
        var l = new List<Vec2> { new(0, 0), new(200, 0), new(200, 100), new(100, 100), new(100, 200), new(0, 200) };

        var r = _service.RoundCorners(l, 8);

        Assert.That(r, Is.Not.Null);
        Assert.That(DistanceToRing(r!, 100, 100), Is.EqualTo(8 * (Math.Sqrt(2) - 1)).Within(0.05));
    }

    [Test]
    public void ASharpCornerOfALongSide_IsCutOnlyAsMuchAsTheRadiusNeeds()
    {
        // The case Chaikin smoothing got wrong: long sides meeting at 60°. Rounded to radius R,
        // the curve passes R(1/sin 30° − 1) = R from the corner, whatever the side lengths.
        var tri = new List<Vec2> { new(0, 0), new(800, 0), new(400, 800 * Math.Sin(Math.PI / 3)) };

        var r = _service.RoundCorners(tri, 8);

        Assert.That(r, Is.Not.Null);
        Assert.That(DistanceToRing(r!, 0, 0), Is.EqualTo(8.0).Within(0.05));
    }

    [Test]
    public void NoRadius_LeavesTheRingAsItIs()
    {
        var square = new List<Vec2> { new(0, 0), new(10, 0), new(10, 10), new(0, 10) };
        Assert.That(_service.RoundCorners(square, 0), Is.EqualTo(square));
    }

    // RoundOutsideCorners: the opening alone, for the wide U-turn's walk along the turn line.

    [Test]
    public void RoundOutsideCorners_RoundsAnOutsideCornerAndLeavesAnInsideOne()
    {
        var l = new List<Vec2> { new(0, 0), new(200, 0), new(200, 100), new(100, 100), new(100, 200), new(0, 200) };

        var pieces = _service.RoundOutsideCorners(l, 8);

        Assert.That(pieces, Has.Count.EqualTo(1));
        var r = pieces[0];
        Assert.That(DistanceToRing(r!, 0, 0), Is.EqualTo(8 * (Math.Sqrt(2) - 1)).Within(0.05), "outside corner rounded");
        Assert.That(DistanceToRing(r!, 100, 100), Is.LessThan(0.05), "inside corner as it was");
        Assert.That(DistanceToRing(r!, 150, 0), Is.LessThan(0.01), "a side stays put");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RoundOutsideCorners_KeepsTheWinding(bool clockwise)
    {
        var square = new List<Vec2> { new(0, 0), new(200, 0), new(200, 200), new(0, 200) };
        if (clockwise) square.Reverse();

        var pieces = _service.RoundOutsideCorners(square, 8);

        Assert.That(pieces, Has.Count.EqualTo(1));
        Assert.That(SignedArea(pieces[0]) > 0, Is.EqualTo(SignedArea(square) > 0));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RoundOutsideCorners_GivesEachPieceWhereANeckNarrowerThanTwiceTheRadiusSplitsTheArea(bool clockwise)
    {
        // Two squares joined by a neck 10 m wide: opened at 8 m the neck goes, two rings are left,
        // each with its outside corners rounded and its winding the input's.
        var dumbbell = new List<Vec2>
        {
            new(0, 0), new(100, 0), new(100, 45), new(140, 45), new(140, 0), new(240, 0),
            new(240, 100), new(140, 100), new(140, 55), new(100, 55), new(100, 100), new(0, 100),
        };
        if (clockwise) dumbbell.Reverse();

        var pieces = _service.RoundOutsideCorners(dumbbell, 8);

        Assert.That(pieces, Has.Count.EqualTo(2));
        var west = pieces.Single(p => p.Max(q => q.Easting) < 120);
        var east = pieces.Single(p => p.Min(q => q.Easting) > 120);
        Assert.Multiple(() =>
        {
            Assert.That(DistanceToRing(west, 0, 0), Is.EqualTo(8 * (Math.Sqrt(2) - 1)).Within(0.05), "the west square's corner rounded");
            Assert.That(DistanceToRing(east, 240, 100), Is.EqualTo(8 * (Math.Sqrt(2) - 1)).Within(0.05), "the east square's corner rounded");
            Assert.That(DistanceToRing(west, 50, 0), Is.LessThan(0.01), "a side stays put");
            Assert.That(pieces.All(p => SignedArea(p) > 0 == SignedArea(dumbbell) > 0), Is.True, "the input's winding");
        });
    }

    private static double SignedArea(List<Vec2> ring)
    {
        double a = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            var p = ring[i]; var q = ring[(i + 1) % ring.Count];
            a += p.Easting * q.Northing - q.Easting * p.Northing;
        }
        return a / 2;
    }
}
