// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using Piece = AgOpenWeb.Services.YouTurn.Planner.PassTables.Piece;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// SPIKE (Plans/UTURN_PLANNER_PLAN.md). What the planners share: Dubins curves, the field in the planner's
/// frame (X across the track's A to B, Y along it), and a planned turn.
/// </summary>
public static class TurnPlanning
{
    private const double Hitch = 1.0, Tol = 0.3;

    public static double Mod(double a) => a - 2 * Math.PI * Math.Floor(a / (2 * Math.PI));

    /// <summary>The three amounts of a Dubins word (two arcs in radians and the middle part in radii, or radians for a
    /// middle arc); null when the word does not exist for these poses.</summary>
    public static (double T, double P, double Q)? DubinsWord(double x0, double y0, double th0, double x1, double y1, double th1, double r, string word)
    {
        double dx = x1 - x0, dy = y1 - y0, d = Math.Sqrt(dx * dx + dy * dy) / r, phi = Math.Atan2(dy, dx);
        double a = Mod(th0 - phi), b = Mod(th1 - phi), sa = Math.Sin(a), sb = Math.Sin(b), ca = Math.Cos(a), cb = Math.Cos(b), cab = Math.Cos(a - b);
        double t, p, q, tmp;
        switch (word)
        {
            case "LSL":
                p = 2 + d * d - 2 * cab + 2 * d * (sa - sb); if (p < 0) return null;
                tmp = Math.Atan2(cb - ca, d + sa - sb); t = Mod(-a + tmp); p = Math.Sqrt(p); q = Mod(b - tmp); break;
            case "RSR":
                p = 2 + d * d - 2 * cab + 2 * d * (sb - sa); if (p < 0) return null;
                tmp = Math.Atan2(ca - cb, d - sa + sb); t = Mod(a - tmp); p = Math.Sqrt(p); q = Mod(-b + tmp); break;
            case "LSR":
                p = -2 + d * d + 2 * cab + 2 * d * (sa + sb); if (p < 0) return null;
                p = Math.Sqrt(p); tmp = Math.Atan2(-ca - cb, d + sa + sb) - Math.Atan2(-2, p); t = Mod(-a + tmp); q = Mod(-Mod(b) + tmp); break;
            case "RSL":
                p = d * d - 2 + 2 * cab - 2 * d * (sa + sb); if (p < 0) return null;
                p = Math.Sqrt(p); tmp = Math.Atan2(ca + cb, d - sa - sb) - Math.Atan2(2, p); t = Mod(a - tmp); q = Mod(b - tmp); break;
            case "RLR":
                tmp = (6 - d * d + 2 * cab + 2 * d * (sa - sb)) / 8; if (Math.Abs(tmp) > 1) return null;
                p = Mod(2 * Math.PI - Math.Acos(tmp)); t = Mod(a - Math.Atan2(ca - cb, d - sa + sb) + p / 2); q = Mod(a - b - t + p); break;
            case "LRL":
                tmp = (6 - d * d + 2 * cab + 2 * d * (-sa + sb)) / 8; if (Math.Abs(tmp) > 1) return null;
                p = Mod(2 * Math.PI - Math.Acos(tmp)); t = Mod(-a - Math.Atan2(ca - cb, d + sa - sb) + p / 2); q = Mod(Mod(b) - a - t + p); break;
            default: return null;
        }
        return (t, p, q);
    }

    /// <summary>
    /// A Dubins word between two poses (angles counter-clockwise from +X), sampled every
    /// <paramref name="step"/> m. Dubins 1957, in the usual normalised form; the end reached is
    /// compared with the end asked for, so a slip in a formula shows as no path, not a wrong one.
    /// </summary>
    public static List<(double X, double Y)>? Sample(double x0, double y0, double th0, double x1, double y1, double th1,
        double r, string word, (double T, double P, double Q) w, double step = 0.4)
    {
        var pts = new List<(double X, double Y)> { (x0, y0) };
        double x = x0, y = y0, th = th0;
        var segs = new[] { (word[0], w.T), (word[1], w.P), (word[2], w.Q) };
        foreach (var (kind, amount) in segs)
        {
            double len = amount * r;
            if (len < 1e-6) continue;   // a part of no length adds no point (two points in one place read as a kink)
            int n = Math.Max(1, (int)Math.Ceiling(len / step));
            double ds = len / n;
            for (int i = 0; i < n; i++)
            {
                if (kind == 'S') { x += Math.Cos(th) * ds; y += Math.Sin(th) * ds; }
                else
                {
                    double s = kind == 'L' ? 1 : -1, cx = x - s * r * Math.Sin(th), cy = y + s * r * Math.Cos(th);
                    th += s * ds / r;
                    x = cx + s * r * Math.Sin(th); y = cy - s * r * Math.Cos(th);
                }
                pts.Add((x, y));
            }
        }
        if (Math.Abs(x - x1) > 0.05 || Math.Abs(y - y1) > 0.05 || Math.Abs(Math.IEEERemainder(th - th1, 2 * Math.PI)) > 0.01) return null;
        return pts;
    }

