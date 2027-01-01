// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// The ground a turn may be driven on, as distances (Plans/UTURN_PLANNER_BUILD_PLAN.md, step 1.2):
/// how far any point is inside the fence, and how far from the nearest obstacle. Everything the
/// planner asks of the field's shape is asked here: where a pass can be worked, whether the rig
/// fits at a pose, what a metre of a turn costs.
/// <para>The distances are worked out once, on a grid of points half a metre apart, and read
/// between the points (<see cref="ReadsTooFarBy"/>, <see cref="ReadsShortBy"/> say how well).
/// They are worked out up to <see cref="Reach"/>; further from the fence or an obstacle than that,
/// the answer is <see cref="Reach"/>: "at least that far".</para>
/// <para>It is made from the field's shape alone. The U-turn distance, the radius and the rig are
/// not in it, so changing any of them needs no new area; and <see cref="Build"/> keeps the part of
/// an earlier area whose shape has not changed (an obstacle added leaves the fence's distances as
/// they are).</para>
/// <para>A curve whose ends face each other across an opening (a boundary curve made the long way
/// round) needs nothing here. The present method gives the U-turn a boundary of its own for it
/// (<c>CurveEndOpening</c>), because it builds a turn against a turn line; the planner turns on
/// any ground it may drive on, and the opening is such ground. That such a pass ends at the
/// line's end is the pass table's to know (step 1.3).</para>
/// <para><b>Thread.</b> An area does not change once built: any thread may read it, and two at
/// once. <see cref="Build"/> uses the thread pool and is called off the GPS cycle.</para>
/// </summary>
public sealed class AllowedArea
{
    /// <summary>The grid's spacing, metres.</summary>
    public const double Cell = 0.5;

    /// <summary>Distances are worked out up to this; beyond it they read as this.</summary>
    public const double Reach = 32.0;

    /// <summary>On allowed ground a distance never reads more than this beyond what it is (it does so
    /// most within a metre of an obstacle's corner). Who asks "is this at least so far" allows for it.</summary>
    public const double ReadsTooFarBy = 0.1;

    /// <summary>On allowed ground a distance never reads more than this short of what it is (most on
    /// the line into a corner, where two sides are equally near): the rig is kept that much further off.</summary>
    public const double ReadsShortBy = 0.2;

    // The grid reaches this far outside the fence, so that "how far outside" can be read near it.
    private const double Margin = 4.0;
    private const double PerMetre = 100.0;   // distances are kept in centimetres

    private readonly double _e0, _n0;
    private readonly int _nx, _ny;
    private readonly short[] _fence;
    private readonly short[]? _obstacles;

    /// <summary>The field this area is of.</summary>
    public PlannerField Field { get; }

    /// <summary>Whether <see cref="Build"/> took the fence's distances from the earlier area.</summary>
    public bool FenceKept { get; }

    /// <summary>Whether <see cref="Build"/> took the obstacles' distances from the earlier area.</summary>
    public bool ObstaclesKept { get; }

    private AllowedArea(PlannerField field, double e0, double n0, int nx, int ny, short[] fence, short[]? obstacles, bool fenceKept, bool obstaclesKept)
    {
        Field = field; _e0 = e0; _n0 = n0; _nx = nx; _ny = ny; _fence = fence; _obstacles = obstacles;
        FenceKept = fenceKept; ObstaclesKept = obstaclesKept;
    }

    /// <summary>
    /// The area of a field. With an <paramref name="earlier"/> area, what has not changed since is
    /// kept: the fence's distances when the fence is the same, the obstacles' when they are.
    /// </summary>
    public static AllowedArea Build(PlannerField field, AllowedArea? earlier = null)
    {
        if (field.Fence.Count < 3) throw new ArgumentException("A fence has three points or more.", nameof(field));
        bool sameFence = earlier != null && Same(earlier.Field.Fence, field.Fence);
        bool sameObstacles = sameFence && earlier!.Field.Obstacles.Count == field.Obstacles.Count
            && earlier.Field.Obstacles.Zip(field.Obstacles).All(p => Same(p.First, p.Second));

        double e0, n0; int nx, ny;
        if (sameFence) { e0 = earlier!._e0; n0 = earlier._n0; nx = earlier._nx; ny = earlier._ny; }
        else
        {
            e0 = field.Fence.Min(p => p.Easting) - Margin; n0 = field.Fence.Min(p => p.Northing) - Margin;
            nx = (int)Math.Ceiling((field.Fence.Max(p => p.Easting) + Margin - e0) / Cell) + 1;
            ny = (int)Math.Ceiling((field.Fence.Max(p => p.Northing) + Margin - n0) / Cell) + 1;
        }

        short[] fence = sameFence ? earlier!._fence : Distances(new[] { field.Fence }, e0, n0, nx, ny, insideIsPositive: true);
        short[]? obstacles = sameObstacles ? earlier!._obstacles
            : field.Obstacles.Count == 0 ? null
            : Distances(field.Obstacles, e0, n0, nx, ny, insideIsPositive: false);
        return new AllowedArea(field, e0, n0, nx, ny, fence, obstacles, sameFence, sameObstacles);
    }

