// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Sections;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Section;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// A U-turn whose tool swings over the boundary: where the sections stop painting. From a
/// tester's bug report (2026-11-29, "jagged section control"): field ImportedTest1, a 16 m tool
/// in 16 sections of 1 m, rear fixed 1.8 m behind the pivot, look-ahead 0, "Off outside
/// boundary" off, no headland; the planned turn from that report (turn_path.json) driven at
/// the simulator's 2.1 m/s on the 100 Hz control tick, against that field's south boundary.
/// The map showed teeth over the line and notches short of it.
/// <para>That is how section control works, as AgOpenGPS: a 1 m section is on or off, and in the
/// turn the tool crosses the line at an angle, so the edge is a staircase up to a section wide.
/// With "Off outside boundary" off a section paints until it is wholly out (teeth over the line);
/// with it on it shuts when either end leaves (notches inside). This test holds the edge where it
/// is (2026-11-29): it fails if the turn paints more over the line or leaves more short of it.
/// Measured then: off 6.54 m² over, 3.14 m² short; on 0 over, 5.90 m² short (24 Sep to 8 Nov,
/// off painted 27.65 m² over).</para>
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class SectionCutAtBoundaryInTurnTests
{
    // The pivot's path, "easting,northing,heading(rad)", from the report's turn_path.json.
    private const string TurnPath =
        "-27.290,-18.879,3.3604 -27.399,-19.367,3.3604 -27.453,-19.611,3.3604 -27.561,-20.099,3.3604 " +
        "-27.670,-20.587,3.3604 -27.779,-21.075,3.3604 -27.887,-21.563,3.3604 -27.996,-22.051,3.3604 " +
        "-28.104,-22.539,3.3604 -28.213,-23.028,3.3604 -28.321,-23.516,3.3604 -28.430,-24.004,3.3604 " +
        "-28.538,-24.492,3.3604 -28.647,-24.980,3.3604 -28.755,-25.468,3.3604 -28.864,-25.956,3.3604 " +
        "-28.972,-26.444,3.3604 -29.081,-26.932,3.3604 -29.189,-27.420,3.3604 -29.298,-27.908,3.3604 " +
        "-29.406,-28.396,3.3604 -29.515,-28.885,3.3604 -29.623,-29.373,3.3604 -29.732,-29.861,3.3604 " +
        "-29.840,-30.349,3.3604 -29.949,-30.837,3.3604 -30.057,-31.325,3.3604 -30.166,-31.813,3.3604 " +
        "-30.274,-32.301,3.3604 -30.383,-32.789,3.3604 -30.491,-33.277,3.3604 -30.600,-33.765,3.3604 " +
        "-30.709,-34.253,3.3604 -30.832,-34.807,3.3708 -30.971,-35.405,3.4088 -31.145,-36.041,3.4418 " +
        "-31.354,-36.715,3.5043 -31.620,-37.415,3.5599 -31.942,-38.141,3.6629 -32.327,-38.811,3.7531 " +
        "-32.771,-39.445,3.8512 -33.273,-40.029,3.9494 -33.833,-40.564,4.0476 -34.439,-41.039,4.1458 " +
        "-35.092,-41.455,4.2439 -35.780,-41.803,4.3421 -36.501,-42.083,4.4403 -37.243,-42.290,4.5385 " +
        "-38.006,-42.424,4.6366 -38.774,-42.482,4.7348 -39.548,-42.465,4.8330 -40.312,-42.372,4.9312 " +
        "-41.068,-42.204,5.0293 -41.800,-41.964,5.1275 -42.508,-41.652,5.2257 -43.180,-41.274,5.3239 " +
        "-43.813,-40.829,5.4220 -44.398,-40.327,5.5202 -44.933,-39.768,5.6184 -45.408,-39.161,5.7166 " +
        "-45.823,-38.508,5.8147 -46.171,-37.821,5.9129 -46.451,-37.099,6.0111 -46.658,-36.357,6.1093 " +
        "-46.792,-35.595,6.1995 -46.857,-34.825,0.0192 -46.842,-34.031,0.0748 -46.786,-33.284,0.1374 " +
        "-46.689,-32.585,0.1704 -46.577,-31.935,0.2083 -46.450,-31.334,0.2188 -46.327,-30.781,0.2188 " +
        "-46.219,-30.293,0.2188 -46.110,-29.805,0.2188 -46.002,-29.317,0.2188 -45.893,-28.829,0.2188 " +
        "-45.785,-28.340,0.2188 -45.676,-27.852,0.2188 -45.568,-27.364,0.2188 -45.459,-26.876,0.2188 " +
        "-45.350,-26.388,0.2188 -45.242,-25.900,0.2188 -45.133,-25.412,0.2188 -45.025,-24.924,0.2188 " +
        "-44.916,-24.436,0.2188 -44.808,-23.948,0.2188 -44.699,-23.460,0.2188 -44.591,-22.972,0.2188 " +
        "-44.482,-22.483,0.2188 -44.374,-21.995,0.2188 -44.265,-21.507,0.2188 -44.157,-21.019,0.2188 " +
        "-44.048,-20.531,0.2188 -43.940,-20.043,0.2188 -43.831,-19.555,0.2188 -43.723,-19.067,0.2188 " +
        "-43.614,-18.579,0.2188 -43.506,-18.091,0.2188 -43.397,-17.603,0.2188 -43.289,-17.115,0.2188 " +
        "-43.180,-16.626,0.2188 -43.017,-15.894,0.2188 -42.909,-15.406,0.2188 " +
        "";

    // The field's south boundary near the turn (plane metres), then far to the north.
    private static readonly (double E, double N)[] Fence =
    {
        (-104.0, -44.13), (-55.41, -44.43), (-6.83, -44.74), (41.75, -45.05),
        (41.75, 200.0), (-104.0, 200.0),
    };

    private const double HitchLength = 1.8;
    private const double Speed = 2.1; // m/s
    private const double TickHz = 100.0;

    private static List<(double E, double N, double H)> PivotPath()
    {
        var pts = new List<(double, double, double)>();
        foreach (var tok in TurnPath.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = tok.Split(',');
            pts.Add((double.Parse(p[0], CultureInfo.InvariantCulture), double.Parse(p[1], CultureInfo.InvariantCulture),
                double.Parse(p[2], CultureInfo.InvariantCulture)));
        }
        return pts;
    }

    /// <summary>The tool's centre and heading every control tick along the path.</summary>
    private static IEnumerable<(Vec3 Tool, double Heading)> ToolPoses()
    {
        var path = PivotPath();
        double step = Speed / TickHz;
        for (int i = 0; i + 1 < path.Count; i++)
        {
            var (e0, n0, h0) = path[i];
            var (e1, n1, h1) = path[i + 1];
            double len = Math.Sqrt((e1 - e0) * (e1 - e0) + (n1 - n0) * (n1 - n0));
            double dh = h1 - h0;
            while (dh > Math.PI) dh -= 2 * Math.PI;
            while (dh < -Math.PI) dh += 2 * Math.PI;
            int n = Math.Max(1, (int)Math.Round(len / step));
            for (int k = 0; k < n; k++)
            {
                double t = (double)k / n;
                double e = e0 + (e1 - e0) * t, nn = n0 + (n1 - n0) * t, h = h0 + dh * t;
                // Rear fixed: the tool's working point is the hitch length behind the pivot.
                yield return (new Vec3(e - Math.Sin(h) * HitchLength, nn - Math.Cos(h) * HitchLength, h), h);
            }
        }
    }

    private static ConfigurationStore Config(bool offWhenOut)
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.NumSections = 16;
        for (int i = 0; i < 16; i++) config.Tool.SetSectionWidth(i, 100);
        config.Tool.Offset = 0;
        config.Tool.LookAheadOnSetting = 0;
        config.Tool.LookAheadOffSetting = 0;
        config.Tool.TurnOffDelay = 0;
        config.Tool.IsSectionOffWhenOut = offWhenOut;
        return config;
    }

    private static BoundaryPolygon FencePolygon()
    {
        var fence = new BoundaryPolygon();
        foreach (var (e, n) in Fence) fence.Points.Add(new BoundaryPoint(e, n, 0));
        fence.UpdateBounds();
        return fence;
    }

    /// <summary>Drives the turn with Auto sections; returns the map and the area every section
    /// on would have painted.</summary>
    private static (CoverageMapService Painted, CoverageMapService Swept) Drive(bool offWhenOut)
    {
        var config = Config(offWhenOut);
        var painted = new CoverageMapService(config);
        var swept = new CoverageMapService(config);
        painted.SetFieldBounds(-120, 60, -80, 220);
        swept.SetFieldBounds(-120, 60, -80, 220);

        var service = new SectionControlService(Substitute.For<IToolPositionService>(), painted, config) { TickHz = TickHz };
        service.SetFieldContext(new SectionFieldContext(new Boundary { OuterBoundary = FencePolygon() }, null, true, false));
        service.SetAllAuto();
        service.MasterState = SectionMasterState.Auto;

        // The same tool with every section on and no boundary: the ground the tool went over.
        var all = new SectionControlService(Substitute.For<IToolPositionService>(), swept, config) { TickHz = TickHz };
        all.SetFieldContext(new SectionFieldContext(null, null, false, false));
        for (int i = 0; i < 16; i++) all.SetSectionState(i, AgOpenWeb.Services.Interfaces.SectionButtonState.On);

        foreach (var (tool, h) in ToolPoses())
        {
            service.Update(tool, tool.Heading, h, Speed);
            all.Update(tool, tool.Heading, h, Speed);
        }
        return (painted, swept);
    }

    /// <summary>Signed distance from the fence's south edge, positive inside the field.</summary>
    private static double Inside(double e, double n)
    {
        for (int i = 0; i < 3; i++)
        {
            var (e0, n0) = Fence[i];
            var (e1, n1) = Fence[i + 1];
            if (e < e0 || e > e1) continue;
            return n - (n0 + (n1 - n0) * (e - e0) / (e1 - e0));
        }
        return double.NaN;
    }

    /// <summary>Over: painted more than <paramref name="tol"/> outside the line. Short: gone over,
    /// more than <paramref name="tol"/> inside the line and not painted. In m², cells of 0.1 m
    /// within 3 m of the line.</summary>
    private static (double Over, double Short) Measure(CoverageMapService painted, CoverageMapService swept, double tol)
    {
        int over = 0, shortCells = 0;
        for (double e = -60; e <= -5; e += 0.1)
            for (double n = -48; n <= -41; n += 0.1)
            {
                double d = Inside(e, n);
                if (double.IsNaN(d) || Math.Abs(d) > 3) continue;
                bool p = painted.IsPointCovered(e, n);
                if (p && d < -tol) over++;
                if (!p && d > tol && swept.IsPointCovered(e, n)) shortCells++;
            }
        return (over * 0.01, shortCells * 0.01);
    }

    [TestCase(false, 7.0, 3.5, TestName = "Turn over the boundary: Off outside boundary off")]
    [TestCase(true, 0.1, 6.5, TestName = "Turn over the boundary: Off outside boundary on")]
    public void The_edge_at_the_boundary_is_no_worse(bool offWhenOut, double maxOver, double maxShort)
    {
        var (painted, swept) = Drive(offWhenOut);
        var (over, shortOf) = Measure(painted, swept, 0.15);
        TestContext.Out.WriteLine($"offWhenOut={offWhenOut}: painted outside {over:F2} m², short of the line {shortOf:F2} m²");
        Assert.Multiple(() =>
        {
            Assert.That(over, Is.LessThanOrEqualTo(maxOver), "painted over the boundary");
            Assert.That(shortOf, Is.LessThanOrEqualTo(maxShort), "left unpainted inside the boundary");
        });
    }
}
