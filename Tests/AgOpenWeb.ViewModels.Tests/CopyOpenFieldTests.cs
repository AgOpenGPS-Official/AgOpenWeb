// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services;
using AgOpenWeb.Services.GeoJson;
using NSubstitute;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>A field made from the field that is open has the lines as they are on the screen, not as they were at the last save (#1330).</summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class CopyOpenFieldTests
{
    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        _root = Path.Combine(Path.GetTempPath(), "aow-copyopen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_root, true); } catch { }
        ConfigurationStore.SetInstance(new ConfigurationStore());
    }

    [Test]
    public async Task A_nudge_made_since_the_last_save_is_in_the_copy()
    {
        var (vm, _) = await OpenField();
        vm.SavedTracks.Single(t => t.Name == "AB").NudgeDistance = 0.37;

        vm.RemoteCreateFromExisting("F", "Copy", copyFlags: false, copyMapping: false, copyHeadland: false, copyLines: true);
        for (int i = 0; i < 500 && !(vm.IsFieldOpen && vm.CurrentFieldName == "Copy"); i++) await Task.Delay(20);

        Assert.That(GeoJsonFieldService.LoadTracks(Path.Combine(_root, "Copy")).Single(t => t.Name == "AB").NudgeDistance,
            Is.EqualTo(0.37).Within(1e-6));
    }

    [Test]
    public async Task Ground_painted_since_the_last_save_is_in_the_copy_made_with_Mapping()
    {
        // The painted area is saved every 30 s: copied from the files as they were, the copy lacked the last of it.
        var (vm, b) = await OpenField();
        b.CoverageMapService.PatchCount.Returns(3);
        b.CoverageMapService.When(c => c.SaveToFile(Arg.Any<string>(), Arg.Any<string>())).Do(call =>
        {
            string job = Path.Combine(call.ArgAt<string>(0), "jobs", call.ArgAt<string>(1));
            Directory.CreateDirectory(job);
            File.WriteAllText(Path.Combine(job, "tile"), "painted");
        });

        vm.RemoteCreateFromExisting("F", "Copy", copyFlags: false, copyMapping: true, copyHeadland: false, copyLines: true);

        string tile = Path.Combine(_root, "Copy", "jobs", Services.Fields.JobJsonService.UnsavedTaskName, "tile");
        for (int i = 0; i < 200 && !File.Exists(tile); i++) await Task.Delay(20); // (the open field is asked about next: its ground has no job)
        Assert.That(File.Exists(tile));
    }

    [Test]
    public async Task While_the_painted_ground_is_saved_for_the_copy_a_second_press_is_refused_and_changes_nothing()
    {
        var (vm, b) = await OpenField();
        using var disk = new ManualResetEventSlim();
        b.CoverageMapService.PatchCount.Returns(3);
        b.CoverageMapService.When(c => c.SaveToFile(Arg.Any<string>(), Arg.Any<string>())).Do(_ => disk.Wait(5000));

        vm.RemoteCreateFromExisting("F", "Copy", copyFlags: false, copyMapping: true, copyHeadland: false, copyLines: true);
        vm.RemoteCreateFromExisting("F", "Copy", copyFlags: false, copyMapping: true, copyHeadland: false, copyLines: false);
        Assert.That(vm.StatusMessage, Does.Contain("Wait until the field is saved"));

        disk.Set();
        string copy = Path.Combine(_root, "Copy");
        for (int i = 0; i < 500 && (!File.Exists(Path.Combine(copy, "field.geojson")) || GeoJsonFieldService.LoadTracks(copy).Count == 0); i++) await Task.Delay(20); // (its lines are written last)
        Assert.That(GeoJsonFieldService.LoadTracks(copy).Select(t => t.Name), Is.EqualTo(new[] { "AB" }), "made as first asked, with its lines");
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task The_field_closed_while_its_painted_ground_is_saved_is_not_copied(bool reopened)
    {
        var (vm, b) = await OpenField();
        using var copys = new ManualResetEventSlim();
        using var closes = new ManualResetEventSlim();
        int saves = 0;
        b.CoverageMapService.PatchCount.Returns(3);
        b.CoverageMapService.When(c => c.SaveToFile(Arg.Any<string>(), Arg.Any<string>())).Do(_ => (Interlocked.Increment(ref saves) == 1 ? copys : closes).Wait(10_000));
        var told = new List<string>();
        vm.FailureReported += told.Add;

        vm.RemoteCreateFromExisting("F", "Copy", copyFlags: false, copyMapping: true, copyHeadland: false, copyLines: true);
        for (int i = 0; i < 200 && Volatile.Read(ref saves) < 1; i++) await Task.Delay(20);
        var closing = vm.CloseFieldAsync();
        if (reopened)
        {
            closes.Set();
            await closing;
            b.CoverageMapService.PatchCount.Returns(0);
            await vm.OpenFieldAsync(Path.Combine(_root, "F"), "F");
        }
        else for (int i = 0; i < 200 && Volatile.Read(ref saves) < 2; i++) await Task.Delay(20); // its own save under way, the field still the active one
        copys.Set();
        for (int i = 0; i < 200 && told.Count == 0; i++) await Task.Delay(20);

        Assert.That(told, Has.Some.Contains("not copied"));
        Assert.That(Directory.Exists(Path.Combine(_root, "Copy")), Is.False);
        Assert.That(vm.State.UI.IsBusy, Is.EqualTo(!reopened), "still shown as saving while the close's save runs");
        closes.Set();
        await closing;
        Assert.That((vm.IsFieldOpen, vm.State.UI.IsBusy), Is.EqualTo((reopened, false)));
    }

    private async Task<(MainViewModel Vm, MainViewModelBuilder Builder)> OpenField()
    {
        string dir = Path.Combine(_root, "F");
        Directory.CreateDirectory(dir);
        var outer = new BoundaryPolygon();
        foreach (var (e, n) in new[] { (0.0, 0.0), (200.0, 0.0), (200.0, 200.0), (0.0, 200.0) })
            outer.Points.Add(new BoundaryPoint(e, n, 0));
        GeoJsonFieldService.Save(new Field
        {
            Name = "F", DirectoryPath = dir, Origin = new Position { Latitude = 39.42, Longitude = -7.53 },
            Boundary = new Boundary { OuterBoundary = outer },
        }, tracks: null);
        GeoJsonFieldService.SaveTracks(dir, new[] { TrackModel.FromABLine("AB", new Vec3(20, 10, 0), new Vec3(20, 190, 0)) });
        var b = new MainViewModelBuilder { FieldService = new FieldService() };
        b.SettingsService.Settings.Returns(new AppSettings { FieldsDirectory = _root });
        var vm = b.Build();
        await vm.OpenFieldAsync(dir, "F");
        return (vm, b);
    }
}
