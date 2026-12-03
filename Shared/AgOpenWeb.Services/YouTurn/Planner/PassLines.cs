// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// SPIKE (Plans/UTURN_PLANNER_PLAN.md). Not for develop. The passes of a track as lines of any
/// shape: pass k is a row of points, and a place on it is a distance s along it. A straight track
/// is the special case (the line at k × width + edge across, s the distance along the track), so
/// the pass table and the search say nothing about straight or curved. Coordinates are the
/// spike's frame: X across the track's A to B, Y along it.
/// </summary>
public sealed class PassLines
{
    public sealed class Line
    {
        public List<(double X, double Y)> P = new();
        public double[] Cum = Array.Empty<double>();
        public double S0;
        public bool Straight;
        public double Lo => S0;
        public double Hi => S0 + Cum[^1];
    }

    private readonly Func<int, List<(double X, double Y)>?> _make;
    private readonly Dictionary<int, Line?> _lines = new();
    private readonly bool _straight;
    public bool IsStraight => _straight;

    public PassLines(Func<int, List<(double X, double Y)>?> make, bool straight = false) { _make = make; _straight = straight; }

    /// <summary>A straight track's passes: s is Y.</summary>
    public static PassLines Straight(double width, double edge) =>
        new(k => new List<(double X, double Y)> { (k * width + edge, -5000), (k * width + edge, 5000) }, straight: true);

    public Line? Get(int k)
    {
        // Read by the GPS cycle and by the planner's worker: one at a time.
        lock (_lines) return GetLocked(k);
    }

    private Line? GetLocked(int k)
    {
        if (_lines.TryGetValue(k, out var known)) return known;
        var pts = _make(k);
        Line? line = null;
        if (pts is { Count: >= 2 })
        {
            line = new Line { P = pts, Cum = new double[pts.Count], Straight = _straight, S0 = _straight ? pts[0].Y : 0 };
            for (int i = 1; i < pts.Count; i++)
                line.Cum[i] = line.Cum[i - 1] + Math.Sqrt(Math.Pow(pts[i].X - pts[i - 1].X, 2) + Math.Pow(pts[i].Y - pts[i - 1].Y, 2));
        }
        return _lines[k] = line;
    }

    private static (double X, double Y) At(Line l, double s)
    {
        double d = Math.Clamp(s - l.S0, 0, l.Cum[^1]);
        int i = Array.BinarySearch(l.Cum, d);
        if (i < 0) i = ~i - 1;
        if (i >= l.P.Count - 1) return l.P[^1];
        double span = l.Cum[i + 1] - l.Cum[i], t = span < 1e-12 ? 0 : (d - l.Cum[i]) / span;
        return (l.P[i].X + t * (l.P[i + 1].X - l.P[i].X), l.P[i].Y + t * (l.P[i + 1].Y - l.P[i].Y));
    }

    /// <summary>The place s along pass k, and the way the pass runs there (towards greater s; an angle counter-clockwise from +X).</summary>
    public (double X, double Y, double Th) Pose(int k, double s)
    {
        var l = Get(k) ?? throw new InvalidOperationException("no pass " + k);
        if (l.Straight) return (l.P[0].X, s, Math.PI / 2);
        var p = At(l, s);
        // The way it runs: the chord over a metre about the place, so a pass made of short straight pieces turns evenly.
        double a = Math.Max(l.Lo, s - 0.5), b = Math.Min(l.Hi, s + 0.5);
        if (b - a < 0.2) { a = Math.Max(l.Lo, s - 1); b = Math.Min(l.Hi, s + 1); }
        var pa = At(l, a); var pb = At(l, b);
        return (p.X, p.Y, Math.Atan2(pb.Y - pa.Y, pb.X - pa.X));
    }

    /// <summary>The place on pass k nearest a point, and how far the point is to the right of the pass there.</summary>
    public (double S, double Off) Nearest(int k, double x, double y)
    {
        var l = Get(k);
        if (l == null) return (0, double.MaxValue);
        if (l.Straight) return (y, x - l.P[0].X);
        double best = double.MaxValue, bs = 0, side = 1;
        for (int i = 0; i + 1 < l.P.Count; i++)
        {
            double dx = l.P[i + 1].X - l.P[i].X, dy = l.P[i + 1].Y - l.P[i].Y, len2 = dx * dx + dy * dy;
            if (len2 < 1e-18) continue;
            double t = Math.Clamp(((x - l.P[i].X) * dx + (y - l.P[i].Y) * dy) / len2, 0, 1);
            double vx = x - (l.P[i].X + t * dx), vy = y - (l.P[i].Y + t * dy), d = vx * vx + vy * vy;
            if (d < best) { best = d; bs = l.S0 + l.Cum[i] + t * Math.Sqrt(len2); side = dy * vx - dx * vy >= 0 ? 1 : -1; }
        }
        return (bs, side * Math.Sqrt(best));
    }

    /// <summary>The pass a point is on: reckoned from pass 0, then the nearest of that one and its neighbours.</summary>
    public int NearestPass(double x, double y, double width)
    {
        if (_straight) return (int)Math.Floor(x / width);
        int kBase = 0;
        while (Get(kBase) == null && kBase < 50) kBase++;
        int est = kBase + (int)Math.Round(Nearest(kBase, x, y).Off / width);
        // From the estimate, pass by pass towards the point while the next one is nearer: far from the track the
        // passes do not lie a width apart everywhere, and the estimate can be out by more than one.
        double Off(int k) => Get(k) == null ? double.MaxValue : Math.Abs(Nearest(k, x, y).Off);
        int bestK = est; double best = Off(est);
        foreach (int step in new[] { 1, -1 })
            for (int k = bestK + step, n = 0; n < 20; k += step, n++)
            {
                double off = Off(k);
                if (off >= best) break;
                best = off; bestK = k;
            }
        return bestK;
    }
}
