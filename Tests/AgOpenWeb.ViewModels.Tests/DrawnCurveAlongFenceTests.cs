// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// A curve drawn on the map with two taps on the fence follows it between them and runs on straight
/// past both ends, the way the fence goes there. The map snaps a tap to a corner of the fence and
/// sends it to the millimetre: the hair left between the two was the line's first or last piece, and
/// the line ran on past that end the way the hair pointed, up to 180 m across the field.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class DrawnCurveAlongFenceTests
{
    // A small field with a rounded outline, a corner every few metres, as one driven round.
    private static readonly List<(double E, double N)> Fence = Enumerable.Range(0, 90)
        .Select(i => 2 * Math.PI * i / 90)
        .Select(a => (a, r: 90 + 25 * Math.Cos(2 * a) + 12 * Math.Sin(3 * a)))
        .Select(q => (q.r * Math.Sin(q.a), q.r * Math.Cos(q.a)))
        .ToList();

    private MainViewModel _vm = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        ConfigurationStore.Instance.NumSections = 1;
        ConfigurationStore.Instance.Tool.SetSectionWidth(0, 600);
        _vm = new MainViewModelBuilder().Build();
        var bnd = new Boundary
        {
            OuterBoundary = new BoundaryPolygon { Points = Fence.Select(p => new BoundaryPoint(p.E, p.N, 0)).ToList() }
        };
        bnd.OuterBoundary.UpdateBounds();
        _vm.State.Field.CurrentBoundary = bnd;
    }

    private List<Vec3> Draw(params int[] corners)
    {
        _vm.StartDrawCurveModeCommand!.Execute(null);
        foreach (int c in corners)
            _vm.SetABPointCommand!.Execute(new Position { Easting = Math.Round(Fence[c].E, 3), Northing = Math.Round(Fence[c].N, 3) });
        _vm.FinishDrawCurveCommand!.Execute(null);
        return _vm.SelectedTrack!.Points;
    }

    private static double Deg(double de, double dn) => Math.Atan2(de, dn) * 180 / Math.PI;

    [Test]
    public void Both_ends_run_on_the_way_the_fence_goes()
    {
        Assert.Multiple(() =>
        {
            for (int a = 0; a < Fence.Count; a += 3)
            {
                int b = (a + 20) % Fence.Count;
                var (a0, a1) = (Fence[a], Fence[(a + 1) % Fence.Count]);
                var (b0, b1) = (Fence[(b + Fence.Count - 1) % Fence.Count], Fence[b]);
                var line = Draw(a, b);
                Assert.That(Math.Abs(Math.IEEERemainder(Deg(line[1].Easting - line[0].Easting, line[1].Northing - line[0].Northing)
                    - Deg(a1.E - a0.E, a1.N - a0.N), 360)), Is.LessThan(1), $"the end at A, corner {a}");
                Assert.That(Math.Abs(Math.IEEERemainder(Deg(line[^1].Easting - line[^2].Easting, line[^1].Northing - line[^2].Northing)
                    - Deg(b1.E - b0.E, b1.N - b0.N), 360)), Is.LessThan(1), $"the end at B, corner {b}");
            }
        });
    }
}
