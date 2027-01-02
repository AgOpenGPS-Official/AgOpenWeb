// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Services.YouTurn;

namespace AgOpenWeb.Services.Tests.YouTurn;

/// <summary>
/// The opening between the ends of a curve made almost all the way round a field. Too narrow for a
/// turn is no opening; with the ends 1 to 2 m apart it threw instead, and the GPS cycle was lost (#1394).
/// </summary>
[TestFixture]
public class CurveEndOpeningTests
{
    private static readonly (double E, double N)[] Square = { (0, 0), (200, 0), (200, 200), (0, 200) };

    /// <summary>Round the field 10 m inside its fence, the ends facing each other on the south side.</summary>
    private static List<Vec3> CurveWithGap(double gap)
    {
        var corners = new[] { (100 + gap / 2, 10.0), (190, 10), (190, 190), (10, 190), (10, 10), (100 - gap / 2, 10.0) };
        var points = new List<Vec3>();
        for (int i = 1; i < corners.Length; i++)
        {
            var (ae, an) = corners[i - 1];
            var (be, bn) = corners[i];
            double length = Math.Sqrt((be - ae) * (be - ae) + (bn - an) * (bn - an));
            double heading = Math.Atan2(be - ae, bn - an);
            int steps = (int)Math.Ceiling(length / 2);
            for (int k = i == 1 ? 0 : 1; k <= steps; k++)
                points.Add(new Vec3(ae + (be - ae) * k / steps, an + (bn - an) * k / steps, heading));
        }
        return points;
    }

    private static CurveEndOpening.TurnField? Build(double gap)
    {
        var outer = new BoundaryPolygon();
        foreach (var (e, n) in Square) outer.Points.Add(new BoundaryPoint(e, n, 0));
        outer.UpdateBounds();
        var headland = Square.Select(p => new Vec3(p.E == 0 ? 20 : 180, p.N == 0 ? 20 : 180, 0)).ToList();
        return CurveEndOpening.Build(CurveWithGap(gap), new Boundary { OuterBoundary = outer }, headland, 12);
    }

    [TestCase(1.0)]
    [TestCase(1.5)]
    [TestCase(1.99)]
    [TestCase(2.0)]
    [TestCase(3.9)]
    public void EndsTooCloseForATurn_AreNoOpening(double gap)
    {
        Assert.That(CurveProcessing.EndsFacingEachOther(CurveWithGap(gap)), Is.EqualTo((true, true)), "the ends face each other");
        Assert.That(Build(gap), Is.Null);
    }

    [Test]
    public void AWideOne_IsAnOpening() => Assert.That(Build(40), Is.Not.Null);
}
