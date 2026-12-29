// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>All Edges: straight sides become AB lines, a curved side an AB curve (#365).</summary>
[TestFixture]
public class BoundaryEdgeTracksTests
{
    // Boundary points every metre or so along a side, like a densified boundary.
    private static void Side(List<BoundaryPoint> pts, double e0, double n0, double e1, double n1)
    {
        int steps = (int)Math.Ceiling(Math.Sqrt((e1 - e0) * (e1 - e0) + (n1 - n0) * (n1 - n0)));
        for (int i = 0; i < steps; i++)
            pts.Add(new BoundaryPoint(e0 + (e1 - e0) * i / steps, n0 + (n1 - n0) * i / steps, 0));
    }

    private static List<BoundaryPoint> Rectangle()
    {
        var pts = new List<BoundaryPoint>();
        Side(pts, 0, 0, 0, 200);
        Side(pts, 0, 200, 100, 200);
        Side(pts, 100, 200, 100, 0);
        Side(pts, 100, 0, 0, 0);
        return pts;
    }

    // A 100 × 200 m field whose east side bows out 30 m in an arc.
    private static List<BoundaryPoint> CurvedEastSide()
    {
        var pts = new List<BoundaryPoint>();
        Side(pts, 0, 0, 0, 200);
        Side(pts, 0, 200, 100, 200);
        // Circle through (100,200), (130,100), (100,0): centre (-51.67,100), radius 181.67.
        double cx = -51.6667, r = 181.6667, a0 = Math.Asin(100 / r);
        for (int i = 0; i < 210; i++)
        {
            double a = a0 - 2 * a0 * i / 210;
            pts.Add(new BoundaryPoint(cx + r * Math.Cos(a), 100 + r * Math.Sin(a), 0));
        }
        Side(pts, 100, 0, 0, 0);
        return pts;
    }

    [Test]
    public void Rectangle_gives_four_AB_lines()
    {
        var tracks = BoundaryEdgeTracks.Build(Rectangle());
        Assert.That(tracks, Has.Count.EqualTo(4));
        Assert.That(tracks.All(t => t.Type == TrackType.ABLine && t.Points.Count == 2), Is.True);
    }

    // The rectangle as a driven boundary: corners rounded at a 6 m radius, a point every metre.
    private static List<BoundaryPoint> RoundedRectangle()
    {
        const double R = 6;
        var pts = new List<BoundaryPoint>();
        void Corner(double ce, double cn, double fromDeg)
        {
            for (int i = 0; i < 9; i++)
            {
                double a = (fromDeg - i * 10) * Math.PI / 180;
                pts.Add(new BoundaryPoint(ce + R * Math.Cos(a), cn + R * Math.Sin(a), 0));
            }
        }
        Side(pts, 0, R, 0, 200 - R); Corner(R, 200 - R, 180);
        Side(pts, R, 200, 100 - R, 200); Corner(100 - R, 200 - R, 90);
        Side(pts, 100, 200 - R, 100, R); Corner(100 - R, R, 0);
        Side(pts, 100 - R, 0, R, 0); Corner(R, R, 270);
        return pts;
    }

    [Test]
    public void Rounded_corners_still_split_the_sides()
    {
        var tracks = BoundaryEdgeTracks.Build(RoundedRectangle());
        Assert.That(tracks, Has.Count.EqualTo(4));
        Assert.That(tracks.All(t => t.Type == TrackType.ABLine), Is.True);
    }

    [Test]
    public void Each_line_lies_on_its_side()
    {
        // The west side is e = 0 from n = 0 to 200: the line runs along it, past both ends.
        foreach (var field in new[] { Rectangle(), RoundedRectangle() })
        {
            var west = BoundaryEdgeTracks.Build(field).Single(t => t.Points.All(p => Math.Abs(p.Easting) < 0.05));
            Assert.That(west.Points.Min(p => p.Northing), Is.LessThan(-40));
            Assert.That(west.Points.Max(p => p.Northing), Is.GreaterThan(240));
        }
    }

