// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Guidance;

namespace AgOpenWeb.Models.Track;

/// <summary>
/// "All Edges": one track per boundary edge. The edges run between the corners, the points
/// where the boundary turns sharply. A straight edge becomes an AB line; an edge that bends
/// (a curved field side) becomes an AB curve along the boundary points (#365). Like any line
/// drawn on the fence, the first pass lies half a width inside (<see cref="PassGeometry"/>).
/// </summary>
public static class BoundaryEdgeTracks
{
    /// <summary>Turn that makes a corner: ~20°, measured over <see cref="CornerSpan"/> either
    /// side of a point. Real corners turn ~90°; a smooth curved side turns a few degrees.</summary>
    public const double CornerTurnThreshold = 0.35;

    /// <summary>How far either side of a point its turn is measured. A driven boundary rounds
    /// its corners over several points, each turning only a little; over 6 m the whole corner
    /// counts, while a side curving at a radius above ~35 m stays one edge.</summary>
    public const double CornerSpan = 6.0;

    /// <summary>An edge whose points stray further than this from its straight line (fitted
    /// through them) is curved. Small enough to catch a gently bowed side, large enough to ignore the
    /// wobble of a driven boundary.</summary>
    public const double CurveDeviation = 1.0;

    /// <summary>Edges shorter than this are skipped.</summary>
    public const double MinEdgeLength = 5.0;

    /// <summary>How far an AB line runs past each corner.</summary>
    public const double LineExtension = 50.0;

    /// <summary>The edge tracks of a closed boundary, in boundary order. Empty when fewer
    /// than two corners are found (a round field: use Boundary Curve).</summary>
    public static List<Track> Build(IReadOnlyList<BoundaryPoint> pts) => BuildSides(pts).ConvertAll(s => s.Track);

