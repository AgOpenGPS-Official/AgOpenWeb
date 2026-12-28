// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services;
using AgOpenWeb.Services.GeoJson;
using AgOpenWeb.Services.Threading;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The field files written while driving are written off the host loop (#1245). On an SD card a write
/// can take seconds while the card erases; written on the loop, it stopped the page's frames (past
/// 2.5 s the page dropped its link) and held its commands, AutoSteer off included. Here the active
/// track's file is a named pipe, so its write lasts until the test reads it: the loop must go on.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore.Instance
public class FieldWritesOffHostLoopTests
{
    private string _dir = null!;

    [SetUp]
    public void SetUp()
    {
        if (OperatingSystem.IsWindows()) Assert.Ignore("named pipes in the file system (mkfifo) are Unix only");
        _dir = Path.Combine(Path.GetTempPath(), "aow-writes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        GeoJsonFieldService.Save(new Field { Name = "F", DirectoryPath = _dir, Origin = new Position { Latitude = 52, Longitude = 5 } }, tracks: null);
    }

    [TearDown]
    public void TearDown() { try { Directory.Delete(_dir, true); } catch { } }

    [Test]
    public async Task The_host_loop_runs_while_the_active_track_is_saved()
    {
        string file = Path.Combine(_dir, "ActiveTrack.txt");
        using (var made = Process.Start(new ProcessStartInfo("mkfifo") { ArgumentList = { file } })!) made.WaitForExit();

        using var loop = new HostLoopDispatcher();
        var fields = new FieldService();
        var b = new MainViewModelBuilder { FieldService = fields, Dispatcher = loop };
        MainViewModel vm = null!;
        await loop.InvokeAsync(() =>
        {
            vm = b.Build();
            var field = new Field { Name = "F", DirectoryPath = _dir };
            vm.ActiveField = field;
            fields.SetActiveField(field);
            vm.IsFieldOpen = true;
            vm.SavedTracks.Add(new Track
            {
                Name = "AB 1", Type = TrackType.ABLine, IsVisible = true,
                Points = new() { new Vec3(0, 0, 0), new Vec3(0, 100, 0) },
            });
        });

        // Auto-track switching line while driving does this: the file is written, and the pipe
        // holds the write until someone reads it.
        loop.Post(() => vm.SelectTrackAt(0));
        bool loopRan = loop.InvokeAsync(() => { }).Wait(TimeSpan.FromSeconds(2));

        string written;
        using (var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read)))
            written = await reader.ReadToEndAsync(); // the write ends here, whatever the result above

        Assert.Multiple(() =>
        {
            Assert.That(loopRan, Is.True, "the host loop waited for the active track's file to be written");
            Assert.That(written.Trim(), Is.EqualTo("AB 1"), "and the file still says which track");
        });
    }

    // The saves that follow something the operator does, made while driving: a flag dropped, a track
    // saved (a nudge kept, a line added), the headland line. Each rewrites field.geojson; its scratch
    // file is the pipe here, so the write lasts until the test reads it.
    [TestCase("flag")]
    [TestCase("tracks")]
    [TestCase("headland")]
    public async Task The_host_loop_runs_while_field_geojson_is_saved(string what)
    {
        string scratch = Path.Combine(_dir, "field.geojson.tmp");
        using (var made = Process.Start(new ProcessStartInfo("mkfifo") { ArgumentList = { scratch } })!) made.WaitForExit();

        using var loop = new HostLoopDispatcher();
        var fields = new FieldService();
        var b = new MainViewModelBuilder { FieldService = fields, Dispatcher = loop };
        MainViewModel vm = null!;
        await loop.InvokeAsync(() =>
        {
            vm = b.Build();
            var field = new Field { Name = "F", DirectoryPath = _dir };
            vm.ActiveField = field;
            fields.SetActiveField(field);
            vm.IsFieldOpen = true;
            vm.SavedTracks.Add(new Track
            {
                Name = "AB 1", Type = TrackType.ABLine, IsVisible = true,
                Points = new() { new Vec3(0, 0, 0), new Vec3(0, 100, 0) },
            });
        });

        loop.Post(() =>
        {
            if (what == "flag") vm.PlaceFlagAtWorldPosition(10, 20);
            else if (what == "tracks") vm.SaveTracksToFile();
            else typeof(MainViewModel).GetMethod("SaveHeadlandToFile", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(vm, new object?[] { new List<Vec3> { new(0, 0, 0), new(0, 50, 0) } });
        });
        bool loopRan = loop.InvokeAsync(() => { }).Wait(TimeSpan.FromSeconds(2));

        string written;
        using (var reader = new StreamReader(new FileStream(scratch, FileMode.Open, FileAccess.Read)))
            written = await reader.ReadToEndAsync(); // the write ends here, whatever the result above

        Assert.Multiple(() =>
        {
            Assert.That(loopRan, Is.True, $"the host loop waited for field.geojson to be written ({what})");
            Assert.That(written, Does.Contain(what == "flag" ? "\"flag\"" : what == "tracks" ? "AB 1" : "headland-line"),
                "and the file has what was saved");
        });
    }
}
