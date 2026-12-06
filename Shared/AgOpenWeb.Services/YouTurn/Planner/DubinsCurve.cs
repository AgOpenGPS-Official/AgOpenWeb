// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// The shortest forward curves between two poses with no bend tighter than a radius (L. E. Dubins,
/// 1957): two arcs joined by a straight or by a third arc, six kinds in all. Written from the paper's
/// result in its usual normalised form.
/// <para>Poses here are the mathematician's: x east, y north, the angle anticlockwise from east
/// (<see cref="TurnSearch"/> turns the app's headings into these and back). L is a bend to the
/// left.</para>
/// <para><b>Thread.</b> Static and stateless.</para>
/// </summary>
internal static class DubinsCurve
{
    public enum Kind { Lsl, Rsr, Lsr, Rsl, Rlr, Lrl }

    public const int Kinds = 6;

    /// <summary>A curve's three parts: the first and last are arcs, in radians; the middle is a
    /// straight in radii, or for <see cref="Kind.Rlr"/> and <see cref="Kind.Lrl"/> an arc in radians.</summary>
    public readonly record struct Parts(Kind Kind, double First, double Middle, double Last)
    {
        /// <summary>The curve's length in radii.</summary>
        public double Radii => First + Middle + Last;

        /// <summary>How far it turns in all, radians.</summary>
        public double Turning => First + Last + (Kind >= Kind.Rlr ? Middle : 0);
    }

    private static double Mod(double a) => a - 2 * Math.PI * Math.Floor(a / (2 * Math.PI));

    /// <summary>One kind of curve between two poses; false when there is none of that kind.</summary>
    public static bool TryMake(Kind kind, double x0, double y0, double th0, double x1, double y1, double th1, double r, out Parts parts)
    {
        parts = default;
        double dx = x1 - x0, dy = y1 - y0, d = Math.Sqrt(dx * dx + dy * dy) / r, phi = PlannerMath.Atan2(dy, dx);
        double a = Mod(th0 - phi), b = Mod(th1 - phi), sa = PlannerMath.Sin(a), sb = PlannerMath.Sin(b), ca = PlannerMath.Cos(a), cb = PlannerMath.Cos(b), cab = PlannerMath.Cos(a - b);
        double t, p, q, tmp;
        switch (kind)
        {
            case Kind.Lsl:
                p = 2 + d * d - 2 * cab + 2 * d * (sa - sb); if (p < 0) return false;
                tmp = PlannerMath.Atan2(cb - ca, d + sa - sb); t = Mod(-a + tmp); p = Math.Sqrt(p); q = Mod(b - tmp); break;
            case Kind.Rsr:
                p = 2 + d * d - 2 * cab + 2 * d * (sb - sa); if (p < 0) return false;
                tmp = PlannerMath.Atan2(ca - cb, d - sa + sb); t = Mod(a - tmp); p = Math.Sqrt(p); q = Mod(-b + tmp); break;
            case Kind.Lsr:
                p = -2 + d * d + 2 * cab + 2 * d * (sa + sb); if (p < 0) return false;
                p = Math.Sqrt(p); tmp = PlannerMath.Atan2(-ca - cb, d + sa + sb) - PlannerMath.Atan2(-2, p); t = Mod(-a + tmp); q = Mod(-Mod(b) + tmp); break;
            case Kind.Rsl:
                p = d * d - 2 + 2 * cab - 2 * d * (sa + sb); if (p < 0) return false;
                p = Math.Sqrt(p); tmp = PlannerMath.Atan2(ca + cb, d - sa - sb) - PlannerMath.Atan2(2, p); t = Mod(a - tmp); q = Mod(b - tmp); break;
            case Kind.Rlr:
                tmp = (6 - d * d + 2 * cab + 2 * d * (sa - sb)) / 8; if (Math.Abs(tmp) > 1) return false;
                p = Mod(2 * Math.PI - PlannerMath.Acos(tmp)); t = Mod(a - PlannerMath.Atan2(ca - cb, d - sa + sb) + p / 2); q = Mod(a - b - t + p); break;
            default:
                tmp = (6 - d * d + 2 * cab + 2 * d * (-sa + sb)) / 8; if (Math.Abs(tmp) > 1) return false;
                p = Mod(2 * Math.PI - PlannerMath.Acos(tmp)); t = Mod(-a - PlannerMath.Atan2(ca - cb, d + sa - sb) + p / 2); q = Mod(Mod(b) - a - t + p); break;
        }
        parts = new Parts(kind, t, p, q);
        return true;
    }

    /// <summary>The length of the shortest curve between two poses, metres.</summary>
    public static double ShortestLength(double x0, double y0, double th0, double x1, double y1, double th1, double r)
    {
        double best = double.MaxValue;
        for (int k = 0; k < Kinds; k++)
            if (TryMake((Kind)k, x0, y0, th0, x1, y1, th1, r, out var parts)) best = Math.Min(best, parts.Radii * r);
        return best;
    }

    /// <summary>Whether a part of this kind bends, and which way: +1 left, -1 right, 0 straight.</summary>
    private static int Bend(Kind kind, int part) => kind switch
    {
        Kind.Lsl => part == 1 ? 0 : 1,
        Kind.Rsr => part == 1 ? 0 : -1,
        Kind.Lsr => part == 0 ? 1 : part == 1 ? 0 : -1,
        Kind.Rsl => part == 0 ? -1 : part == 1 ? 0 : 1,
        Kind.Rlr => part == 1 ? 1 : -1,
        _ => part == 1 ? -1 : 1,
    };

    /// <summary>
    /// The curve as poses about <paramref name="step"/> metres apart, added to <paramref name="into"/>
    /// (the first pose is not added: it is where the curve starts). False, and nothing is to be
    /// used, when the curve does not arrive at the pose asked for: a slip in a formula then shows
    /// as no curve, not as a wrong one.
    /// </summary>
    public static bool Walk(in Parts parts, double x0, double y0, double th0, double x1, double y1, double th1, double r, double step,
        List<(double X, double Y, double Th)> into)
    {
        double x = x0, y = y0, th = th0;
        for (int part = 0; part < 3; part++)
        {
            double amount = part == 0 ? parts.First : part == 1 ? parts.Middle : parts.Last;
            double length = amount * r;
            if (length < 1e-6) continue;   // a part of no length adds no pose
            int bend = Bend(parts.Kind, part);
            int n = Math.Max(1, (int)Math.Ceiling(length / step));
            double ds = length / n;
            for (int i = 0; i < n; i++)
            {
                if (bend == 0) { x += PlannerMath.Cos(th) * ds; y += PlannerMath.Sin(th) * ds; }
                else
                {
                    double cx = x - bend * r * PlannerMath.Sin(th), cy = y + bend * r * PlannerMath.Cos(th);
                    th += bend * ds / r;
                    x = cx + bend * r * PlannerMath.Sin(th); y = cy - bend * r * PlannerMath.Cos(th);
                }
                into.Add((x, y, th));
            }
        }
        return Math.Abs(x - x1) <= 0.05 && Math.Abs(y - y1) <= 0.05 && Math.Abs(Math.IEEERemainder(th - th1, 2 * Math.PI)) <= 0.01;
    }
}