    /// <summary>The edge tracks with each side's length along the boundary. "Longest Edge" takes
    /// the longest side, not the longest piece between two boundary points: a side is drawn in many
    /// short pieces (the web client harness's LONGEST-EDGE-NOT-LONGEST took a 49 m piece of a
    /// 244 m side over a 420 m side).</summary>
    public static List<(Track Track, double Length)> BuildSides(IReadOnlyList<BoundaryPoint> pts)
    {
        var tracks = new List<Track>();
        var sides = new List<(Track Track, double Length)>();
        int n = pts.Count;
        if (n < 3) return sides;

        // Boundary points are densified along each edge, so one track per point would make
        // dozens on a 4-sided field: find the corners and make one track per edge between them.
        var turns = new double[n];
        for (int i = 0; i < n; i++)
        {
            var cur = pts[i];
            var back = Along(pts, i, -1);
            var ahead = Along(pts, i, 1);
            double hIn = Math.Atan2(cur.Easting - back.Easting, cur.Northing - back.Northing);
            double hOut = Math.Atan2(ahead.Easting - cur.Easting, ahead.Northing - cur.Northing);
            double turn = hOut - hIn;
            while (turn > Math.PI) turn -= 2 * Math.PI;
            while (turn < -Math.PI) turn += 2 * Math.PI;
            turns[i] = Math.Abs(turn);
        }
        // Points next to a corner see it in their span too: one corner per run, at its apex.
        // A run ends at a point that is no corner, and at a step longer than the span to a point
        // that turns at itself: the point after it does not see the corner before it, so it is a
        // corner of its own. A boundary drawn on the map has a point at each corner and none
        // between (#933: such a field was all one run with no end, and got no edges at all). A
        // drawn curve bends over several points, each turning a little, and often hardest by its
        // corner: its point a long step from the corner sees the curve's bend in its span, not
        // the corner, and is no corner of its own (#1200: the first 6.5 m of a drawn curved side
        // were a track of their own).
        bool CornerOfItsOwn(int i) => StepTo(pts, i) > CornerSpan && TurnAt(pts, i) > CornerTurnThreshold;
        // A run goes on while the boundary still bends: a point that turns less than the threshold but more
        // than half of it, between two that turn more, sees the same bend (#1286: a drawn curve that bends
        // hard by its corner had points at 19.5 and 15.7 degrees between ones over 20, and the 13 m after
        // the corner were three corners). A boundary that bends that much all the way round has no such
        // rest, and ends its runs at the threshold as before.
        double rest = CornerTurnThreshold / 2;
        bool anyRest = false;
        for (int i = 0; i < n && !anyRest; i++) anyRest = turns[i] <= rest;
        if (!anyRest) rest = CornerTurnThreshold;
        var corners = new List<int>();
        int start = -1;
        for (int i = 0; i < n && start < 0; i++)
            if (turns[i] <= rest || CornerOfItsOwn(i)) start = i;
        if (start < 0) return sides;
        var run = new List<int>();
        void EndRun()
        {
            bool corner = false;
            foreach (int i in run) corner |= turns[i] > CornerTurnThreshold;
            if (corner) corners.Add(Apex(pts, run));
            run.Clear();
        }
        for (int k = 0; k < n; k++)
        {
            int i = (start + k) % n;
            bool bends = turns[i] > rest;
            if (run.Count > 0 && (!bends || CornerOfItsOwn(i))) EndRun();
            if (bends) run.Add(i);
        }
        EndRun();
        corners.Sort();
        if (corners.Count < 2) return sides;

        for (int k = 0; k < corners.Count; k++)
        {
            int from = corners[k], to = corners[(k + 1) % corners.Count];
            var edge = new List<Vec3>();
            for (int i = from; ; i = (i + 1) % n)
            {
                edge.Add(new Vec3(pts[i].Easting, pts[i].Northing, 0));
                if (i == to) break;
            }

            var pa = edge[0];
            var pb = edge[^1];
            double dx = pb.Easting - pa.Easting, dy = pb.Northing - pa.Northing;
            double chord = Math.Sqrt(dx * dx + dy * dy);
            if (chord < MinEdgeLength) continue;

            // The edge without its first and last span: a rounded corner bends away from the
            // side there, and would tilt a line or hook a curve's ends. A corner that turns at one
            // point is not rounded, and the edge keeps that end: a curve cut 6 m short of such a
            // corner went on straight from there and missed the corner (#1286).
            var along = new double[edge.Count];
            for (int i = 1; i < edge.Count; i++) along[i] = along[i - 1] + GeometryMath.Distance(edge[i - 1], edge[i]);
            double trimFrom = TurnAt(pts, from) > CornerTurnThreshold ? 0 : CornerSpan;
            double trimTo = TurnAt(pts, to) > CornerTurnThreshold ? 0 : CornerSpan;
            var inner = new List<Vec3>();
            for (int i = 0; i < edge.Count; i++)
                if (along[i] >= trimFrom && along[^1] - along[i] >= trimTo) inner.Add(edge[i]);
            if (inner.Count < 2) inner = edge;

            // The side's own line: the principal axis of its points, pointing from pa to pb.
            double me = 0, mn = 0;
            foreach (var q in inner) { me += q.Easting; mn += q.Northing; }
            me /= inner.Count; mn /= inner.Count;
            double see = 0, snn = 0, sen = 0;
            foreach (var q in inner)
            {
                double de = q.Easting - me, dn = q.Northing - mn;
                see += de * de; snn += dn * dn; sen += de * dn;
            }
            double axis = 0.5 * Math.Atan2(2 * sen, snn - see); // heading convention: atan2(dE, dN)
            double ue = Math.Sin(axis), un = Math.Cos(axis);
            if (ue * dx + un * dy < 0) { ue = -ue; un = -un; }

            double maxDev = 0;
            foreach (var q in inner)
                maxDev = Math.Max(maxDev, Math.Abs((q.Easting - me) * un - (q.Northing - mn) * ue));

            if (maxDev > CurveDeviation)
            {
                // On along the end tangents past the trimmed tips, as far past the corners as an
                // AB line runs, so the ends cross the fence and U-turns anchor there (like the
                // drawn curve tool).
                tracks.Add(new Track
                {
                    Name = $"Edge {tracks.Count + 1} ({along[^1]:F0}m)",
                    Points = CurveProcessing.ExtendCurveEnds(CurveProcessing.CalculateHeadings(inner),
                        LineExtension + CornerSpan),
                    Type = TrackType.Curve,
                    IsVisible = true,
                });
                sides.Add((tracks[^1], along[^1]));
            }
            else
            {
                // From abreast of one corner to abreast of the other, then on past both.
                double ta = (pa.Easting - me) * ue + (pa.Northing - mn) * un - LineExtension;
                double tb = (pb.Easting - me) * ue + (pb.Northing - mn) * un + LineExtension;
                double heading = Math.Atan2(ue, un);
                tracks.Add(new Track
                {
                    Name = $"Edge {tracks.Count + 1} ({chord:F0}m)",
                    Points = new List<Vec3>
                    {
                        new(me + ue * ta, mn + un * ta, heading),
                        new(me + ue * tb, mn + un * tb, heading),
                    },
                    Type = TrackType.ABLine,
                    IsVisible = true,
                });
                sides.Add((tracks[^1], along[^1]));
            }
        }
        return sides;
    }

