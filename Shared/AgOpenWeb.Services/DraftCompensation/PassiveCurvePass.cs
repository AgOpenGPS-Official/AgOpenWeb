// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>Projects tractor and implement onto the same nominal curved pass.</summary>
internal static class PassiveCurvePass
{
    public static bool Supports(TrackModel track) => track.Points.Count >= 3 &&
        track.Type is TrackType.Curve or TrackType.BoundaryCurve or TrackType.BoundaryInner
            or TrackType.BoundaryOuter or TrackType.WaterPivot;

    private readonly record struct Projection(double Station, double Error, double Distance);

    public static bool TryError(IReadOnlyList<Vec3> path, bool closed,
        double tractorE, double tractorN, double implementE, double implementN,
        double separation, out double error) =>
        TryError(path, closed, tractorE, tractorN, implementE, implementN, separation, out error, out _);

    public static bool TryError(IReadOnlyList<Vec3> path, bool closed,
        double tractorE, double tractorN, double implementE, double implementN,
        double separation, out double error, out int tractorSegment)
    {
        tractorSegment = -1;
        error = 0;
        if (path.Count < 3) return false;

        var tractor = new Projection(0, 0, double.PositiveInfinity);
        var implement = tractor;
        double length = 0;
        int count = closed ? path.Count : path.Count - 1;
        for (int i = 0; i < count; i++)
        {
            Vec3 a = path[i], b = path[(i + 1) % path.Count];
            double dx = b.Easting - a.Easting, dy = b.Northing - a.Northing;
            double span = Math.Sqrt(dx * dx + dy * dy);
            if (!double.IsFinite(span)) return false;
            if (span < 1e-6) continue;
            var tp = Project(a, dx / span, dy / span, span, length, tractorE, tractorN);
            if (tp.Distance < tractor.Distance)
            {
                tractor = tp;
                tractorSegment = i;
            }
            var ip = Project(a, dx / span, dy / span, span, length, implementE, implementN);
            if (ip.Distance < implement.Distance) implement = ip;
            length += span;
        }

        // Don't steer from a fix that snaps to a distant leg of a folded pass.
        // Curved arc distance may exceed straight hitch distance; allow margin for that.
        double AlongDistance(double a, double b)
        {
            double delta = Math.Abs(a - b);
            return closed ? Math.Min(delta, length - delta) : delta;
        }
        double localWindow = 1.75 * separation + 4;
        if (!double.IsFinite(tractor.Distance) || !double.IsFinite(implement.Distance)
            || AlongDistance(tractor.Station, implement.Station) > localWindow) return false;

        // A crossing can put two distant parts of the same curve under either GPS
        // point. Refuse an ambiguous match rather than build a wrong-way correction.
        double station = 0;
        for (int i = 0; i < count; i++)
        {
            Vec3 a = path[i], b = path[(i + 1) % path.Count];
            double dx = b.Easting - a.Easting, dy = b.Northing - a.Northing;
            double span = Math.Sqrt(dx * dx + dy * dy);
            if (span < 1e-6) continue;
            var tp = Project(a, dx / span, dy / span, span, station, tractorE, tractorN);
            var ip = Project(a, dx / span, dy / span, span, station, implementE, implementN);
            if ((tp.Distance <= tractor.Distance + 0.15 && AlongDistance(tp.Station, tractor.Station) > localWindow)
                || (ip.Distance <= implement.Distance + 0.15 && AlongDistance(ip.Station, implement.Station) > localWindow))
                return false;
            station += span;
        }

        error = implement.Error;
        return double.IsFinite(error);
    }

    private static Projection Project(Vec3 a, double ux, double uy, double span, double station,
        double east, double north)
    {
        double ex = east - a.Easting, ny = north - a.Northing;
        double step = Math.Clamp(ex * ux + ny * uy, 0, span);
        double fromE = ex - step * ux, fromN = ny - step * uy;
        return new(station + step, ex * uy - ny * ux,
            Math.Sqrt(fromE * fromE + fromN * fromN));
    }
}
