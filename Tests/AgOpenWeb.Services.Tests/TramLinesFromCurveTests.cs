// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Tram;
using AgOpenWeb.Services.Tram;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// Tram lines from a curve picked off the boundary, on the fields of #1346 and #1364 (from their dumps, in metres
/// from the boundary's first point).
/// </summary>
[TestFixture]
public class TramLinesFromCurveTests
{
    private const double Width = 15;

    private static (TramLineService Service, ConfigurationStore Store) Make(double trackWidth)
    {
        var store = new ConfigurationStore();
        store.Vehicle.TrackWidth = trackWidth;
        store.Tram.TramWidth = Width;
        return (new TramLineService(new TramLineOffsetService(), NullLogger<TramLineService>.Instance, store), store);
    }

    private static List<Vec3> Points(double[] xy)
    {
        var points = new List<Vec3>();
        for (int i = 0; i < xy.Length; i += 2) points.Add(new Vec3(xy[i], xy[i + 1], 0));
        return points;
    }

    private static Models.Track.Track Curve(double[] xy) => Models.Track.Track.FromCurve("Curve", CurveProcessing.CalculateHeadings(Points(xy)));

    private static double Distance(Vec2 p, IReadOnlyList<Vec3> line)
    {
        double best = double.MaxValue;
        for (int i = 0; i + 1 < line.Count; i++)
        {
            double de = line[i + 1].Easting - line[i].Easting, dn = line[i + 1].Northing - line[i].Northing;
            double l = de * de + dn * dn;
            double t = l == 0 ? 0 : Math.Clamp(((p.Easting - line[i].Easting) * de + (p.Northing - line[i].Northing) * dn) / l, 0, 1);
            best = Math.Min(best, Math.Sqrt(Math.Pow(line[i].Easting + t * de - p.Easting, 2) + Math.Pow(line[i].Northing + t * dn - p.Northing, 2)));
        }
        return best;
    }

    /// <summary>The places a line turns back on itself: a turn of more than 90° at a point.</summary>
    private static int TurnsBack(IReadOnlyList<Vec2> line)
    {
        int back = 0;
        for (int i = 1; i + 1 < line.Count; i++)
        {
            double ae = line[i].Easting - line[i - 1].Easting, an = line[i].Northing - line[i - 1].Northing;
            double be = line[i + 1].Easting - line[i].Easting, bn = line[i + 1].Northing - line[i].Northing;
            if (ae * be + an * bn < -1e-6) back++; // a square corner is not one
        }
        return back;
    }

    [Test]
    public void BuilderTramOnABoundaryCurve_NoZigzagAtItsBends()
    {
        var (service, _) = Make(1.5);
        var curve = Curve(Field1364Curve);
        service.SetBoundaryFence(Points(Field1364Fence));

        var lines = service.GenerateForSystem(new TramSystem
        {
            ReferenceTrackName = "Curve", TramWidth = Width, Mode = TramSystemMode.TrackLine, Offset = -7.5,
            Direction = TramDirection.Symmetric, PassCount = 12,
        }, curve, 210);

        var extended = CurveProcessing.ExtendCurveEnds(curve.Points);
        double worst = lines.SelectMany(l => l).Max(p =>
        {
            double d = Distance(p, extended);
            return Enumerable.Range(0, 12).SelectMany(i => new[] { 7.5 + 15 * i - 0.75, 7.5 + 15 * i + 0.75 }).Min(o => Math.Abs(o - d));
        });
        TestContext.Out.WriteLine(FormattableString.Invariant($"{lines.Count} lines, turns back {lines.Sum(TurnsBack)}, furthest from its distance {worst:F2} m"));
        Assert.Multiple(() =>
        {
            Assert.That(lines, Is.Not.Empty);
            Assert.That(lines.Sum(TurnsBack), Is.Zero, "a tram line runs back along itself");
            Assert.That(worst, Is.LessThan(0.5), "a tram line where there is no tram pass");
        });
    }

