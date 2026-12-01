// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Models;

/// <summary>What is wrong with a boundary's shape. The ring is kept as it is; the operator
/// decides whether to edit it or record it again (#704).</summary>
public static class BoundaryChecks
{
    /// <summary>The first problem found, worded for the operator with its place in field
    /// metres, or null when the rings are sound. Outer ring first, then each inner one.</summary>
    public static string? Describe(Boundary boundary)
    {
        if (boundary.OuterBoundary is { } outer && GeometryMath.FindSelfCrossing(outer.Points) is { } o)
            return $"The boundary crosses itself near {At(o)}: area and edges are wrong there";

        for (int i = 0; i < boundary.InnerBoundaries.Count; i++)
        {
            var inner = boundary.InnerBoundaries[i];
            if (GeometryMath.FindSelfCrossing(inner.Points) is { } x)
                return $"Inner boundary {i + 1} crosses itself near {At(x)}: area and edges are wrong there";
            if (boundary.OuterBoundary is { } o2 && Crosses(o2.Points, inner.Points) is { } y)
                return $"Inner boundary {i + 1} sticks out of the outer boundary near {At(y)}";
        }
        return null;
    }

    private static (double, double)? Crosses(System.Collections.Generic.IReadOnlyList<BoundaryPoint> a,
        System.Collections.Generic.IReadOnlyList<BoundaryPoint> b)
    {
        for (int i = 0; i < a.Count; i++)
        {
            var p = a[i]; var q = a[(i + 1) % a.Count];
            for (int j = 0; j < b.Count; j++)
            {
                var r = b[j]; var s = b[(j + 1) % b.Count];
                if (GeometryMath.SegmentsCross(p.Easting, p.Northing, q.Easting, q.Northing,
                                               r.Easting, r.Northing, s.Easting, s.Northing))
                    return ((r.Easting + s.Easting) / 2, (r.Northing + s.Northing) / 2);
            }
        }
        return null;
    }

    private static string At((double E, double N) p) =>
        string.Create(CultureInfo.InvariantCulture, $"E {p.E:F0} m, N {p.N:F0} m");
}