    // The corner of a run of points that see one bend: the point furthest from the straight between the
    // point a span before the run and the point a span after it. The turn a point sees over its span is no
    // measure of where the corner is when the points are close on one side and far apart on the other (a
    // drawn curve meeting a side drawn with a point at each end): the point a few metres before the corner
    // sees it turn the most (#1286: a side was given the last 3 m of the curve beside it).
    private static int Apex(IReadOnlyList<BoundaryPoint> pts, List<int> run)
    {
        var a = Along(pts, run[0], -1);
        var b = Along(pts, run[^1], 1);
        double de = b.Easting - a.Easting, dn = b.Northing - a.Northing;
        int apex = run[0];
        double most = -1;
        foreach (int i in run)
        {
            double off = Math.Abs((pts[i].Easting - a.Easting) * dn - (pts[i].Northing - a.Northing) * de);
            if (off > most) { most = off; apex = i; }
        }
        return apex;
    }

    // The turn at point i itself, between the step that comes to it and the next step that goes
    // somewhere (a point repeated is passed over): what a corner tapped on the map turns.
    private static double TurnAt(IReadOnlyList<BoundaryPoint> pts, int i)
    {
        int n = pts.Count;
        var cur = pts[i];
        BoundaryPoint? prev = null, next = null;
        for (int k = 1; k < n && prev == null; k++)
        {
            var p = pts[((i - k) % n + n) % n];
            if (GeometryMath.Distance(p.Easting, p.Northing, cur.Easting, cur.Northing) > 0.01) prev = p;
        }
        for (int k = 1; k < n && next == null; k++)
        {
            var p = pts[(i + k) % n];
            if (GeometryMath.Distance(p.Easting, p.Northing, cur.Easting, cur.Northing) > 0.01) next = p;
        }
        if (prev == null || next == null) return 0;
        double turn = Math.Atan2(next.Easting - cur.Easting, next.Northing - cur.Northing)
            - Math.Atan2(cur.Easting - prev.Easting, cur.Northing - prev.Northing);
        while (turn > Math.PI) turn -= 2 * Math.PI;
        while (turn < -Math.PI) turn += 2 * Math.PI;
        return Math.Abs(turn);
    }

    // The length of the step from the point before point i to point i.
    private static double StepTo(IReadOnlyList<BoundaryPoint> pts, int i)
    {
        var prev = pts[(i - 1 + pts.Count) % pts.Count];
        return GeometryMath.Distance(prev.Easting, prev.Northing, pts[i].Easting, pts[i].Northing);
    }

    // The boundary point CornerSpan along the ring from point i (dir ±1), or the furthest
    // one before going half way round.
    private static BoundaryPoint Along(IReadOnlyList<BoundaryPoint> pts, int i, int dir)
    {
        int n = pts.Count;
        double dist = 0;
        int j = i;
        for (int step = 0; step < n / 2; step++)
        {
            int next = ((j + dir) % n + n) % n;
            dist += GeometryMath.Distance(pts[j].Easting, pts[j].Northing, pts[next].Easting, pts[next].Northing);
            j = next;
            if (dist >= CornerSpan) break;
        }
        return pts[j];
    }
}
