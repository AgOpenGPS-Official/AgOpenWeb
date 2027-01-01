// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// A sprayer that turns along the headland's tram line: a tester's field and rig, as the planner's
/// inputs, and the field's tram lines as the app makes them.
/// <para>The field (9.9 ha, a soft fence, one hard obstacle, a pylon, gone round) is in its own metres,
/// with no place on the ground: turned so the AB line runs north from (0, 0), its outlines thinned to
/// within 2 cm. The headland is the operator's, 20 m all round. The rig is a 20 m sprayer on the rear
/// 3-point hitch, 3.5 m behind the axle, worked at a 20 m pass spacing, U-turn radius 6 m, 10 m from the
/// boundary, the leg out of a turn 10 m.</para>
/// <para>The tram lines are the field's two tram systems: every pass of the AB line (tram width 20 m,
/// edge, to the right, 14 passes: passes 0 to 13), and one along the boundary (tram width 20 m, edge,
/// one pass): its centre 10 m inside the fence, in the middle of the 20 m headland. The sprayer
/// sprays the headland from that line, and the U-turn line is 10 m from the boundary too.</para>
/// </summary>
public static class TramLineCase
{
    public const double PassSpacing = 20;
    public const double Radius = 6;
    public const double FromBoundary = 10;
    public const double LandingRoom = 10;
    public const double MaxTurnLength = 400;

    /// <summary>The headland's tram line: its centre this far inside the fence (half the tram width).</summary>
    public const double HeadlandTramInset = 10;

    /// <summary>The passes that are tram passes (the AB system's 14).</summary>
    public const int FirstTramPass = 0, LastTramPass = 13;

    /// <summary>The 20 m sprayer: its working line 3.5 m behind the rear axle (the 3-point hitch 2.5 m, the
    /// boom 1 m from it).</summary>
    public static readonly ToolGeometry Sprayer = new(ToolMount.RearFixed, 20, 0, -3.5, 0, 0, 0);

    public static IReadOnlyList<Vec2> Fence => Ring(FenceXY);
    public static IReadOnlyList<Vec2> Pylon => Ring(PylonXY);
    public static IReadOnlyList<Vec2> Headland => Ring(HeadlandXY);

    /// <summary>The AB line, north from (0, 0).</summary>
    public static readonly PlannerTrack Track = new(new List<Vec3> { new(0, 0, 0), new(0, 288.80, 0) });

    public static PlannerInputs Inputs => new(
        new PlannerField(Fence, FenceIsHard: false, new[] { Pylon }, Headland),
        Track,
        new PlannerRig(Sprayer, PassSpacing),
        new TurnSettings(Radius, FromBoundary, MaxTurnLength, LandingRoom));

    /// <summary>The tram lines the tractor's centre drives: each tram pass's centre line, cut to the fence, and
    /// the headland's ring 10 m inside the fence (the app's own offset, as the boundary tram system makes it).</summary>
    public static TramLines Trams()
    {
        var inputs = Inputs;
        var passes = new List<IReadOnlyList<Vec2>>();
        for (int pass = FirstTramPass; pass <= LastTramPass; pass++)
        {
            double x = inputs.PassOffset(pass);
            passes.Add(new List<Vec2> { new(x, -100), new(x, 400) });
        }
        var fence3 = Fence.Select(p => new Vec3(p.Easting, p.Northing, 0)).ToList();
        var ring = new TramLineOffsetService().GenerateClipperOffsetPublic(fence3, HeadlandTramInset);
        return new TramLines(passes, ring);
    }

    private static IReadOnlyList<Vec2> Ring(double[] xy) =>
        Enumerable.Range(0, xy.Length / 2).Select(i => new Vec2(xy[2 * i], xy[2 * i + 1])).ToList();

    // ── The field in its own metres ─────────────────────────────────────────────────────────────

