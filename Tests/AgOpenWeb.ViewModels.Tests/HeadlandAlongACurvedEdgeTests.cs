// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Headland;
using AgOpenWeb.Services.Headland;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// A headland along a curved side of a field (#1263, Tobi's field): a straight bottom and right
/// side with few points and a curved side with many. A curve tapped from corner to corner came
/// out as the two straight sides (the arc was picked by its number of points), and with the arc
/// right the strip along the curve was kept as the working area and the field cut away (the side
/// was picked by the vertex average, which lies in that strip).
/// </summary>
[TestFixture]
public class HeadlandAlongACurvedEdgeTests
{
    // (0,0) → (200,0) → (200,60), then a quarter ellipse of 39 points back to (0,0): 233 m of curve
    // against 260 m of straight sides.
    private static List<BoundaryPoint> Field()
    {
        var pts = new List<BoundaryPoint> { new(0, 0, 0), new(200, 0, 0), new(200, 60, 0) };
        for (int k = 1; k < 40; k++)
        {
            double a = k * Math.PI / 2 / 40;
            pts.Add(new BoundaryPoint(200 - 200 * Math.Sin(a), 60 * Math.Cos(a), 0));
        }
        return pts;
    }

    private static MainViewModel Vm()
    {
        var vm = new MainViewModelBuilder().Build();
        var bnd = new Boundary { OuterBoundary = new BoundaryPolygon { Points = Field() } };
        bnd.OuterBoundary.UpdateBounds();
        vm.State.Field.CurrentBoundary = bnd;
        return vm;
    }

    // 5 m in from the middle of the curve (in the 15 m strip), and a point well clear of it.
    private static readonly (double e, double n) InTheStrip = (200 - 200 * Math.Sin(Math.PI / 4) + 2, 60 * Math.Cos(Math.PI / 4) - 4.5);
    private static readonly (double e, double n) InTheField = (150, 10);

    [Test]
    public void A_curve_tapped_from_corner_to_corner_runs_along_the_curve_and_keeps_the_field()
    {
        var vm = Vm();
        vm.RemoteCreateHeadlandFromMapPoints(isCurve: true, 15, 200, 60, 0, 0);

        var seg = vm.HeadlandSegments.Single();
        var line = vm.State.Field.HeadlandLine!;
        Assert.Multiple(() =>
        {
            Assert.That(seg.BoundaryPoints, Has.Count.EqualTo(41), "the curve's points, not the two straight sides");
            Assert.That(GeometryMath.IsPointInPolygon(line, InTheStrip.e, InTheStrip.n), Is.False, "the strip along the curve is headland");
            Assert.That(GeometryMath.IsPointInPolygon(line, InTheField.e, InTheField.n), Is.True, "the rest of the field is worked");
        });
    }

    [Test]
    public void The_working_area_is_the_side_without_the_segment_s_strip()
    {
        var field = Field();
        var curve = field.Skip(2).Append(field[0]).Select(p => new Vec3(p.Easting, p.Northing, 0)).ToList();
        var seg = new HeadlandSegment
        {
            Name = "Curve", Type = HeadlandSegmentType.Curve, Offset = 15, BoundaryPoints = curve,
            StartExtension = 300, EndExtension = 300,
        };
        var polygon = new BoundaryPolygon { Points = field };
        HeadlandSegmentBuilder.ComputeSegmentOffset(seg, polygon);

        var (line, cuts) = HeadlandSegmentBuilder.Build(new[] { seg }, polygon, NullLogger.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(cuts, Is.EqualTo(1));
            Assert.That(GeometryMath.IsPointInPolygon(line, InTheStrip.e, InTheStrip.n), Is.False, "the strip is not kept");
            Assert.That(GeometryMath.IsPointInPolygon(line, InTheField.e, InTheField.n), Is.True, "the field is");
        });
    }

    // The corner of a recorded edge (Tobi's, moved to start at 0,0): steps of 1 to 3 m that turn
    // back and forth, against a 30 m offset. Its offset doubled back toward the edge, a spur into
    // the field.
    [Test]
    public void A_curve_s_offset_stays_the_offset_away_from_a_jittery_edge()
    {
        var edge = new (double e, double n)[]
        {
            (0, 0), (0.53, 1.28), (1.00, 4.80), (1.46, 6.66), (2.25, 8.51), (2.37, 9.36), (3.49, 10.89), (3.96, 12.01),
            (5.89, 13.80), (6.53, 15.01), (7.57, 16.12), (9.64, 17.59), (10.36, 18.56), (11.94, 19.41), (14.25, 21.19),
            (16.41, 21.99), (21.15, 24.24), (26.07, 25.95), (27.55, 26.70), (36.17, 28.95), (41.50, 29.85), (51.09, 32.03),
            (54.32, 32.54), (61.46, 33.09), (75.87, 33.48), (95.88, 34.27), (109.09, 34.55), (123.43, 34.38),
            (132.80, 34.91), (139.40, 34.91), (140.89, 34.58), (141.81, 34.55), (147.85, 34.92), (148.73, 34.86),
            (149.57, 34.29), (153.49, 34.13), (156.03, 33.35), (160.30, 32.85), (161.56, 32.91), (162.52, 32.15),
            (164.95, 31.52), (165.86, 30.64), (167.70, 30.21),
        }.Select(p => new Vec3(p.e, p.n, 0)).ToList();
        var field = new List<BoundaryPoint>(edge.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0))) { new(158, -34, 0) };
        var seg = new HeadlandSegment { Name = "Curve", Type = HeadlandSegmentType.Curve, Offset = 30, BoundaryPoints = edge };

        HeadlandSegmentBuilder.ComputeSegmentOffset(seg, new BoundaryPolygon { Points = field });

        var inner = seg.OffsetPoints.Skip(1).SkipLast(1).ToList();
        Assert.That(inner, Is.Not.Empty);
        double nearest = inner.Min(p => edge.Zip(edge.Skip(1)).Min(s => DistanceToSegment(p, s.First, s.Second)));
        Assert.That(nearest, Is.GreaterThan(30 * 0.98), "no point of the offset comes back toward the edge");
    }

    private static double DistanceToSegment(Vec3 p, Vec3 a, Vec3 b)
    {
        double dx = b.Easting - a.Easting, dy = b.Northing - a.Northing, l2 = dx * dx + dy * dy;
        double t = l2 > 0 ? Math.Clamp(((p.Easting - a.Easting) * dx + (p.Northing - a.Northing) * dy) / l2, 0, 1) : 0;
        return Math.Sqrt(Math.Pow(a.Easting + t * dx - p.Easting, 2) + Math.Pow(a.Northing + t * dy - p.Northing, 2));
    }
}
