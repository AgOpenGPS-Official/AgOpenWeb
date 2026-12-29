// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Models.Track;

/// <summary>
/// The A and the B the operator put for a line, on the field's plane. A line made on the map, driven or taken from the
/// boundary is run on past them, straight, until it is outside the fence, so that the U-turns find where each pass leaves
/// the field: its first and last points are the run-on's, not the places touched. AgOpenGPS keeps the two places beside the
/// curve (<c>CTrk.ptA</c>, <c>ptB</c>) and draws the letters A and B on them. Only the letters read this: the line steered,
/// its passes and its U-turns are its points'. Kept in <c>field.geojson</c> as <c>placedA</c> and <c>placedB</c>.
/// </summary>
public sealed record PlacedEnds(Vec2 A, Vec2 B)
{
    // Two points this near are one place: a track's points come back from the file to the millimetre.
    private const double SamePlaceM = 0.01;

    public PlacedEnds(Vec3 a, Vec3 b) : this(new Vec2(a.Easting, a.Northing), new Vec2(b.Easting, b.Northing)) { }

    /// <summary>Whether they can be kept: two places, not one (nor a number that is not finite).</summary>
    public bool IsKept => GeometryMath.Distance(A, B) is > SamePlaceM and < double.PositiveInfinity;

    /// <summary>The same line driven the other way: A and B change places.</summary>
    public PlacedEnds Swapped() => new(B, A);

    /// <summary>The line's points put by hand in the map's editor: an end whose stretch was moved is now where the operator
    /// put it, the other stays.</summary>
    public PlacedEnds Reshaped(IReadOnlyList<Vec3> before, IReadOnlyList<Vec3> after)
    {
        if (before.Count < 2 || after.Count < 2) return this;
        bool sameA = Same(before[0], after[0]) && Same(before[1], after[1]);
        bool sameB = Same(before[^1], after[^1]) && Same(before[^2], after[^2]);
        var ends = new PlacedEnds(after[0], after[^1]);
        return new PlacedEnds(sameA ? A : ends.A, sameB ? B : ends.B);
    }

    /// <summary>
    /// Where <paramref name="track"/>'s letters go when not at its two ends: on the line, at the place nearest each point
    /// put, so they follow a line moved to the side, smoothed or cut back. Null, for the line's ends, with no points kept,
    /// on a closed line, and where A would not come before B along it.
    /// </summary>
    public static (Vec2 A, Vec2 B)? OnLine(Track track)
    {
        if (track.Placed is not { IsKept: true } placed || track.IsClosed || track.Points.Count < 2) return null;
        var (a, alongA) = Nearest(track.Points, placed.A, last: false);
        var (b, alongB) = Nearest(track.Points, placed.B, last: true);
        return alongB - alongA > SamePlaceM ? (a, b) : null;
    }

    // The place on the line nearest a point, and how far along the line it is. Where the line comes by it twice, the first
    // time for A and the last for B.
    private static (Vec2 Place, double Along) Nearest(IReadOnlyList<Vec3> points, Vec2 to, bool last)
    {
        var best = (Place: new Vec2(points[0].Easting, points[0].Northing), Along: 0.0);
        double bestDistance = double.MaxValue, along = 0;
        for (int i = 1; i < points.Count; i++)
        {
            double e = points[i - 1].Easting, n = points[i - 1].Northing;
            double de = points[i].Easting - e, dn = points[i].Northing - n;
            double length = Math.Sqrt(de * de + dn * dn);
            double f = length > 0 ? Math.Clamp(((to.Easting - e) * de + (to.Northing - n) * dn) / (length * length), 0, 1) : 0;
            var place = new Vec2(e + de * f, n + dn * f);
            double distance = GeometryMath.Distance(place, to);
            if (distance < bestDistance || (last && distance <= bestDistance))
            {
                bestDistance = distance;
                best = (place, along + length * f);
            }
            along += length;
        }
        return best;
    }

    private static bool Same(Vec3 a, Vec3 b) => GeometryMath.Distance(a, b) <= SamePlaceM;
}