    private static readonly double[] FenceXY =
    {
        299.62, -19.17, 299.83, -17.08, 299.92, -14.78, 299.96, -12.60, 299.94, -8.19, 299.99, -6.08,
        299.97, -3.85, 300.08, 0.67, 300.03, 2.86, 300.04, 9.47, 299.98, 18.33, 300.05, 31.25,
        299.95, 35.75, 300.05, 45.00, 299.97, 51.87, 300.05, 63.37, 299.99, 69.27, 300.04, 78.40,
        299.99, 80.69, 300.08, 87.58, 299.98, 92.35, 300.01, 99.32, 300.07, 103.97, 300.02, 108.49,
        299.96, 110.81, 300.09, 126.91, 300.01, 133.85, 300.05, 138.48, 300.00, 147.87, 300.01, 152.50,
        300.07, 154.83, 300.04, 161.91, 300.00, 164.24, 299.97, 168.95, 300.03, 173.49, 300.03, 177.75,
        299.99, 179.62, 299.98, 185.57, 300.03, 187.92, 300.06, 192.56, 300.02, 197.14, 300.06, 204.12,
        299.97, 212.56, 300.03, 216.92, 300.04, 221.53, 299.98, 226.30, 300.06, 233.11, 300.07, 239.06,
        300.00, 248.31, 300.08, 252.99, 299.99, 259.90, 300.08, 264.46, 300.08, 266.80, 300.02, 271.42,
        299.96, 273.74, 299.96, 275.85, 300.03, 280.05, 299.99, 282.17, 300.02, 286.35, 297.67, 291.15,
        293.57, 291.24, 289.24, 291.29, 287.08, 291.29, 282.63, 291.37, 278.26, 291.31, 273.86, 291.37,
        262.73, 291.35, 260.50, 291.42, 258.26, 291.43, 256.05, 291.50, 251.98, 291.76, 250.09, 292.20,
        249.75, 293.82, 249.18, 300.19, 248.95, 302.37, 248.48, 304.60, 247.76, 306.86, 246.55, 309.04,
        245.16, 310.40, 243.61, 311.49, 241.31, 312.52, 238.96, 313.15, 236.54, 313.44, 234.21, 313.45,
        230.04, 313.42, 219.43, 313.18, 215.31, 313.18, 212.96, 313.14, 208.67, 313.19, 199.95, 312.93,
        197.78, 312.90, 195.67, 312.95, 191.25, 312.94, 180.19, 312.65, 178.07, 312.66, 173.73, 312.60,
        169.44, 312.65, 167.04, 312.61, 160.59, 312.40, 158.48, 312.41, 156.23, 312.37, 149.72, 312.16,
        147.49, 312.16, 142.87, 312.02, 140.61, 311.93, 138.34, 311.78, 133.99, 311.64, 131.77, 311.54,
        127.24, 311.48, 122.74, 311.31, 120.63, 311.26, 118.48, 311.28, 114.07, 311.26, 111.90, 311.20,
        109.72, 311.19, 100.74, 310.91, 96.31, 310.86, 94.11, 310.75, 85.28, 310.44, 78.57, 310.31,
        73.89, 310.16, 71.73, 310.14, 69.50, 310.03, 60.58, 309.90, 53.88, 309.60, 47.00, 309.34,
        38.19, 309.20, 31.17, 308.97, 28.90, 308.78, 24.18, 308.46, 17.73, 308.09, 11.40, 307.66,
        9.37, 307.56, 7.30, 307.36, 3.04, 306.82, 0.96, 306.42, -0.02, 304.45, -0.03, 302.34,
        0.02, 293.35, -0.01, 291.08, -0.00, 286.48, -0.05, 282.85, -0.00, 278.25, -0.02, 275.95,
        0.02, 273.70, -0.04, 266.72, 0.01, 262.06, -0.02, 255.11, 0.05, 248.18, -0.01, 243.57,
        0.03, 237.62, 0.02, 233.02, -0.02, 230.75, -0.11, 228.46, 0.04, 219.19, -0.06, 212.33,
        -0.05, 209.97, 0.01, 207.62, -0.04, 200.79, 0.02, 188.86, -0.05, 184.24, -0.00, 177.22,
        -0.06, 168.94, 0.01, 161.84, -0.01, 157.22, -0.06, 154.85, 0.03, 150.14, -0.06, 143.23,
        -0.06, 140.91, 0.01, 138.50, 0.02, 133.87, -0.02, 131.54, 0.02, 122.13, -0.07, 115.15,
        -0.01, 112.81, -0.05, 110.53, -0.01, 108.21, -0.08, 98.93, -0.02, 94.18, -0.00, 89.53,
        -0.05, 87.21, -0.05, 84.85, 0.02, 78.99, -0.06, 74.43, -0.05, 72.56, 0.06, 63.73,
        -0.05, 59.02, -0.00, 47.40, -0.01, 45.09, -0.08, 40.50, 0.01, 32.20, -0.05, 23.00,
        -0.02, 15.99, -0.05, 6.82, 0.00, 0.00, -0.05, -8.91, -0.02, -11.07, -0.06, -13.27,
        -0.01, -15.39, -0.04, -23.80, 1.70, -24.16, 6.17, -24.12, 10.41, -23.95, 18.95, -24.02,
        25.71, -23.94, 30.27, -23.82, 34.81, -23.77, 41.63, -23.58, 43.80, -23.49, 46.06, -23.47,
        52.75, -23.22, 57.35, -23.11, 66.51, -22.98, 71.14, -22.88, 73.41, -22.79, 77.79, -22.75,
        82.24, -22.65, 93.63, -22.57, 98.34, -22.66, 107.47, -22.71, 116.45, -22.29, 118.66, -22.25,
        123.20, -22.24, 125.21, -22.18, 127.61, -21.85, 128.88, -21.46, 130.07, -20.87, 132.09, -19.80,
        133.71, -19.00, 135.80, -18.99, 139.15, -20.36, 141.39, -21.08, 143.91, -21.48, 148.28, -21.79,
        154.97, -21.66, 159.55, -21.68, 163.93, -21.62, 166.09, -21.64, 177.17, -21.37, 179.54, -21.25,
        183.89, -21.22, 186.02, -21.23, 188.27, -21.12, 190.42, -21.15, 197.05, -21.04, 203.76, -20.84,
        215.00, -20.42, 217.34, -20.42, 221.94, -20.33, 226.59, -20.31, 228.88, -20.19, 231.04, -20.20,
        235.71, -20.06, 237.89, -20.03, 240.10, -19.92, 242.41, -19.67, 244.65, -19.16, 246.88, -18.36,
        248.92, -17.35, 250.91, -16.21, 252.75, -15.00, 254.53, -13.78, 256.28, -12.70, 257.95, -11.82,
        259.60, -11.15, 261.45, -10.75, 263.46, -10.57, 265.59, -10.55, 267.46, -10.76, 269.39, -11.16,
        271.17, -11.81, 272.53, -12.75, 273.66, -13.83, 274.76, -15.16, 276.06, -16.88, 277.79, -18.51,
        278.98, -19.30, 280.85, -19.96, 282.82, -20.25, 284.78, -20.17, 286.96, -19.91, 289.03, -19.60,
        293.22, -19.19, 295.25, -19.05, 297.24, -19.05, 299.20, -19.10,
    };