    [Test]
    public void Curved_side_becomes_a_curve_that_follows_it()
    {
        var tracks = BoundaryEdgeTracks.Build(CurvedEastSide());
        Assert.That(tracks, Has.Count.EqualTo(4));
        Assert.That(tracks.Count(t => t.Type == TrackType.ABLine), Is.EqualTo(3));

        var curve = tracks.Single(t => t.Type == TrackType.Curve);
        Assert.Multiple(() =>
        {
            Assert.That(curve.IsClosed, Is.False);
            // It follows the bow: its furthest point east is the arc's apex, not the chord.
            var inField = curve.Points.Where(p => p.Northing is > 0 and < 200).ToList();
            Assert.That(inField.Max(p => p.Easting), Is.EqualTo(130).Within(1.0));
            // And runs past both corners, like the AB lines.
            Assert.That(curve.Points.Min(p => p.Northing), Is.LessThan(-40));
            Assert.That(curve.Points.Max(p => p.Northing), Is.GreaterThan(240));
        });
    }

    [Test]
    public void Curve_headings_point_along_the_curve()
    {
        var curve = BoundaryEdgeTracks.Build(CurvedEastSide()).Single(t => t.Type == TrackType.Curve);
        var p = curve.Points;
        for (int i = 0; i < p.Count - 1; i++)
        {
            double h = Math.Atan2(p[i + 1].Easting - p[i].Easting, p[i + 1].Northing - p[i].Northing);
            double d = Math.Abs(Math.IEEERemainder(p[i].Heading - h, 2 * Math.PI));
            Assert.That(d, Is.LessThan(0.035), $"point {i}"); // 2°: the extensions follow a smoothed end direction
        }
    }

    [Test]
    public void Wobble_within_a_metre_stays_an_AB_line()
    {
        var pts = Rectangle();
        for (int i = 0; i < pts.Count; i++)
            if (pts[i].Easting == 0 && pts[i].Northing is > 0 and < 200)
                pts[i] = new BoundaryPoint(0.6 * Math.Sin(pts[i].Northing / 7), pts[i].Northing, 0);
        Assert.That(BoundaryEdgeTracks.Build(pts).All(t => t.Type == TrackType.ABLine), Is.True);
    }

    [Test]
    public void Round_field_gives_no_edges()
    {
        var pts = Enumerable.Range(0, 360)
            .Select(i => new BoundaryPoint(100 * Math.Cos(i * Math.PI / 180), 100 * Math.Sin(i * Math.PI / 180), 0))
            .ToList();
        Assert.That(BoundaryEdgeTracks.Build(pts), Is.Empty);
    }

    // The outer boundary in the bug report dump of #933 (23 Nov 2026), in metres from the field's
    // origin: four points tapped on the map, 4.27 ha. All Edges made no track and said nothing,
    // and Longest Edge fell back to "Boundary Edge 1", its round-field answer.
    private static List<BoundaryPoint> Issue933DrawnField() => new()
    {
        new BoundaryPoint(-69.5, -151.7, 0),
        new BoundaryPoint(100.9, -33.1, 0),
        new BoundaryPoint(212.7, -208.4, 0),
        new BoundaryPoint(39.1, -322.3, 0),
    };

    [Test]
    public void A_field_drawn_with_four_points_gives_four_AB_lines()
    {
        var pts = Issue933DrawnField();

        var sides = BoundaryEdgeTracks.BuildSides(pts);

        Assert.That(sides, Has.Count.EqualTo(4), "A boundary with a point at each corner and none between has four sides");
        Assert.That(sides.All(s => s.Track.Type == TrackType.ABLine && s.Track.Points.Count == 2), Is.True);
        // Each line lies on its side: both corners are on it.
        for (int k = 0; k < 4; k++)
        {
            var line = sides[k].Track.Points;
            double h = line[0].Heading, ue = Math.Sin(h), un = Math.Cos(h);
            foreach (var corner in new[] { pts[k], pts[(k + 1) % 4] })
            {
                double off = (corner.Easting - line[0].Easting) * un - (corner.Northing - line[0].Northing) * ue;
                Assert.That(Math.Abs(off), Is.LessThan(0.01), $"side {k + 1}");
            }
        }
        Assert.That(sides.Select(s => s.Length).Max(), Is.EqualTo(207.9).Within(0.5), "the longest side, corner to corner");
    }

