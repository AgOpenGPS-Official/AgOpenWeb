// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using Clipper2Lib;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// The line a wide turn runs along (Plans/UTURN_WIDE_TURN_PLAN.md): the fence moved in by a distance, its
/// corners rounded at the U-turn radius, as AgOpenGPS's wide turn follows its turn line. A corner of the field
/// is rounded inside the line (the tractor cannot bend tighter), by up to r (1 - sin(a/2)) at a corner of angle
/// a; where the fence comes into the field the line goes round at the distance itself, which is tighter than
/// the radius when the distance is less (the search's turn is then the turn there). Where the field is too
/// narrow for the bend there is no line.
/// <para><b>Thread.</b> Nothing changes once made: any thread may ask, and two at once.</para>
/// </summary>
internal sealed class EdgeLine
{
    /// <summary>The line's points are this far apart, metres.</summary>
    public const double Spacing = TurnSearch.PointSpacing;

    /// <summary>The line's bends are this many times the radius.</summary>
    public const double Wider = 1.05;

    // A pass is on the line within this of it, metres.
    private const double On = 0.75;
    // Clipper works in whole numbers: millimetres.
    private const double Scale = 1000;

    // Each ring closed: its points Spacing apart, the last a step before the first.
    private readonly List<Vec2[]> _rings = new();

    /// <summary>The fence moved in by <paramref name="distance"/>, rounded at <paramref name="radius"/>.</summary>
    public EdgeLine(IReadOnlyList<Vec2> fence, double distance, double radius) : this(fence, distance, radius, false) { }

    /// <summary>With <paramref name="outward"/> the outline is an obstacle's and is moved out from it: the line
    /// goes round its corners at the distance, and across where it draws back at the radius.</summary>
    public EdgeLine(IReadOnlyList<Vec2> fence, double distance, double radius, bool outward)
    {
        var ring = new Path64(fence.Count);
        foreach (var p in fence) ring.Add(new Point64((long)Math.Round(p.Easting * Scale), (long)Math.Round(p.Northing * Scale)));
        // In by the distance and the radius, and out again by the radius: everywhere a circle of the radius fits
        // that keeps the distance, so no bend of its edge towards the field is tighter than the radius.
        // The bends are drawn as many short straights (each within half a millimetre of the arc, far shorter than the
        // line's own points are apart) and a little wider than the radius, so that no step of the line reads tighter
        // than the radius for the way it was drawn.
        const double arc = 0.0005 * Scale;
        double bend = radius * Wider;
        double side = outward ? -1 : 1;
        var inner = Clipper.InflatePaths(new Paths64 { ring }, -side * (distance + bend) * Scale, JoinType.Round, EndType.Polygon, 2, arc);
        var rounded = Clipper.InflatePaths(inner, side * bend * Scale, JoinType.Round, EndType.Polygon, 2, arc);
        foreach (var path in rounded)
        {
            if (path.Count < 3) continue;
            var points = Resample(path);
            if (points.Length < 8) continue;
            for (int i = 0; i < points.Length; i++)
            {
                var key = CellOf(points[i]);
                if (!_cells.TryGetValue(key, out var held)) _cells[key] = held = new List<(int, int)>(4);
                held.Add((_rings.Count, i));
            }
            _rings.Add(points);
        }
    }

    // The rings' points by the cell of ground they are in: a place is asked of the cells about it, not of every point.
    private const double CellSize = 2.0;
    private readonly Dictionary<(int, int), List<(int Ring, int At)>> _cells = new();
    private static (int, int) CellOf(Vec2 p) => ((int)Math.Floor(p.Easting / CellSize), (int)Math.Floor(p.Northing / CellSize));

    /// <summary>The point of ring <paramref name="ring"/> (of any ring when negative) nearest a place and within
    /// <paramref name="within"/> metres of it: the ring, the point and the distance; null when there is none.</summary>
    private (int Ring, int At, double Distance)? Nearest(Vec2 p, double within, int ring = -1)
    {
        int reach = (int)Math.Ceiling(within / CellSize);
        var (cx, cy) = CellOf(p);
        double best = within * within; (int, int)? found = null;
        for (int dy = -reach; dy <= reach; dy++)
            for (int dx = -reach; dx <= reach; dx++)
            {
                if (!_cells.TryGetValue((cx + dx, cy + dy), out var held)) continue;
                foreach (var (r, at) in held)
                {
                    if (ring >= 0 && r != ring) continue;
                    var q = _rings[r][at];
                    double de = q.Easting - p.Easting, dn = q.Northing - p.Northing, d = de * de + dn * dn;
                    if (d < best) { best = d; found = (r, at); }
                }
            }
        return found is { } f ? (f.Item1, f.Item2, Math.Sqrt(best)) : null;
    }