    public sealed class Field
    {
        public List<(double X, double Y)> Fence = new();
        public double FromBoundary, Width, Radius, Edge;
        public bool Hard;
        public PassTables.PassTable Table = new();
        public long DistanceCalls;
        /// <summary>Obstacles inside the field: the rig keeps the U-turn distance from each, whatever the fence.</summary>
        public List<List<(double X, double Y)>> Holes = new();
        public double HardMargin => Environment.GetEnvironmentVariable("SPIKE_HARD_MARGIN") == "0" ? 0 : FromBoundary;

        public bool Inside(double x, double y)
        {
            bool inside = false;
            for (int i = 0, j = Fence.Count - 1; i < Fence.Count; j = i++)
                if ((Fence[i].Y > y) != (Fence[j].Y > y)
                    && x < (Fence[j].X - Fence[i].X) * (y - Fence[i].Y) / (Fence[j].Y - Fence[i].Y) + Fence[i].X)
                    inside = !inside;
            return inside;
        }
        /// <summary>Distance to the fence, negative outside the field.</summary>
        public double FenceDistance(double x, double y)
        {
            DistanceCalls++;
            double best = double.MaxValue;
            for (int i = 0; i < Fence.Count; i++)
            {
                var a = Fence[i]; var b = Fence[(i + 1) % Fence.Count];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double t = Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / (dx * dx + dy * dy), 0, 1);
                double ex = a.X + t * dx - x, ey = a.Y + t * dy - y;
                best = Math.Min(best, ex * ex + ey * ey);
            }
            best = Math.Sqrt(best);
            return Inside(x, y) ? best : -best;
        }
        public double PassX(int k) => k * Width + Edge;
        private PassLines? _lines;
        /// <summary>The passes as lines; a straight track's unless the walker gives a curve's.</summary>
        public PassLines Lines { get => _lines ??= PassLines.Straight(Width, Edge); set => _lines = value; }

        /// <summary>
        /// The one check of a turn's path. Null when it passes; otherwise which rule it breaks and
        /// by how much. The tractor's path keeps the U-turn distance from the fence; beside a hard
        /// fence the implement's ends stay inside it.
        /// </summary>
        public (string Rule, double By)? Check(List<(double X, double Y)> path, double band)
        {
            for (int i = 0; i < path.Count; i++)
            {
                double f = FenceDistance(path[i].X, path[i].Y);
                if (f < 0) return ("leaves the field", -f);
                if (f < FromBoundary - Tol) return ("nearer the boundary than the U-turn distance", FromBoundary - f);
                // A turn is made at the edge of the field. Nothing else in the check says so, and
                // without it two ends 150 m apart are joined by a diagonal across the crop.
                if (f > FromBoundary + band) return ("runs through the field, not along its edge", f - (FromBoundary + band));
                if (!Hard) continue;
                int j = i + 1 < path.Count ? i + 1 : i - 1;
                double hx = path[j].X - path[i].X, hy = path[j].Y - path[i].Y, hl = Math.Sqrt(hx * hx + hy * hy);
                if (hl < 1e-9) continue;
                if (j < i) { hx = -hx; hy = -hy; }
                hx /= hl; hy /= hl;
                double bx = path[i].X - hx * Hitch, by = path[i].Y - hy * Hitch;
                foreach (int side in new[] { -1, 1 })
                {
                    double g = FenceDistance(bx + side * hy * Width / 2, by - side * hx * Width / 2);
                    // Today's planner keeps the implement the U-turn distance from a hard fence in a turn
                    // (none of its 24,000 hard-fence turns comes nearer). SPIKE_HARD_MARGIN=0 asks only that it stays inside.
                    if (g < HardMargin - Tol) return (HardMargin > 0 ? "the implement would come nearer the hard boundary than the U-turn distance" : "the implement would cross the hard boundary", HardMargin - g);
                }
            }
            return null;
        }
    }

    public sealed class Plan
    {
        public bool Found;
        public string Word = "";
        public double Back1, Back2, Length, Gap;    // set back from each end; the path's length; along the track between the two ends
        public int Tried;
        public string Miss = "";                    // when none passes: the rule the nearest miss breaks
        public double MissBy = double.MaxValue;
        public List<(double X, double Y)>? Path;
        public Piece? To;
        public double StartS, EndS;                 // the search's: where along the pass driven the turn starts, and along the next pass it ends
        public int K2;
    }
}
