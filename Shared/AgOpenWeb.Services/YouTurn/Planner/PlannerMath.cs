// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// Sine, cosine and arctangent that give the same bits on every machine. <c>Math.Sin</c> and its
/// like are the operating system's, and differ in the last place between one system and another;
/// in a search that is enough for two machines to find two turns for one question (step 1.9: a
/// Mac and a Raspberry Pi differed on one turn in 900). The planner's answer to a question must be
/// the same wherever it is asked, so that what a tractor did can be asked again at a desk.
/// <para>Only additions, multiplications, divisions and square roots are used, which every
/// machine rounds alike. Good to about 1e-15: far finer than anything the planner compares.</para>
/// <para><b>Thread.</b> Static and stateless.</para>
/// </summary>
internal static class PlannerMath
{
    // Pi/2 in two parts: the first with its low bits clear, so a small whole number times it is exact.
    private const double HalfPiHigh = 1.57079632673412561417e+00, HalfPiLow = 6.07710050650619224932e-11;
    private const double TwoOverPi = 0.63661977236758134308;

    /// <summary>The angle less the nearest whole number of quarter turns, and which quarter.</summary>
    private static double Reduce(double x, out long quarter)
    {
        double k = Math.Round(x * TwoOverPi);
        quarter = (long)k;
        return (x - k * HalfPiHigh) - k * HalfPiLow;
    }

    // The series on -pi/4 .. pi/4, to the term below a double's last place.
    private static double SinSmall(double r)
    {
        double z = r * r;
        return r + r * z * (-1.0 / 6 + z * (1.0 / 120 + z * (-1.0 / 5040 + z * (1.0 / 362880 + z * (-1.0 / 39916800
            + z * (1.0 / 6227020800 + z * (-1.0 / 1307674368000 + z * (1.0 / 355687428096000))))))));
    }

    private static double CosSmall(double r)
    {
        double z = r * r;
        return 1 + z * (-1.0 / 2 + z * (1.0 / 24 + z * (-1.0 / 720 + z * (1.0 / 40320 + z * (-1.0 / 3628800
            + z * (1.0 / 479001600 + z * (-1.0 / 87178291200 + z * (1.0 / 20922789888000 + z * (-1.0 / 6402373705728000)))))))));
    }

    public static double Sin(double x)
    {
        if (double.IsNaN(x) || double.IsInfinity(x)) return double.NaN;
        double r = Reduce(x, out long q);
        return (q & 3) switch { 0 => SinSmall(r), 1 => CosSmall(r), 2 => -SinSmall(r), _ => -CosSmall(r) };
    }

    public static double Cos(double x)
    {
        if (double.IsNaN(x) || double.IsInfinity(x)) return double.NaN;
        double r = Reduce(x, out long q);
        return (q & 3) switch { 0 => CosSmall(r), 1 => -SinSmall(r), 2 => -CosSmall(r), _ => SinSmall(r) };
    }

    /// <summary>The arctangent of a number from 0 to 1.</summary>
    private static double AtanUnit(double z)
    {
        // Halve the angle twice (atan z = 2 atan(z / (1 + sqrt(1 + z z)))): then z is under 0.2 and the series is short.
        z /= 1 + Math.Sqrt(1 + z * z);
        z /= 1 + Math.Sqrt(1 + z * z);
        double s = z * z;
        double a = z * (1 + s * (-1.0 / 3 + s * (1.0 / 5 + s * (-1.0 / 7 + s * (1.0 / 9 + s * (-1.0 / 11 + s * (1.0 / 13
            + s * (-1.0 / 15 + s * (1.0 / 17 + s * (-1.0 / 19 + s * (1.0 / 21 + s * (-1.0 / 23 + s * (1.0 / 25)))))))))))));
        return 4 * a;
    }

    /// <summary>The angle of the point (x, y) from the x axis, -pi to pi, as <c>Math.Atan2</c>.</summary>
    public static double Atan2(double y, double x)
    {
        if (double.IsNaN(x) || double.IsNaN(y)) return double.NaN;
        double ax = Math.Abs(x), ay = Math.Abs(y);
        double a;
        if (ax == 0 && ay == 0) a = 0;
        else if (double.IsInfinity(ax) && double.IsInfinity(ay)) a = Math.PI / 4;
        else a = ay <= ax ? AtanUnit(ay / ax) : Math.PI / 2 - AtanUnit(ax / ay);
        if (x < 0 || (x == 0 && double.IsNegative(x))) a = Math.PI - a;
        return y < 0 || (y == 0 && double.IsNegative(y)) ? -a : a;
    }

    /// <summary>The angle whose cosine is <paramref name="x"/>, 0 to pi; NaN outside -1 to 1.</summary>
    public static double Acos(double x) => x < -1 || x > 1 || double.IsNaN(x) ? double.NaN : Atan2(Math.Sqrt((1 - x) * (1 + x)), x);
}
