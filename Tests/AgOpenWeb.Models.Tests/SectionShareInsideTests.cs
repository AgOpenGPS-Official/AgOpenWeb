// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Models.Tests;

/// <summary>
/// #1373: the share of a section inside the fence, against its points asked one by one, at every heading and for a fence that
/// lies at an angle. The section was laid down as its mirror image: right only driving due north or south.
/// </summary>
[TestFixture]
public class SectionShareInsideTests
{
    private const double Half = 1.5;

    private static BoundaryPolygon Field(double turnedDeg)
    {
        double c = Math.Cos(turnedDeg * Math.PI / 180), s = Math.Sin(turnedDeg * Math.PI / 180);
        var field = new BoundaryPolygon();
        foreach (var (a, b) in new[] { (0.0, 0.0), (200.0, 0.0), (200.0, 200.0), (0.0, 200.0) })
            field.Points.Add(new BoundaryPoint(a * c + b * s, -a * s + b * c, 0));
        field.UpdateBounds();
        return field;
    }

    [Test]
    public void The_share_inside_is_what_its_points_say([Values(0, 30, 45, 75)] double fieldTurned, [Values(0, 20, 45, 90, 135, 200, 270, 330)] double headingDeg)
    {
        var field = Field(fieldTurned);
        double c = Math.Cos(fieldTurned * Math.PI / 180), s = Math.Sin(fieldTurned * Math.PI / 180);
        double heading = headingDeg * Math.PI / 180, re = Math.Cos(heading), rn = -Math.Sin(heading); // to its right
        var rng = new Random(20270102);
        int onTheFence = 0;
        for (int k = 0; k < 400; k++)
        {
            // Within the section's reach of one of the sides.
            double along = rng.NextDouble() * 200, off = rng.NextDouble() * 4 - 2;
            var (a, b) = (k % 4) switch { 0 => (along, off), 1 => (along, 200 + off), 2 => (off, along), _ => (200 + off, along) };
            double e = a * c + b * s, n = -a * s + b * c;
            int inside = 0;
            for (int i = 0; i < 200; i++)
            {
                double x = -Half + (i + 0.5) * Half / 100;
                if (field.IsPointInside(e + re * x, n + rn * x)) inside++;
            }
            if (inside is > 0 and < 200) onTheFence++;
            Assert.That(field.GetSegmentBoundaryStatus(new Vec2(e, n), heading, Half).InsidePercent, Is.EqualTo(inside / 200.0).Within(0.011),
                FormattableString.Invariant($"section at ({e:F2}, {n:F2})"));
        }
        Assert.That(onTheFence, Is.GreaterThan(50), "too few of them lie across the fence");
    }
}