    [Test]
    public void ActiveBoundaryCurve_FirstTramHalfAWidthIn_ThenAWidthApart()
    {
        var (service, store) = Make(1.76);
        var curve = Curve(Field1346Curve);
        var fence = Points(Field1346Fence);
        service.SetBoundaryFence(fence);
        service.GenerateBoundaryTramTracks(fence);
        service.GenerateParallelTramLines(curve, 100);

        // Across the middle of the field, where the fence on the curve's side is straight.
        double[] Crossings() => service.ParallelTramLines
            .SelectMany(l => l.Zip(l.Skip(1)).Where(s => (s.First.Northing < 30) != (s.Second.Northing < 30))
                .Select(s => s.First.Easting + (30 - s.First.Northing) / (s.Second.Northing - s.First.Northing) * (s.Second.Easting - s.First.Easting) + 69.0))
            .Order().ToArray();
        double boundaryTram = service.OuterBoundaryTrack.Concat(service.InnerBoundaryTrack).Average(p => Distance(p, fence));
        var at = Crossings();
        TestContext.Out.WriteLine(FormattableString.Invariant($"boundary tram {boundaryTram:F2} m in; lines at {string.Join(", ", at.Select(a => a.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)))}"));

        Assert.That(boundaryTram, Is.EqualTo(7.5).Within(0.2));
        foreach (double wheel in new[] { 22.5 - 0.88, 22.5 + 0.88, 37.5 - 0.88, 37.5 + 0.88 })
            Assert.That(at.Min(a => Math.Abs(a - wheel)), Is.LessThan(0.3), $"no wheel track {wheel} m from the fence");
        Assert.That(service.ParallelTramLines.Sum(TurnsBack), Is.Zero);

        // The start pass moves them: a line less on the curve's side.
        store.Tram.StartPass = 2;
        service.GenerateParallelTramLines(curve, 100);
        Assert.That(Crossings().Min(), Is.EqualTo(37.5 - 0.88).Within(0.3));
    }

    [Test]
    public void NoTrack_LanesFollowTheBoundaryTram()
    {
        var (service, _) = Make(1.8);
        var fence = new List<Vec3> { new(0, 0, 0), new(200, 0, 0), new(200, 200, 0), new(0, 200, 0), new(0, 0, 0) };
        service.SetBoundaryFence(fence);
        service.GenerateConcentricTramLanes();

        var inset = service.ParallelTramLines.Take(4).Select(l => l.Min(p => p.Easting)).ToArray();
        Assert.That(inset, Is.EqualTo(new[] { 21.6, 23.4, 36.6, 38.4 }).Within(0.05)); // 22.5 and 37.5 m, either wheel
    }

    [TestCase(20, true)]  // fits between the arms, 60 m apart
    [TestCase(40, false)] // does not: nothing between them, no straight from one arm to the other
    public void UShapedCurve_ALineBetweenTheArmsOnlyWhereItFits(double offset, bool fits)
    {
        var points = new List<Vec3>();
        for (int n = 0; n < 200; n += 2) points.Add(new Vec3(0, n, 0));
        for (int a = 0; a <= 180; a += 4) points.Add(new Vec3(30 - 30 * Math.Cos(a * Math.PI / 180), 200 + 30 * Math.Sin(a * Math.PI / 180), 0));
        for (int n = 198; n >= 0; n -= 2) points.Add(new Vec3(60, n, 0));
        var curve = Models.Track.Track.FromCurve("U", CurveProcessing.CalculateHeadings(points));
        var fence = new List<Vec3> { new(-100, 0, 0), new(160, 0, 0), new(160, 300, 0), new(-100, 300, 0) };

        var between = TramLineService.OffsetPointsSegmented(curve, offset, fence).SelectMany(l => l)
            .Where(p => p.Easting is > 1 and < 59 && p.Northing < 200).ToList();

        Assert.That(between.Count > 0, Is.EqualTo(fits));
        if (fits) Assert.That(between.Min(p => Distance(p, points)), Is.EqualTo(offset).Within(0.1));
    }

    [Test]
    public void InsideAWideBend_TheLineGoesRoundItAtItsDistance()
    {
        var points = new List<Vec3>();
        for (int n = 0; n < 120; n += 2) points.Add(new Vec3(0, n, 0));
        for (int a = 0; a <= 90; a += 2) points.Add(new Vec3(60 - 60 * Math.Cos(a * Math.PI / 180), 120 + 60 * Math.Sin(a * Math.PI / 180), 0));
        for (int e = 62; e <= 180; e += 2) points.Add(new Vec3(e, 180, 0));
        var curve = Models.Track.Track.FromCurve("Bend", CurveProcessing.CalculateHeadings(points));

        foreach (double offset in new[] { 22.5, 37.5, 52.5, -22.5 })
        {
            var line = TramLineService.OffsetPointsSegmented(curve, offset, null).Single();
            var halfway = line.Zip(line.Skip(1), (a, b) => new Vec2((a.Easting + b.Easting) / 2, (a.Northing + b.Northing) / 2));
            Assert.That(halfway.Concat(line).Where(p => p.Easting > -50 && p.Northing > 0 && p.Easting < 180).Select(p => Distance(p, points)),
                Is.All.EqualTo(Math.Abs(offset)).Within(0.2), $"{offset} m from the curve");
        }
    }