    private static readonly double[] PylonXY =
    {
        239.54, 3.02, 239.52, 4.12, 239.38, 5.38, 239.13, 6.62, 238.75, 7.79, 238.27, 8.89,
        237.74, 9.93, 237.19, 10.87, 234.90, 14.49, 233.35, 17.12, 232.92, 18.00, 232.55, 18.88,
        232.34, 19.68, 232.22, 20.42, 232.20, 21.17, 232.29, 21.87, 232.47, 22.66, 232.72, 23.38,
        233.08, 24.17, 236.38, 30.43, 237.95, 33.15, 239.51, 35.77, 240.01, 36.75, 239.96, 2.59,
    };

    private static readonly double[] HeadlandXY =
    {
        280.03, 6.10, 279.98, 18.22, 280.04, 31.12, 279.95, 35.97, 280.04, 44.98, 279.97, 51.73,
        280.05, 63.38, 279.99, 67.41, 280.04, 78.23, 279.98, 80.95, 280.07, 87.54, 279.98, 92.39,
        280.00, 99.33, 280.06, 104.06, 279.96, 111.09, 280.01, 115.43, 280.01, 120.01, 280.06, 122.60,
        280.09, 126.89, 280.01, 133.55, 280.05, 138.45, 279.99, 147.81, 280.01, 152.56, 280.07, 155.03,
        280.04, 161.62, 279.97, 168.89, 280.03, 173.73, 280.03, 177.53, 279.99, 179.55, 279.98, 185.56,
        280.06, 192.49, 280.02, 197.05, 280.05, 204.10, 279.97, 212.48, 280.03, 217.05, 280.04, 221.36,
        279.98, 226.23, 280.06, 233.27, 280.08, 239.02, 280.00, 246.00, 280.00, 248.55, 280.07, 253.03,
        280.00, 259.62, 280.08, 266.76, 280.02, 271.33, 278.06, 271.31, 273.73, 271.37, 269.51, 271.38,
        262.75, 271.35, 260.12, 271.42, 257.61, 271.44, 255.40, 271.52, 252.97, 271.64, 250.56, 271.81,
        248.06, 272.15, 245.54, 272.73, 243.12, 273.45, 240.81, 274.48, 238.65, 275.80, 236.67, 277.37,
        234.91, 279.18, 233.39, 281.20, 232.13, 283.40, 231.16, 285.73, 230.50, 288.16, 230.17, 289.78,
        229.84, 291.97, 229.71, 293.41, 219.75, 293.18, 212.76, 293.15, 208.90, 293.18, 202.52, 292.98,
        198.06, 292.90, 195.33, 292.95, 191.59, 292.94, 180.63, 292.66, 178.27, 292.66, 173.62, 292.60,
        169.45, 292.65, 161.09, 292.41, 156.77, 292.37, 150.22, 292.17, 147.85, 292.16, 143.48, 292.03,
        141.70, 291.96, 138.97, 291.79, 132.16, 291.54, 127.67, 291.48, 123.21, 291.31, 121.10, 291.26,
        114.34, 291.25, 110.08, 291.19, 101.24, 290.92, 97.00, 290.87, 94.75, 290.76, 85.64, 290.44,
        78.98, 290.31, 74.53, 290.17, 72.32, 290.14, 69.74, 290.03, 61.08, 289.90, 54.59, 289.61,
        47.46, 289.34, 40.79, 289.24, 36.39, 289.14, 32.37, 289.00, 30.64, 288.85, 25.43, 288.50,
        20.00, 288.18, 19.94, 282.75, 20.01, 273.48, 19.96, 266.85, 20.01, 262.05, 19.98, 255.18,
        20.04, 248.36, 19.99, 243.52, 20.03, 237.47, 19.98, 230.46, 19.90, 228.25, 19.98, 224.19,
        20.03, 218.83, 19.94, 212.23, 20.01, 207.56, 19.96, 200.73, 20.01, 188.89, 19.95, 184.16,
        20.00, 177.31, 19.94, 169.06, 20.01, 161.74, 19.99, 157.12, 19.94, 154.80, 20.02, 149.92,
        19.94, 143.04, 19.94, 141.21, 20.01, 138.52, 20.02, 133.95, 19.98, 131.38, 20.02, 122.15,
        19.94, 115.30, 19.99, 113.32, 19.96, 110.52, 19.99, 108.07, 19.92, 98.86, 19.99, 94.16,
        20.00, 89.67, 19.95, 85.12, 20.02, 79.27, 19.95, 72.71, 20.06, 64.06, 20.02, 61.14,
        19.95, 58.69, 20.00, 47.35, 19.99, 44.75, 19.92, 40.53, 20.02, 32.50, 19.95, 22.98,
        19.98, 15.98, 19.95, 6.92, 20.00, -0.11, 19.98, -4.00, 25.33, -3.94, 29.84, -3.82,
        34.49, -3.77, 42.99, -3.50, 45.57, -3.47, 52.06, -3.23, 59.27, -3.07, 63.92, -3.01,
        70.54, -2.88, 73.18, -2.78, 77.43, -2.75, 81.97, -2.65, 93.58, -2.57, 98.51, -2.66,
        107.07, -2.70, 115.71, -2.30, 118.62, -2.25, 122.52, -2.24, 124.82, -1.08, 127.15, -0.10,
        129.58, 0.57, 132.09, 0.94, 133.61, 1.00, 135.71, 1.01, 138.23, 0.87, 140.72, 0.40,
        143.13, -0.37, 146.03, -1.56, 148.80, -1.77, 154.73, -1.66, 159.49, -1.68, 164.19, -1.62,
        166.02, -1.64, 176.42, -1.38, 179.54, -1.25, 185.61, -1.23, 187.28, -1.15, 188.56, -1.12,
        190.34, -1.15, 196.63, -1.04, 203.02, -0.85, 214.22, -0.43, 217.14, -0.42, 221.76, -0.33,
        226.06, -0.31, 227.83, -0.22, 229.01, -0.19, 230.80, -0.20, 235.12, -0.07, 237.23, -0.04,
        238.53, 0.03, 239.05, 0.08, 239.51, 0.31, 240.44, 0.84, 243.22, 2.71, 245.77, 4.32,
        246.92, 4.97, 248.59, 5.86, 250.40, 6.70, 252.04, 7.37, 254.44, 8.18, 257.29, 8.81,
        259.65, 9.17, 261.66, 9.35, 263.26, 9.43, 265.39, 9.45, 267.75, 9.33, 269.62, 9.12,
        271.53, 8.82, 273.47, 8.42, 275.91, 7.75, 278.01, 6.99,
    };
}

