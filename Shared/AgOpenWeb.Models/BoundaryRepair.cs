// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Models;

/// <summary>A proposed fix for a ring that crosses itself (#704). It only builds a new ring:
/// the operator sees it next to the old one and decides; nothing here changes a boundary.</summary>
public static class BoundaryRepair
{
    /// <summary>The ring with its self-crossings cut out, or null when it does not cross itself or
    /// the cutting leaves fewer than 3 points. At each crossing the ring splits into two closed
    /// parts; the larger one is kept, so a small twist goes and the field stays (a bow-tie, whose
    /// halves are alike, keeps one half: the operator checks the preview). The new point is the
    /// crossing itself.</summary>
    public static List<BoundaryPoint>? Repair(IReadOnlyList<BoundaryPoint> ring)
    {
        var pts = ring.Select(p => new BoundaryPoint(p.Easting, p.Northing, p.Heading)).ToList();
        bool changed = false;
        for (int guard = 0; guard <= ring.Count; guard++)
        {
            if (!FirstCrossing(pts, out int i, out int j, out var x)) return changed ? pts : null;
            var cross = new BoundaryPoint(x.E, x.N, pts[i].Heading);
            var loop = new List<BoundaryPoint> { cross };
            loop.AddRange(pts.GetRange(i + 1, j - i));
            var rest = pts.GetRange(0, i + 1);
            rest.Add(cross);
            rest.AddRange(pts.Skip(j + 1));
            pts = Area(loop) > Area(rest) ? loop : rest;
            if (pts.Count < 3) return null;
            changed = true;
        }
        return null; // did not settle: leave it to the operator
    }

    private static bool FirstCrossing(List<BoundaryPoint> p, out int i, out int j, out (double E, double N) x)
    {
        int n = p.Count;
        for (i = 0; i < n; i++)
        {
            BoundaryPoint a = p[i], b = p[(i + 1) % n];
            for (j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1) continue;
                BoundaryPoint c = p[j], d = p[(j + 1) % n];
                if (!GeometryMath.SegmentsCross(a.Easting, a.Northing, b.Easting, b.Northing,
                                                c.Easting, c.Northing, d.Easting, d.Northing)) continue;
                double r = (b.Easting - a.Easting) * (d.Northing - c.Northing) - (b.Northing - a.Northing) * (d.Easting - c.Easting);
                double t = ((c.Easting - a.Easting) * (d.Northing - c.Northing) - (c.Northing - a.Northing) * (d.Easting - c.Easting)) / r;
                x = (a.Easting + t * (b.Easting - a.Easting), a.Northing + t * (b.Northing - a.Northing));
                return true;
            }
        }
        j = 0; x = default;
        return false;
    }

    private static double Area(List<BoundaryPoint> p)
    {
        double s = 0;
        for (int k = 0; k < p.Count; k++)
        {
            var a = p[k]; var b = p[(k + 1) % p.Count];
            s += a.Easting * b.Northing - b.Easting * a.Northing;
        }
        return Math.Abs(s) / 2;
    }
}

/// <summary>A repaired copy of a boundary and what it changes, for the operator to check.</summary>
public sealed record BoundaryRepairProposal(Boundary Draft, int PointsRemoved, double OldHectares, double NewHectares);

public static class BoundaryRepairProposer
{
    /// <summary>A copy of <paramref name="boundary"/> with every self-crossing ring repaired
    /// (<see cref="BoundaryRepair.Repair"/>), or null when no ring crosses itself. The boundary
    /// given is not changed; rings that are sound are shared with the copy.</summary>
    public static BoundaryRepairProposal? Propose(Boundary boundary)
    {
        int removed = 0;
        BoundaryPolygon? Fix(BoundaryPolygon? ring)
        {
            if (ring == null || BoundaryRepair.Repair(ring.Points) is not { } points) return null;
            removed += ring.Points.Count - points.Count;
            return new BoundaryPolygon
            {
                Points = points, IsDriveThrough = ring.IsDriveThrough, IsHard = ring.IsHard,
                UnknownProperties = ring.UnknownProperties,
            };
        }

        var outer = Fix(boundary.OuterBoundary);
        bool any = outer != null;
        var inner = boundary.InnerBoundaries.Select(r => { var f = Fix(r); any |= f != null; return f ?? r; }).ToList();
        if (!any) return null;
        var draft = new Boundary
        {
            OuterBoundary = outer ?? boundary.OuterBoundary, InnerBoundaries = inner,
            HeadlandPolygon = boundary.HeadlandPolygon, IsActive = boundary.IsActive,
        };
        return new BoundaryRepairProposal(draft, removed, boundary.AreaHectares, draft.AreaHectares);
    }
}