    /// <summary>A curve right round the field: its lines go all the way round, over the curve's own start too, and
    /// round each corner at their distance, a wheel track right beside the curve as well.</summary>
    [Test]
    public void ClosedCurveWithCorners_EachLineIsARing(
        [Values(0.6, 0.88, 5.1, 6.75, 37.5, -0.88, -2.5, -22.5)] double offset, [Values(2, 2.5, 90)] double spacing)
    {
        var corners = new (double E, double N)[] { (0, 0), (0, 90), (90, 90), (90, 0), (0, 0) };
        var points = new List<Vec3> { new(0, 0, 0) };
        for (int c = 0; c < 4; c++)
        {
            int steps = (int)Math.Round(90 / spacing);
            for (int k = 1; k <= steps; k++)
                points.Add(new Vec3(corners[c].E + (corners[c + 1].E - corners[c].E) * k / steps, corners[c].N + (corners[c + 1].N - corners[c].N) * k / steps, 0));
        }
        var curve = Models.Track.Track.FromCurve("Ring", CurveProcessing.CalculateHeadings(points));
        curve.IsClosed = true;

        var ring = TramLineService.OffsetPointsSegmented(curve, offset, null).Single();

        Assert.Multiple(() =>
        {
            Assert.That(Distance(ring[0], new[] { new Vec3(ring[^1].Easting, ring[^1].Northing, 0), new Vec3(ring[^1].Easting, ring[^1].Northing, 0) }), Is.LessThan(0.01), "the ring is open");
            Assert.That(TurnsBack(ring), Is.Zero);
            var along = ring.Zip(ring.Skip(1), (a, b) => Enumerable.Range(0, 10).Select(k =>
                new Vec2(a.Easting + (b.Easting - a.Easting) * k / 10, a.Northing + (b.Northing - a.Northing) * k / 10))).SelectMany(l => l);
            Assert.That(along.Max(p => Distance(p, points)), Is.LessThan(Math.Abs(offset) + 1.5), "a corner cut by more than the points' spacing");
            Assert.That(along.Min(p => Distance(p, points)), Is.GreaterThan(Math.Abs(offset) - 0.3));
        });
    }

    [Test]
    public void WaterPivot_TheLinesAreCircles()
    {
        var pivot = Models.Track.Track.FromPivot("Pivot", new Vec3(0, 0, 0), 100);
        var ring = TramLineService.OffsetPointsSegmented(pivot, 22.5, null).Single();
        var radii = ring.Select(p => Math.Sqrt(p.Easting * p.Easting + p.Northing * p.Northing)).ToList();
        Assert.That(radii.Max() - radii.Min(), Is.LessThan(0.01));
        Assert.That(Math.Abs(radii[0] - 100), Is.EqualTo(22.5).Within(0.01));
        Assert.That(Math.Sqrt(Math.Pow(ring[0].Easting - ring[^1].Easting, 2) + Math.Pow(ring[0].Northing - ring[^1].Northing, 2)), Is.LessThan(0.01));
    }

    private static readonly double[] Field1346Fence =
    {
        0, 0, 0, 35.9, 0, 71.81, -5.13, 75.48, -23.45, 74.64, -44.91, 76.35, -59.91, 76.7, -66.63, 71.43, -69.11, 57.72, -68.87, 43.46, -69.37, 0.71,
        -34.69, 0.35, 0, 0,
    };