/// <summary>
/// A field's tram lines as the tractor's centre drives them, and the rule a turn along them keeps.
/// </summary>
/// <param name="Passes">Each tram pass's centre line, as a straight segment past both ends of the field.</param>
/// <param name="HeadlandRing">The headland tram line's centre, a closed ring.</param>
public sealed record TramLines(IReadOnlyList<IReadOnlyList<Vec2>> Passes, IReadOnlyList<Vec2> HeadlandRing)
{
    /// <summary>How far from a tram line a point of a turn may be and still be on it, metres: what a
    /// tractor's centre wanders from the line it follows.</summary>
    public const double OnLine = 0.3;

    /// <summary>Lines that cross at less than this are one line, not a corner to round.</summary>
    public const double MinJunctionRad = 30 * Math.PI / 180;

    /// <summary>Where a pass's tram line meets the headland's, and the sharper angle between the two.</summary>
    public readonly record struct Junction(Vec2 At, double AngleRad);

    public IReadOnlyList<Junction> Junctions { get; } = FindJunctions(Passes, HeadlandRing);

    /// <summary>Metres from the nearest tram line.</summary>
    public double Off(Vec2 p)
    {
        double best = double.MaxValue;
        foreach (var line in Passes) best = Math.Min(best, DistanceToLine(p, line, closed: false));
        return Math.Min(best, DistanceToLine(p, HeadlandRing, closed: true));
    }

