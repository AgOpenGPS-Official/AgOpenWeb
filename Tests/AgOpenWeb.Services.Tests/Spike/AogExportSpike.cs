// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Spike;

/// <summary>
/// SPIKE (Plans/UTURN_PLANNER_PLAN.md). Not for develop. The spike's test fields written as AgOpenGPS field folders,
/// to drive the same fields in AgOpenGPS's own simulator and see how its U-turns fare on them.
/// <para>
/// The app never writes AgOpenGPS's formats (it imports them once); this is test code that does, from the
/// format as AgOpenGPS's file readers take it: Field.txt (the origin), Boundary.txt (the outer boundary first,
/// then the obstacles as inner boundaries, not driven through), TrackLines.txt (the AB lines and curves),
/// and the empty files AgOpenGPS makes for a new field. Points are metres east and north of the origin on
/// AgOpenGPS's local plane (ours is the same). AgOpenGPS does not space a loaded boundary's points or work
/// out their headings, so they are written every 2 m with the heading along the boundary there.
/// </para>
/// <para>
/// SPIKE_AOG_OUT=dir, SPIKE_AOG_FIELDS="Baetas,G04 sidebay" (names, or part of one), with SPIKE_FIELDS as
/// for the walks (none: the farm fields; gen:36:7; isl:18:11). Every folder written is read back with the
/// app's own importers and held against the field it was made from.
/// </para>
/// </summary>
[TestFixture, NonParallelizable]
public class AogExportSpike
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const string Nl = "\r\n";

    [Test]
    public void Export_the_test_fields_as_AgOpenGPS_field_folders()
    {
        string outDir = Environment.GetEnvironmentVariable("SPIKE_AOG_OUT") ?? "";
        if (outDir.Length == 0) Assert.Ignore("SPIKE_AOG_OUT not set");
        var wanted = (Environment.GetEnvironmentVariable("SPIKE_AOG_FIELDS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var report = new StringBuilder();
        int written = 0;
        foreach (var f in TurnSpikeS1.LoadFields())
        {
            if (wanted.Length > 0 && !wanted.Any(w => f.Name.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            string dir = Path.Combine(outDir, "Spike " + f.Name);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var plane = new LocalPlane(f.Origin, new SharedFieldProperties());
            (double E, double N) L(Wgs84 p) { var g = plane.ConvertWgs84ToGeoCoord(p); return (g.Easting, g.Northing); }
            var outer = f.Outer.Select(L).ToList();
            var inner = f.Inner.Select(r => r.Select(L).ToList()).ToList();
            List<(string Name, List<(double E, double N)> Points)> tracks = f.Tracks.Select(t => (t.Name, t.Points.Select(L).ToList())).ToList();

            File.WriteAllText(Path.Combine(dir, "Field.txt"), string.Join(Nl,
                DateTime.Now.ToString("yyyy-MMMM-dd hh:mm:ss tt", Inv), "$FieldDir", "FieldNew", "$Offsets", "0,0", "Convergence", "0", "StartFix",
                f.Origin.Latitude.ToString(Inv) + "," + f.Origin.Longitude.ToString(Inv)) + Nl);

            var b = new StringBuilder("$Boundary" + Nl);
            Ring(b, outer);
            foreach (var hole in inner) Ring(b, hole);
            File.WriteAllText(Path.Combine(dir, "Boundary.txt"), b.ToString());

            var t = new StringBuilder("$TrackLines" + Nl);
            foreach (var (name, pts) in tracks)
            {
                var a = pts[0]; var z = pts[^1];
                double heading = Heading(z.E - a.E, z.N - a.N);
                bool curve = pts.Count > 2;
                t.Append(name).Append(Nl).Append(heading.ToString(Inv)).Append(Nl)
                    .Append(F3(a.E)).Append(',').Append(F3(a.N)).Append(Nl)
                    .Append(F3(z.E)).Append(',').Append(F3(z.N)).Append(Nl)
                    .Append('0').Append(Nl).Append(curve ? "4" : "2").Append(Nl).Append("True").Append(Nl);
                if (!curve) { t.Append('0').Append(Nl); continue; }
                t.Append(pts.Count.ToString(Inv)).Append(Nl);
                for (int i = 0; i < pts.Count; i++)
                {
                    var p0 = pts[Math.Max(0, i - 1)]; var p1 = pts[Math.Min(pts.Count - 1, i + 1)];
                    t.Append(F3(pts[i].E)).Append(',').Append(F3(pts[i].N)).Append(',').Append(F5(Heading(p1.E - p0.E, p1.N - p0.N))).Append(Nl);
                }
            }
            File.WriteAllText(Path.Combine(dir, "TrackLines.txt"), t.ToString());

            // The files AgOpenGPS makes for a new field, empty.
            File.WriteAllText(Path.Combine(dir, "Sections.txt"), "");
            File.WriteAllText(Path.Combine(dir, "Contour.txt"), "$Contour" + Nl);
            File.WriteAllText(Path.Combine(dir, "Flags.txt"), "$Flags" + Nl + "0" + Nl);
            File.WriteAllText(Path.Combine(dir, "Headland.txt"), "$Headland" + Nl);
            File.WriteAllText(Path.Combine(dir, "Tram.txt"), "$Tram" + Nl + "0" + Nl + "0" + Nl);
            File.WriteAllText(Path.Combine(dir, "RecPath.txt"), "$RecPath" + Nl + "0" + Nl);

            // Read back with the app's importers, and held against the field it was made from.
            var field = new FieldPlaneFileService().LoadField(dir);
            Assert.That(field.Origin.Latitude, Is.EqualTo(f.Origin.Latitude).Within(1e-9), f.Name);
            Assert.That(field.Origin.Longitude, Is.EqualTo(f.Origin.Longitude).Within(1e-9), f.Name);
            var bnd = new BoundaryFileService().LoadBoundary(dir);
            Assert.That(bnd.OuterBoundary, Is.Not.Null, f.Name);
            Assert.That(bnd.InnerBoundaries.Count, Is.EqualTo(inner.Count), f.Name);
            var rings = new List<(List<(double E, double N)> Was, List<(double E, double N)> Read)>
                { (outer, bnd.OuterBoundary!.Points.Select(p => (p.Easting, p.Northing)).ToList()) };
            for (int i = 0; i < inner.Count; i++) rings.Add((inner[i], bnd.InnerBoundaries[i].Points.Select(p => (p.Easting, p.Northing)).ToList()));
            double worst = 0, gap = 0;
            foreach (var (was, read) in rings)
            {
                Assert.That(Math.Abs(Area(read)), Is.EqualTo(Math.Abs(Area(was))).Within(Math.Abs(Area(was)) * 1e-4 + 0.5), f.Name + ": area");
                foreach (var p in read) worst = Math.Max(worst, ToRing(was, p));     // every point written lies on the boundary
                foreach (var p in was) worst = Math.Max(worst, ToRing(read, p));     // and every corner of it is there
                for (int i = 0; i < read.Count; i++) { var q = read[(i + 1) % read.Count]; gap = Math.Max(gap, Math.Sqrt(Math.Pow(q.E - read[i].E, 2) + Math.Pow(q.N - read[i].N, 2))); }
            }
            Assert.That(worst, Is.LessThan(0.005), f.Name + ": a boundary point off the boundary");
            Assert.That(gap, Is.LessThan(2.01), f.Name + ": boundary points further apart than 2 m");
            var read2 = AgOpenWeb.Services.TrackFilesService.Load(dir);
            Assert.That(read2.Count, Is.EqualTo(tracks.Count), f.Name);
            for (int i = 0; i < tracks.Count; i++)
            {
                var was = tracks[i].Points; var got = read2[i].Points;
                Assert.That(got.Count, Is.EqualTo(was.Count), f.Name + ": " + tracks[i].Name);
                for (int j = 0; j < was.Count; j++)
                {
                    Assert.That(got[j].Easting, Is.EqualTo(was[j].E).Within(0.001), f.Name + ": " + tracks[i].Name);
                    Assert.That(got[j].Northing, Is.EqualTo(was[j].N).Within(0.001), f.Name + ": " + tracks[i].Name);
                }
            }

            double w = outer.Max(p => p.E) - outer.Min(p => p.E), h = outer.Max(p => p.N) - outer.Min(p => p.N);
            report.Append(Inv, $"Spike {f.Name}\n  origin {f.Origin.Latitude:F7}, {f.Origin.Longitude:F7}; {Math.Abs(Area(outer)) / 10000:F1} ha, {w:F0} m east-west by {h:F0} m north-south; {rings[0].Read.Count} boundary points; obstacles {inner.Count}\n");
            foreach (var (name, pts) in tracks)
                report.Append(Inv, $"  track \"{name}\": {(pts.Count > 2 ? $"curve, {pts.Count} points" : $"AB line, heading {Heading(pts[^1].E - pts[0].E, pts[^1].N - pts[0].N) * 180 / Math.PI:F1} deg")}, A at {pts[0].E:F1} E {pts[0].N:F1} N\n");
            written++;
        }
        File.AppendAllText(Path.Combine(outDir, "fields.txt"), report.ToString());
        TestContext.Progress.WriteLine(report.ToString());
        Assert.That(written, Is.GreaterThan(0), "no field matched SPIKE_AOG_FIELDS");
    }

    /// <summary>A boundary as AgOpenGPS stores it: not driven through, its points no more than 2 m apart, each with
    /// the heading along the boundary there (from the point before to the point after), as AgOpenGPS works it out
    /// for a boundary it makes; a loaded one is taken as it is.</summary>
    private static void Ring(StringBuilder b, List<(double E, double N)> ring)
    {
        var pts = new List<(double E, double N)>();
        for (int i = 0; i < ring.Count; i++)
        {
            var p = ring[i]; var q = ring[(i + 1) % ring.Count];
            double d = Math.Sqrt((q.E - p.E) * (q.E - p.E) + (q.N - p.N) * (q.N - p.N));
            if (d < 0.01) continue;
            int n = Math.Max(1, (int)Math.Ceiling(d / 2.0));
            for (int j = 0; j < n; j++) pts.Add((p.E + (q.E - p.E) * j / n, p.N + (q.N - p.N) * j / n));
        }
        b.Append("False").Append(Nl).Append(pts.Count.ToString(Inv)).Append(Nl);
        for (int i = 0; i < pts.Count; i++)
        {
            var p0 = pts[(i + pts.Count - 1) % pts.Count]; var p1 = pts[(i + 1) % pts.Count];
            b.Append(F3(pts[i].E)).Append(',').Append(F3(pts[i].N)).Append(',').Append(F5(Heading(p1.E - p0.E, p1.N - p0.N))).Append(Nl);
        }
    }

    /// <summary>Radians from north, clockwise, 0 to 2 pi.</summary>
    private static double Heading(double dE, double dN) { double h = Math.Atan2(dE, dN); return h < 0 ? h + 2 * Math.PI : h; }
    private static string F3(double v) => Math.Round(v, 3).ToString(Inv);
    private static string F5(double v) => Math.Round(v, 5).ToString(Inv);

    private static double Area(List<(double E, double N)> r)
    {
        double a = 0;
        for (int i = 0; i < r.Count; i++) { var p = r[i]; var q = r[(i + 1) % r.Count]; a += p.E * q.N - q.E * p.N; }
        return a / 2;
    }

    private static double ToRing(List<(double E, double N)> r, (double E, double N) p)
    {
        double best = double.MaxValue;
        for (int i = 0; i < r.Count; i++)
        {
            var a = r[i]; var b = r[(i + 1) % r.Count];
            double dx = b.E - a.E, dy = b.N - a.N, l2 = dx * dx + dy * dy;
            double t = l2 < 1e-12 ? 0 : Math.Clamp(((p.E - a.E) * dx + (p.N - a.N) * dy) / l2, 0, 1);
            best = Math.Min(best, Math.Sqrt(Math.Pow(a.E + t * dx - p.E, 2) + Math.Pow(a.N + t * dy - p.N, 2)));
        }
        return best;
    }
}
