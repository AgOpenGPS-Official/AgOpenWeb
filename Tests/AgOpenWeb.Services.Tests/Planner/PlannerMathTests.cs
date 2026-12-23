// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>The planner's own sine, cosine and arctangent (step 1.9): the same bits on every machine.</summary>
[TestFixture]
public class PlannerMathTests
{
    [Test]
    public void They_agree_with_the_systems_to_the_last_places()
    {
        var random = new Random(1);
        double worst = 0;
        for (int i = 0; i < 200_000; i++)
        {
            double x = (random.NextDouble() - 0.5) * 200;
            worst = Math.Max(worst, Math.Abs(PlannerMath.Sin(x) - Math.Sin(x)));
            worst = Math.Max(worst, Math.Abs(PlannerMath.Cos(x) - Math.Cos(x)));
            double px = (random.NextDouble() - 0.5) * 2000, py = (random.NextDouble() - 0.5) * 2000;
            worst = Math.Max(worst, Math.Abs(PlannerMath.Atan2(py, px) - Math.Atan2(py, px)));
            double c = random.NextDouble() * 2 - 1;
            // Near 1 and -1 the angle changes fast: the difference there is the cosine's last place, not the angle's.
            worst = Math.Max(worst, Math.Abs(PlannerMath.Acos(c) - Math.Acos(c)) * Math.Sqrt(1 - c * c));
        }
        Assert.That(worst, Is.LessThan(2e-14));
    }

    [Test]
    public void The_axes_and_the_ends_are_as_the_systems()
    {
        foreach (var (y, x) in new[] { (0.0, 1.0), (1.0, 0.0), (0.0, -1.0), (-1.0, 0.0), (0.0, 0.0), (-0.0, -1.0), (1.0, 1.0), (-1.0, -1.0), (1e-300, 1e300), (1e300, 1e-300) })
            Assert.That(PlannerMath.Atan2(y, x), Is.EqualTo(Math.Atan2(y, x)).Within(1e-15), $"atan2({y}, {x})");
        Assert.That(PlannerMath.Sin(0), Is.Zero);
        Assert.That(PlannerMath.Cos(0), Is.EqualTo(1));
        Assert.That(PlannerMath.Acos(1), Is.Zero);
        Assert.That(PlannerMath.Acos(-1), Is.EqualTo(Math.PI).Within(1e-15));
        Assert.That(PlannerMath.Acos(1.5), Is.NaN);
        Assert.That(PlannerMath.Sin(double.PositiveInfinity), Is.NaN);
    }

    [Test]
    public void The_bits_are_these_on_every_machine()
    {
        // Written down once on the development machine; the Raspberry Pi gives the same.
        long sum = 0;
        for (int i = 1; i <= 5000; i++)
        {
            double x = i * 0.7310585786300049 - 1800;
            sum = unchecked(sum * 31 + BitConverter.DoubleToInt64Bits(PlannerMath.Sin(x)));
            sum = unchecked(sum * 31 + BitConverter.DoubleToInt64Bits(PlannerMath.Cos(x)));
            sum = unchecked(sum * 31 + BitConverter.DoubleToInt64Bits(PlannerMath.Atan2(x, 1000 - i)));
            sum = unchecked(sum * 31 + BitConverter.DoubleToInt64Bits(PlannerMath.Acos(Math.IEEERemainder(x, 2) / 2)));
        }
        Console.WriteLine($"bits {sum}");
        Assert.That(sum, Is.EqualTo(Expected));
    }

    private const long Expected = -4600096634790398566;
}