    [Test]
    public void A_drawn_field_with_a_point_on_one_side_still_gives_four_lines()
    {
        // One more tap half way along the first side: it is not a corner, the four others are,
        // each a run of its own though they follow one another round the ring.
        var pts = Issue933DrawnField();
        pts.Insert(1, new BoundaryPoint((pts[0].Easting + pts[1].Easting) / 2, (pts[0].Northing + pts[1].Northing) / 2, 0));

        var tracks = BoundaryEdgeTracks.Build(pts);

        Assert.That(tracks, Has.Count.EqualTo(4));
        Assert.That(tracks.All(t => t.Type == TrackType.ABLine), Is.True);
    }

    // A field drawn on the aerial picture with a curved side (#1200, 26 Dec 2026, a field of the same shape): the
    // side leaves the corner on a short first step and bends hardest in its first metres, as a hand-drawn curve
    // does. Its point 6.5 m from the corner bends 16° and, with the 12° of the next, some 25° over the span: past
    // the corner turn, and more than a span from the corner, so it was a corner of its own and the side's first
    // 6.5 m a track of their own ("Edge 1 (6m)") beside the curve. A drawn corner turns at its own point.
    private static List<BoundaryPoint> DrawnFieldWithCurvedSide()
    {
        var pts = new List<BoundaryPoint> { new(0, 0, 0) };
        double e = 0, n = 0, heading = 40;
        var steps = new (double Length, double TurnAfter)[]
        {
            (6.5, 16), (4.4, 12), (9.4, 15), (7.2, 2.5), (10, 5), (9, -1), (10, 3), (12, 3), (12, -1.5),
            (14, 8), (11, 0), (11, 2), (11, 0), (14, 0), (14, 7), (15, -2), (10, 0),
        };
        foreach (var (length, turnAfter) in steps)
        {
            e += length * Math.Sin(heading * Math.PI / 180);
            n += length * Math.Cos(heading * Math.PI / 180);
            pts.Add(new BoundaryPoint(e, n, 0));
            heading += turnAfter;
        }
        // The end of the curve is a corner: straight down the east side, then straight back to the first corner.
        pts.Add(new BoundaryPoint(e - 25, n - 65, 0));
        return pts;
    }

    [Test]
    public void A_drawn_curved_side_that_bends_hard_by_its_corner_is_one_track()
    {
        var sides = BoundaryEdgeTracks.BuildSides(DrawnFieldWithCurvedSide());

        Assert.That(sides.Select(s => s.Track.Name).ToList(), Has.Count.EqualTo(3), string.Join(", ", sides.Select(s => s.Track.Name)));
        Assert.That(sides.Count(s => s.Track.Type == TrackType.Curve), Is.EqualTo(1), "the curved side");
        Assert.That(sides.Single(s => s.Track.Type == TrackType.Curve).Length, Is.EqualTo(180.5).Within(0.5),
            "from the first corner, all of the side");
    }

    [Test]
    public void A_drawn_triangle_gives_three_lines()
    {
        var pts = new List<BoundaryPoint> { new(0, 0, 0), new(0, 150, 0), new(120, 0, 0) };

        Assert.That(BoundaryEdgeTracks.Build(pts), Has.Count.EqualTo(3));
    }

