// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.IO;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.GeoJson;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The letters A and B of a line made on the map or driven are where the operator put them, however far the line was run on
/// past the fence (#1292: they stood at the run-on's ends, up to 180 m from the taps), and still are once the field is closed
/// and opened again. As AgOpenGPS, which draws them at <c>ptA</c> and <c>ptB</c>.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class LettersWherePlacedTests
{
    // A 100 m by 200 m field, the corners given as they are driven, a point every 10 m.
    private static readonly List<BoundaryPoint> Fence =
    [
        .. Enumerable.Range(0, 20).Select(i => new BoundaryPoint(0, i * 10, 0)),
        .. Enumerable.Range(0, 10).Select(i => new BoundaryPoint(i * 10, 200, 0)),
        .. Enumerable.Range(0, 20).Select(i => new BoundaryPoint(100, 200 - i * 10, 0)),
        .. Enumerable.Range(0, 10).Select(i => new BoundaryPoint(100 - i * 10, 0, 0)),
    ];

    private MainViewModel _vm = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        ConfigurationStore.Instance.NumSections = 1;
        ConfigurationStore.Instance.Tool.SetSectionWidth(0, 600);
        _vm = new MainViewModelBuilder().Build();
        var bnd = new Boundary { OuterBoundary = new BoundaryPolygon { Points = Fence } };
        bnd.OuterBoundary.UpdateBounds();
        _vm.State.Field.CurrentBoundary = bnd;
    }

    private void Tap(double e, double n) => _vm.SetABPointCommand!.Execute(new Position { Easting = e, Northing = n });

    // Where the letters of the line in use are, now and once the field is saved and opened again.
    private void LettersAt(string how, double aE, double aN, double bE, double bN)
    {
        var line = _vm.SelectedTrack!;
        var opened = SavedAndOpened(line);
        foreach (var (track, when) in new[] { (line, ""), (opened, ", opened again") })
        {
            var letters = PlacedEnds.OnLine(track);
            Assert.That(letters, Is.Not.Null, how + when);
            Assert.That(GeometryMath.Distance(letters!.Value.A, new Vec2(aE, aN)), Is.LessThan(0.02), how + when + ": A where it was put");
            Assert.That(GeometryMath.Distance(letters.Value.B, new Vec2(bE, bN)), Is.LessThan(0.02), how + when + ": B where it was put");
        }
        Assert.That(opened.Points, Has.Count.EqualTo(line.Points.Count), how + ": the line itself as it was");
    }

    private static Track SavedAndOpened(Track line)
    {
        var dir = Directory.CreateTempSubdirectory("aow-letters-").FullName;
        try
        {
            GeoJsonFieldService.Save(new Field { Name = "F", DirectoryPath = dir, Origin = new Position { Latitude = 32.59, Longitude = -87.18 } }, [line]);
            return GeoJsonFieldService.Load(dir).tracks.Single();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void A_curve_drawn_along_the_fence()
    {
        _vm.StartDrawCurveModeCommand!.Execute(null);
        Tap(0, 50);
        Tap(50, 200);
        _vm.FinishDrawCurveCommand!.Execute(null);
        Assert.That(_vm.SelectedTrack!.Points[0].Northing, Is.LessThan(-15), "run on past the fence");
        LettersAt("two taps on the fence", 0, 50, 50, 200);
    }

    [Test]
    public void A_curve_drawn_across_the_field_and_one_of_two_points()
    {
        _vm.StartDrawCurveModeCommand!.Execute(null);
        Tap(30, 40);
        Tap(40, 100);
        Tap(30, 160);
        _vm.FinishDrawCurveCommand!.Execute(null);
        LettersAt("three taps inside", 30, 40, 30, 160);

        _vm.StartDrawCurveModeCommand!.Execute(null);
        Tap(30, 40);
        Tap(60, 150);
        _vm.FinishDrawCurveCommand!.Execute(null);
        LettersAt("two taps inside: a straight line", 30, 40, 60, 150);
    }

    [Test]
    public void The_boundary_curve_and_an_AB_line_drawn()
    {
        _vm.RemoteCreateBoundaryCurveSegment(0, 60, 60, 200);
        LettersAt("the boundary curve", 0, 60, 60, 200);

        _vm.StartDrawABModeCommand!.Execute(null);
        Tap(40, 60);
        Tap(50, 120);
        LettersAt("an AB line drawn", 40, 60, 50, 120);
    }

    [Test]
    public void Swapped_made_longer_and_edited()
    {
        _vm.RemoteCreateBoundaryCurveSegment(0, 60, 60, 200);
        _vm.SwapABPointsCommand!.Execute(null);
        LettersAt("A and B swapped", 60, 200, 0, 60);
        _vm.ExtendTrackACommand!.Execute(null);
        LettersAt("longer at A", 60, 200, 0, 60);
        _vm.ShrinkTrackBCommand!.Execute(null);
        LettersAt("shorter at B", 60, 200, 0, 60);

        var points = _vm.SelectedTrack!.Points.Select(p => (p.Easting, p.Northing)).ToList();
        points[^1] = (points[^1].Easting + 5, points[^1].Northing);
        _vm.RemoteSaveTrackEdit(_vm.SavedTracks.IndexOf(_vm.SelectedTrack!), points);
        LettersAt("the end at B dragged", 60, 200, points[^1].Easting, points[^1].Northing);
    }
}