    private static readonly double[] Field1346Curve =
    {
        -69.61, -19.29, -69.58, -17.29, -69.56, -15.29, -69.54, -13.29, -69.51, -11.29, -69.49, -9.29, -69.47, -7.29, -69.44, -5.29, -69.42, -3.29,
        -69.4, -1.29, -69.37, 0.71, -69.36, 1.7, -69.35, 2.7, -69.34, 3.69, -69.33, 4.68, -69.31, 5.68, -69.3, 6.67, -69.29, 7.67, -69.28, 8.66,
        -69.27, 9.65, -69.26, 10.65, -69.24, 11.64, -69.23, 12.64, -69.22, 13.63, -69.21, 14.63, -69.2, 15.62, -69.19, 16.61, -69.18, 17.61,
        -69.16, 18.6, -69.15, 19.6, -69.14, 20.59, -69.13, 21.59, -69.12, 22.58, -69.11, 23.57, -69.09, 24.57, -69.08, 25.56, -69.07, 26.56,
        -69.06, 27.55, -69.05, 28.54, -69.04, 29.54, -69.02, 30.53, -69.01, 31.53, -69, 32.52, -68.99, 33.52, -68.98, 34.51, -68.97, 35.5,
        -68.95, 36.5, -68.94, 37.49, -68.93, 38.49, -68.92, 39.48, -68.91, 40.47, -68.9, 41.47, -68.88, 42.46, -68.87, 43.46, -68.89, 44.41,
        -68.91, 45.36, -68.92, 46.31, -68.94, 47.26, -68.95, 48.21, -68.97, 49.16, -68.98, 50.11, -69, 51.06, -69.02, 52.01, -69.03, 52.96,
        -69.05, 53.91, -69.06, 54.86, -69.08, 55.81, -69.1, 56.76, -69.11, 57.72, -68.94, 58.69, -68.76, 59.67, -68.58, 60.65, -68.4, 61.63,
        -68.23, 62.61, -68.05, 63.59, -67.87, 64.57, -67.69, 65.55, -67.52, 66.53, -67.34, 67.51, -67.16, 68.49, -66.99, 69.47, -66.81, 70.45,
        -66.63, 71.43, -65.88, 72.02, -65.14, 72.6, -64.39, 73.19, -63.64, 73.77, -62.89, 74.36, -62.15, 74.94, -61.4, 75.53, -60.65, 76.11,
        -59.91, 76.7, -58.33, 77.93, -56.75, 79.16, -55.18, 80.39, -53.6, 81.63, -52.03, 82.86, -50.45, 84.09, -48.88, 85.32, -47.3, 86.56,
        -45.73, 87.79, -44.15, 89.02,
    };

    private static readonly double[] Field1364Fence =
    {
        0, 0, 0.53, 1.28, 1, 4.8, 1.46, 6.66, 2.25, 8.51, 2.37, 9.36, 3.49, 10.89, 3.96, 12.01, 5.89, 13.8, 6.53, 15.01, 7.57, 16.12, 9.64, 17.59,
        10.36, 18.56, 11.94, 19.41, 14.25, 21.19, 16.41, 21.99, 21.15, 24.24, 26.07, 25.95, 27.55, 26.7, 36.17, 28.95, 41.5, 29.85, 51.09, 32.03,
        54.32, 32.54, 61.46, 33.09, 75.87, 33.48, 95.88, 34.27, 109.09, 34.55, 123.43, 34.38, 132.8, 34.91, 139.4, 34.92, 140.89, 34.58,
        141.81, 34.55, 147.85, 34.92, 148.73, 34.86, 149.57, 34.29, 153.49, 34.13, 156.03, 33.35, 160.3, 32.85, 161.56, 32.91, 162.52, 32.15,
        164.95, 31.52, 165.86, 30.64, 167.7, 30.21, 160.82, -1.56, 153.95, -33.33, 115.46, -25, 76.97, -16.66, 38.49, -8.33, 0, 0,
    };