    /// <summary>
    /// How far from the tram lines a turn of radius <paramref name="radius"/> may be at <paramref name="p"/>:
    /// <see cref="OnLine"/>, and near a junction what a bend of that radius from one line onto the other
    /// cuts off the corner, r (1 - sin(a/2)) for lines a apart (the sharper of the two turns there: 1.76 m
    /// at 6 m square to the passes), over the bend's own reach, r / tan(a/2), and 1 m more.
    /// </summary>
    public double Allowed(Vec2 p, double radius)
    {
        double allowed = OnLine;
        foreach (var j in Junctions)
        {
            double half = j.AngleRad / 2;
            double reach = radius / Math.Tan(half) + 1;
            if (Distance(p, j.At) <= reach) allowed = Math.Max(allowed, radius * (1 - Math.Sin(half)) + OnLine);
        }
        return allowed;
    }

    /// <summary>A path against the tram lines: the most it is off them beyond what is allowed, and how many
    /// metres of it are off them beyond what is allowed (the crop it drives over in the headland).</summary>
    public (double WorstExcess, double MetresOff, Vec2 Worst) Judge(IReadOnlyList<Vec3> path, double radius)
    {
        double worst = 0, metres = 0;
        var worstAt = new Vec2(path[0].Easting, path[0].Northing);
        for (int i = 0; i < path.Count; i++)
        {
            var p = new Vec2(path[i].Easting, path[i].Northing);
            double excess = Off(p) - Allowed(p, radius);
            if (excess > worst) { worst = excess; worstAt = p; }
            if (excess > 0 && i > 0)
                metres += Distance(p, new Vec2(path[i - 1].Easting, path[i - 1].Northing));
        }
        return (worst, metres, worstAt);
    }