    // #1286: a field drawn on the map. The south and east sides have a point at each corner (the south side
    // three more along it); the north-west side is a curve drawn by hand, a point every metre or two that
    // wanders 0.3 m, bending hard for its first 15 m. Metres east and north of the field's origin; the
    // corners are points 0 (south-west), 42 (north-east) and 44 (south-east).
    private static List<BoundaryPoint> DrawnCurveBetweenLongSides() => new (double E, double N)[]
    {
        (-77.8, -24.2), (-77.3, -22.9), (-76.8, -19.4), (-76.3, -17.6), (-75.6, -15.7), (-75.4, -14.9), (-74.3, -13.3), (-73.9, -12.2),
        (-71.9, -10.5), (-71.3, -9.3), (-70.3, -8.1), (-68.2, -6.7), (-67.5, -5.7), (-65.9, -4.9), (-63.6, -3.1), (-61.4, -2.3),
        (-56.7, -0.1), (-51.8, 1.6), (-50.3, 2.4), (-41.7, 4.6), (-36.4, 5.5), (-26.8, 7.7), (-23.6, 8.2), (-16.5, 8.7),
        (-2.1, 9.1), (17.9, 9.9), (31.1, 10.2), (45.4, 10.0), (54.7, 10.5), (61.3, 10.5), (62.8, 10.2), (63.7, 10.2),
        (69.8, 10.5), (70.6, 10.5), (71.5, 9.9), (75.4, 9.8), (77.9, 9.0), (82.2, 8.5), (83.5, 8.5), (84.4, 7.8),
        (86.8, 7.2), (87.7, 6.3), (89.6, 5.9), (82.7, -25.7), (75.9, -57.3), (37.4, -49.0), (-1.0, -40.8), (-39.4, -32.5),
    }.Select(p => new BoundaryPoint(p.E, p.N, 0)).ToList();

    [Test]
    public void A_hand_drawn_curve_between_two_long_sides_gives_the_three_sides_between_their_corners()
    {
        var field = DrawnCurveBetweenLongSides();
        var sides = BoundaryEdgeTracks.BuildSides(field);
        // It gave a 167 m curve that began 13 m after the south-west corner and ended 3 m before the north-east
        // one, the east side as a "curve" with those 3 m on its end, and the south side with those 13 m on its.
        Assert.That(sides.Select(s => s.Track.Type), Is.EqualTo(new[] { TrackType.Curve, TrackType.ABLine, TrackType.ABLine }));
        Assert.That(sides[0].Length, Is.EqualTo(183).Within(1), "the curve, corner to corner");
        Assert.That(sides[1].Length, Is.EqualTo(64.6).Within(0.5), "the east side");
        Assert.That(sides[2].Length, Is.EqualTo(157.2).Within(0.5), "the south side");

        // The east side's line lies on the east side, and the south side's on the south side.
        static double Off(AgOpenWeb.Models.Track.Track line, BoundaryPoint p)
        {
            var a = line.Points[0];
            return Math.Abs((p.Easting - a.Easting) * Math.Cos(a.Heading) - (p.Northing - a.Northing) * Math.Sin(a.Heading));
        }
        foreach (int i in new[] { 42, 43, 44 }) Assert.That(Off(sides[1].Track, field[i]), Is.LessThan(0.05), $"east side, point {i}");
        foreach (int i in new[] { 44, 45, 46, 47, 0 }) Assert.That(Off(sides[2].Track, field[i]), Is.LessThan(0.05), $"south side, point {i}");
    }

    [Test]
    public void A_curve_runs_through_a_corner_that_turns_at_one_point()
    {
        // The curve was cut 6 m short of each corner (as for a driven boundary's rounded corners) and went on
        // straight from there: where it bends by the corner it passed 2 m from the corner.
        var field = DrawnCurveBetweenLongSides();
        var curve = BoundaryEdgeTracks.Build(field)[0];
        foreach (int corner in new[] { 0, 42 })
            Assert.That(curve.Points.Min(p => GeometryMath.Distance(p.Easting, p.Northing, field[corner].Easting, field[corner].Northing)),
                Is.LessThan(0.01), $"through corner {corner}");
        // And still on past both, as far as an AB line runs past its corners.
        Assert.That(GeometryMath.Distance(curve.Points[0].Easting, curve.Points[0].Northing, field[0].Easting, field[0].Northing), Is.GreaterThan(BoundaryEdgeTracks.LineExtension - 1));
        Assert.That(GeometryMath.Distance(curve.Points[^1].Easting, curve.Points[^1].Northing, field[42].Easting, field[42].Northing), Is.GreaterThan(BoundaryEdgeTracks.LineExtension - 1));
    }
}