    private static readonly double[] Field1364Curve =
    {
        187.18, 25.69, 185.24, 26.15, 183.29, 26.6, 181.34, 27.05, 179.39, 27.5, 177.44, 27.95, 175.49, 28.41, 173.55, 28.86, 171.6, 29.31,
        169.65, 29.76, 167.7, 30.21, 166.78, 30.43, 165.86, 30.64, 165.41, 31.08, 164.95, 31.52, 164.14, 31.73, 163.33, 31.94, 162.52, 32.15,
        162.04, 32.53, 161.56, 32.91, 160.93, 32.88, 160.3, 32.85, 159.45, 32.95, 158.59, 33.05, 157.74, 33.15, 156.89, 33.25, 156.03, 33.35,
        155.18, 33.61, 154.34, 33.87, 153.49, 34.13, 152.51, 34.17, 151.53, 34.21, 150.55, 34.25, 149.57, 34.29, 149.15, 34.58, 148.73, 34.86,
        147.85, 34.92, 146.98, 34.87, 146.12, 34.82, 145.26, 34.77, 144.39, 34.71, 143.53, 34.66, 142.67, 34.61, 141.81, 34.55, 140.89, 34.58,
        140.14, 34.75, 139.4, 34.92, 138.46, 34.91, 137.52, 34.91, 136.57, 34.91, 135.63, 34.91, 134.68, 34.91, 133.74, 34.91, 132.8, 34.91,
        131.86, 34.85, 130.92, 34.8, 129.99, 34.75, 129.05, 34.7, 128.11, 34.64, 127.18, 34.59, 126.24, 34.54, 125.3, 34.48, 124.37, 34.43,
        123.43, 34.38, 122.47, 34.39, 121.52, 34.4, 120.56, 34.41, 119.61, 34.42, 118.65, 34.44, 117.7, 34.45, 116.74, 34.46, 115.78, 34.47,
        114.83, 34.48, 113.87, 34.49, 112.92, 34.5, 111.96, 34.52, 111.01, 34.53, 110.05, 34.54, 109.09, 34.55, 108.15, 34.53, 107.21, 34.51,
        106.26, 34.49, 105.32, 34.47, 104.38, 34.45, 103.43, 34.43, 102.49, 34.41, 101.54, 34.39, 100.6, 34.37, 99.66, 34.35, 98.71, 34.33,
        97.77, 34.31, 96.83, 34.29, 95.88, 34.27, 94.93, 34.23, 93.98, 34.19, 93.02, 34.16, 92.07, 34.12, 91.12, 34.08, 90.17, 34.04, 89.21, 34,
        88.26, 33.97, 87.31, 33.93, 86.36, 33.89, 85.4, 33.85, 84.45, 33.82, 83.5, 33.78, 82.54, 33.74, 81.59, 33.7, 80.64, 33.66, 79.69, 33.63,
        78.73, 33.59, 77.78, 33.55, 76.83, 33.51, 75.87, 33.48, 74.91, 33.45, 73.95, 33.42, 72.99, 33.4, 72.03, 33.37, 71.07, 33.35, 70.11, 33.32,
        69.15, 33.3, 68.19, 33.27, 67.23, 33.25, 66.27, 33.22, 65.3, 33.19, 64.34, 33.17, 63.38, 33.14, 62.42, 33.12, 61.46, 33.09, 60.57, 33.02,
        59.68, 32.95, 58.78, 32.88, 57.89, 32.81, 57, 32.74, 56.11, 32.68, 55.21, 32.61, 54.32, 32.54, 53.51, 32.41, 52.7, 32.28, 51.9, 32.16,
        51.09, 32.03, 50.13, 31.81, 49.17, 31.59, 48.21, 31.37, 47.25, 31.16, 46.29, 30.94, 45.33, 30.72, 44.37, 30.5, 43.41, 30.29, 42.45, 30.07,
        41.5, 29.85, 40.61, 29.7, 39.72, 29.55, 38.83, 29.4, 37.95, 29.25, 37.06, 29.1, 36.17, 28.95, 35.21, 28.7, 34.26, 28.45, 33.3, 28.2,
        32.34, 27.95, 31.38, 27.7, 30.43, 27.45, 29.47, 27.2, 28.51, 26.95, 27.55, 26.7, 26.81, 26.32, 26.07, 25.95, 25.25, 25.66, 24.43, 25.38,
        23.61, 25.09, 22.79, 24.81, 21.97, 24.52, 21.15, 24.24, 20.36, 23.87, 19.57, 23.49, 18.78, 23.12, 17.99, 22.74, 17.2, 22.37, 16.41, 21.99,
        15.69, 21.72, 14.97, 21.45, 14.25, 21.19, 13.48, 20.59, 12.71, 20, 11.94, 19.41, 11.15, 18.99, 10.36, 18.56, 10, 18.08, 9.64, 17.59,
        8.95, 17.1, 8.26, 16.61, 7.57, 16.12, 7.05, 15.57, 6.53, 15.01, 6.21, 14.41, 5.89, 13.8, 5.24, 13.21, 4.6, 12.61, 3.96, 12.01, 3.72, 11.45,
        3.49, 10.89, 2.93, 10.13, 2.37, 9.36, 2.25, 8.51, 1.98, 7.89, 1.72, 7.27, 1.46, 6.66, 1.23, 5.73, 1, 4.8, 0.89, 3.92, 0.77, 3.04, 0.65, 2.16,
        0.53, 1.28, 0.27, 0.64, 0, 0, -0.77, -1.85, -1.54, -3.69, -2.31, -5.54, -3.07, -7.39, -3.84, -9.23, -4.61, -11.08, -5.38, -12.93,
        -6.15, -14.77, -6.92, -16.62, -7.68, -18.47,
    };
}
