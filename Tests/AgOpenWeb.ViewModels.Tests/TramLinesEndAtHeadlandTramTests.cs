// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Models.Tram;
using AgOpenWeb.Services;
using AgOpenWeb.Services.GeoJson;
using AgOpenWeb.Services.Tram;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The field's tram lines end at the headland tram line (#1262): the sprayer drives a tram line to
/// the headland tram and turns onto it. They ran on across the headland lane to the fence, whatever
/// order the systems were listed in (Tobi's field: the track's system first, the boundary's second).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class TramLinesEndAtHeadlandTramTests
{
    private string _dir = null!;
    private MainViewModel _vm = null!;
    private TramLineService _tram = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.Vehicle.TrackWidth = 1.8;
        _dir = Path.Combine(Path.GetTempPath(), "aow-tramend-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        var field = new Field { Name = "F", DirectoryPath = _dir, Origin = new Position { Latitude = 52, Longitude = 5 } };
        GeoJsonFieldService.Save(field, tracks: null);
        _tram = new TramLineService(new TramLineOffsetService(), NullLogger<TramLineService>.Instance, config);
        _vm = new MainViewModelBuilder { FieldService = new FieldService(), TramLineService = _tram }.Build();
        _vm.ActiveField = field;
        _vm.IsFieldOpen = true;
        // 200 m east-west, 100 m north-south; the line runs north-south.
        var bnd = new Boundary
        {
            OuterBoundary = new BoundaryPolygon
            {
                Points = new() { new(-100, -50, 0), new(100, -50, 0), new(100, 50, 0), new(-100, 50, 0) },
            },
        };
        bnd.OuterBoundary.UpdateBounds();
        _vm.State.Field.CurrentBoundary = bnd;
        _vm.SavedTracks.Add(new Track
        {
            Name = "AB1", Type = TrackType.ABLine, IsVisible = true,
            Points = new() { new Vec3(0, -100, 0), new Vec3(0, 100, 0) },
        });
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_dir, true); } catch { }
        ConfigurationStore.SetInstance(new ConfigurationStore());
    }

    [TestCase(true)]
    [TestCase(false)]
    public void The_tram_lines_end_at_the_headland_tram_line(bool trackSystemFirst)
    {
        var track = new TramSystem { Name = "Tram 1 (AB1)", ReferenceTrackName = "AB1", ReferenceBoundaryIndex = -1, TramWidth = 15, Mode = TramSystemMode.TrackLine, Offset = 7.5 };
        var headland = new TramSystem { Name = "Tram 2 (Boundary)", ReferenceBoundaryIndex = 0, TramWidth = 15, Mode = TramSystemMode.Edge, PassCount = 1 };
        if (trackSystemFirst) { _vm.TramSystems.Add(track); _vm.TramSystems.Add(headland); }
        else { _vm.TramSystems.Add(headland); _vm.TramSystems.Add(track); }
        _vm.RemoteSetTramField(0, "width", "15"); // rebuilds the lines

        // The headland tram's inner wheel track: 7.5 m to the lane's centre, + 0.9 m half the wheel track.
        double edge = 7.5 + 0.9;
        var lines = _tram.ParallelTramLines;
        Assert.That(lines, Is.Not.Empty, "the field has tram lines");
        Assert.That(_tram.InnerBoundaryTrack, Is.Not.Empty, "and a headland tram line");
        double northmost = lines.SelectMany(l => l).Max(p => p.Northing);
        double southmost = lines.SelectMany(l => l).Min(p => p.Northing);
        Assert.Multiple(() =>
        {
            Assert.That(northmost, Is.EqualTo(50 - edge).Within(0.1), "the lines end at the headland tram line, not the fence (50 m)");
            Assert.That(southmost, Is.EqualTo(-50 + edge).Within(0.1));
        });
    }
}