    /// <summary>How far a place is from the line, metres, to within half the spacing of its points;
    /// <paramref name="atMost"/> when it is further than that.</summary>
    public double DistanceTo(Vec2 p, double atMost) => Nearest(p, atMost)?.Distance ?? atMost;

    private static Vec2[] Resample(Path64 path)
    {
        double length = 0;
        for (int i = 0; i < path.Count; i++) length += Step(path, i);
        int n = (int)Math.Floor(length / Spacing);
        if (n < 1) return Array.Empty<Vec2>();
        double each = length / n;
        var points = new Vec2[n];
        int seg = 0; double before = 0, segLength = Step(path, 0);
        for (int k = 0; k < n; k++)
        {
            double at = k * each;
            while (seg < path.Count - 1 && at > before + segLength) { before += segLength; seg++; segLength = Step(path, seg); }
            var a = path[seg]; var b = path[(seg + 1) % path.Count];
            double t = segLength < 1e-9 ? 0 : Math.Clamp((at - before) / segLength, 0, 1);
            points[k] = new Vec2((a.X + t * (b.X - a.X)) / Scale, (a.Y + t * (b.Y - a.Y)) / Scale);
        }
        return points;

        static double Step(Path64 p, int i)
        {
            var a = p[i]; var b = p[(i + 1) % p.Count];
            double dx = (b.X - a.X) / Scale, dy = (b.Y - a.Y) / Scale;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }

    /// <summary>
    /// The line from where a pass left meets it to where a pass landed on does, the shorter way round, each point
    /// with the heading the tractor has there (radians clockwise from north). <paramref name="leaving"/> are places
    /// on the pass left, from its end back; <paramref name="landing"/> places on the pass landed on, from where it
    /// is entered on. Null when either pass does not meet the line, they meet different rings, or the way is
    /// longer than <paramref name="longest"/>.
    /// </summary>
    public List<Vec3>? Between(IReadOnlyList<Vec2> leaving, IReadOnlyList<Vec2> landing, double longest)
    {
        for (int r = 0; r < _rings.Count; r++)
        {
            if (Meets(r, leaving) is not { } a || Meets(r, landing) is not { } b || a == b) continue;
            var ring = _rings[r];
            int n = ring.Length;
            int forward = ((b - a) % n + n) % n, step = forward <= n - forward ? 1 : -1, count = step > 0 ? forward : n - forward;
            if (count * Spacing > longest) return null;
            // A step more at each end: the bends onto the line and off it are found among its points.
            var line = new List<Vec3>(count + 3);
            for (int k = -1; k <= count + 1; k++)
            {
                var p = ring[Wrap(a + k * step, n)];
                var before = ring[Wrap(a + (k - 1) * step, n)]; var after = ring[Wrap(a + (k + 1) * step, n)];
                double heading = Math.Atan2(after.Easting - before.Easting, after.Northing - before.Northing);
                line.Add(new Vec3(p.Easting, p.Northing, heading < 0 ? heading + 2 * Math.PI : heading));
            }
            return line;
        }
        return null;

        static int Wrap(int i, int n) => ((i % n) + n) % n;
    }

    /// <summary>
    /// The line round an obstacle from by <paramref name="from"/> to by <paramref name="to"/>, the way
    /// <paramref name="step"/> goes round its ring (1 or -1), with <paramref name="more"/> metres of the ring before
    /// and after; each point with the heading the tractor has there. Null when either place is further than
    /// <paramref name="within"/> from the line, or the way is longer than <paramref name="longest"/>.
    /// </summary>
    public List<Vec3>? Around(Vec2 from, Vec2 to, int step, double within, double more, double longest)
    {
        if (Nearest(from, within) is not { } a || Nearest(to, within, a.Ring) is not { } b) return null;
        var ring = _rings[a.Ring];
        int n = ring.Length;
        int count = (((b.At - a.At) * step) % n + n) % n;
        if (count * Spacing > longest) return null;
        int extra = Math.Max(1, Math.Min((int)(more / Spacing), (n - count - 1) / 2));
        var line = new List<Vec3>(count + 2 * extra + 1);
        for (int k = -extra; k <= count + extra; k++)
        {
            var p = ring[W(a.At + k * step)]; var before = ring[W(a.At + (k - 1) * step)]; var after = ring[W(a.At + (k + 1) * step)];
            double heading = Math.Atan2(after.Easting - before.Easting, after.Northing - before.Northing);
            line.Add(new Vec3(p.Easting, p.Northing, heading < 0 ? heading + 2 * Math.PI : heading));
        }
        return line;

        int W(int i) => ((i % n) + n) % n;
    }

    // The first of the places that is on the ring: the ring's point nearest it.
    private int? Meets(int ring, IReadOnlyList<Vec2> places)
    {
        foreach (var p in places)
            if (Nearest(p, On, ring) is { } hit) return hit.At;
        return null;
    }
}