    /// <summary>Metres inside the fence; negative outside it. No more than <see cref="Reach"/> either way.</summary>
    public double ToFence(double easting, double northing) => Read(_fence, easting, northing, -Reach);

    /// <summary>Metres to the nearest obstacle; negative on one. <see cref="Reach"/> when none is that near.</summary>
    public double ToObstacle(double easting, double northing) => _obstacles == null ? Reach : Read(_obstacles, easting, northing, Reach);

    /// <summary>Metres to the nearer of the fence and the obstacles: how much room a point has.</summary>
    public double Clearance(double easting, double northing) => Math.Min(ToFence(easting, northing), ToObstacle(easting, northing));

    private double Read(short[] d, double easting, double northing, double outside)
    {
        double gx = (easting - _e0) / Cell, gy = (northing - _n0) / Cell;
        if (!(gx >= 0) || !(gy >= 0) || gx >= _nx - 1 || gy >= _ny - 1) return outside;
        int ix = (int)gx, iy = (int)gy;
        double fx = gx - ix, fy = gy - iy;
        int i = iy * _nx + ix;
        return ((d[i] * (1 - fx) + d[i + 1] * fx) * (1 - fy) + (d[i + _nx] * (1 - fx) + d[i + _nx + 1] * fx) * fy) / PerMetre;
    }

    private static bool Same(IReadOnlyList<Vec2> a, IReadOnlyList<Vec2> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i].Easting != b[i].Easting || a[i].Northing != b[i].Northing) return false;
        return true;
    }

    /// <summary>
    /// The distance from every grid point to the nearest edge of any ring, up to <see cref="Reach"/>, with its
    /// sign: inside a ring or outside all of them. Row by row, each row on its own, so the result does not depend
    /// on how the rows are shared out between threads.
    /// </summary>
    private static short[] Distances(IReadOnlyList<IReadOnlyList<Vec2>> rings, double e0, double n0, int nx, int ny, bool insideIsPositive)
    {
        var edges = new List<(double Ae, double An, double Be, double Bn)>();
        foreach (var ring in rings)
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                edges.Add((ring[j].Easting, ring[j].Northing, ring[i].Easting, ring[i].Northing));
        var grid = new short[nx * ny];
        const double reach2 = Reach * Reach;

        Parallel.For(0, ny, PlannerThreads.Options, iy =>
        {
            double n = n0 + iy * Cell;
            var d2 = new float[nx];
            Array.Fill(d2, (float)reach2);
            var crossings = new List<double>();
            foreach (var (ae, an, be, bn) in edges)
            {
                // Where the row crosses this edge: inside and outside change there.
                if ((an > n) != (bn > n)) crossings.Add(ae + (n - an) * (be - ae) / (bn - an));

                if (n < Math.Min(an, bn) - Reach || n > Math.Max(an, bn) + Reach) continue;
                int from = Math.Max(0, (int)Math.Floor((Math.Min(ae, be) - Reach - e0) / Cell));
                int to = Math.Min(nx - 1, (int)Math.Ceiling((Math.Max(ae, be) + Reach - e0) / Cell));
                double de = be - ae, dn = bn - an, len2 = de * de + dn * dn;
                for (int ix = from; ix <= to; ix++)
                {
                    double e = e0 + ix * Cell;
                    double t = len2 > 0 ? Math.Clamp(((e - ae) * de + (n - an) * dn) / len2, 0, 1) : 0;
                    double xe = ae + t * de - e, xn = an + t * dn - n;
                    float dist2 = (float)(xe * xe + xn * xn);
                    if (dist2 < d2[ix]) d2[ix] = dist2;
                }
            }
            crossings.Sort();
            int next = 0; bool inside = false;
            for (int ix = 0; ix < nx; ix++)
            {
                double e = e0 + ix * Cell;
                while (next < crossings.Count && crossings[next] < e) { inside = !inside; next++; }
                double d = Math.Sqrt(d2[ix]);
                grid[iy * nx + ix] = (short)Math.Round((inside == insideIsPositive ? d : -d) * PerMetre);
            }
        });
        return grid;
    }
}