    private static List<Junction> FindJunctions(IReadOnlyList<IReadOnlyList<Vec2>> passes, IReadOnlyList<Vec2> ring)
    {
        var found = new List<Junction>();
        foreach (var line in passes)
            for (int a = 0; a + 1 < line.Count; a++)
                for (int b = 0; b < ring.Count; b++)
                {
                    Vec2 p1 = line[a], p2 = line[a + 1], q1 = ring[b], q2 = ring[(b + 1) % ring.Count];
                    double rx = p2.Easting - p1.Easting, ry = p2.Northing - p1.Northing;
                    double sx = q2.Easting - q1.Easting, sy = q2.Northing - q1.Northing;
                    double den = rx * sy - ry * sx;
                    if (Math.Abs(den) < 1e-12) continue;
                    double qpx = q1.Easting - p1.Easting, qpy = q1.Northing - p1.Northing;
                    double t = (qpx * sy - qpy * sx) / den, u = (qpx * ry - qpy * rx) / den;
                    if (t < 0 || t > 1 || u < 0 || u > 1) continue;
                    // The ring's way here over 4 m, not one short edge of it.
                    var before = Along(ring, b, -2);
                    var after = Along(ring, b + 1, 2);
                    double angle = Math.Abs(Math.Atan2(rx * (after.Northing - before.Northing) - ry * (after.Easting - before.Easting),
                        rx * (after.Easting - before.Easting) + ry * (after.Northing - before.Northing)));
                    if (angle > Math.PI / 2) angle = Math.PI - angle;
                    // A pass that runs along the headland's tram line (pass 0 by the west fence) is on it: no corner.
                    if (angle < MinJunctionRad) continue;
                    found.Add(new Junction(new Vec2(p1.Easting + t * rx, p1.Northing + t * ry), angle));
                }
        return found;
    }

    /// <summary>The point about <paramref name="metres"/> along the ring from corner <paramref name="i"/>.</summary>
    private static Vec2 Along(IReadOnlyList<Vec2> ring, int i, double metres)
    {
        int n = ring.Count, step = Math.Sign(metres);
        int at = ((i % n) + n) % n;
        double left = Math.Abs(metres);
        while (left > 0)
        {
            int next = ((at + step) % n + n) % n;
            left -= Distance(ring[at], ring[next]);
            at = next;
        }
        return ring[at];
    }

    /// <summary>Metres from <paramref name="p"/> to a line, or to a ring with <paramref name="closed"/>.</summary>
    public static double DistanceToLine(Vec2 p, IReadOnlyList<Vec2> line, bool closed)
    {
        double best = double.MaxValue;
        int count = closed ? line.Count : line.Count - 1;
        for (int i = 0; i < count; i++)
        {
            Vec2 a = line[i], b = line[(i + 1) % line.Count];
            double dx = b.Easting - a.Easting, dy = b.Northing - a.Northing, len2 = dx * dx + dy * dy;
            double t = len2 <= 0 ? 0 : Math.Clamp(((p.Easting - a.Easting) * dx + (p.Northing - a.Northing) * dy) / len2, 0, 1);
            best = Math.Min(best, Distance(p, new Vec2(a.Easting + t * dx, a.Northing + t * dy)));
        }
        return best;
    }

    public static double Distance(Vec2 a, Vec2 b) => Math.Sqrt((a.Easting - b.Easting) * (a.Easting - b.Easting) + (a.Northing - b.Northing) * (a.Northing - b.Northing));
}
