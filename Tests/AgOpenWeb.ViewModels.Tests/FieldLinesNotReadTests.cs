// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services;
using AgOpenWeb.Services.GeoJson;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// A field whose lines and flags could not be read as it opened (its file held by another program, on Windows) was
/// open with none, and the close then saved none over them: every line of the field was gone from its file. Now
/// they are not saved over, the operator is told, and the next open has them again.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class FieldLinesNotReadTests
{
    private string _dir = null!;
    private FieldService _fields = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        _dir = Path.Combine(Path.GetTempPath(), "aow-linesnotread-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        GeoJsonFieldService.Save(new Field
        {
            Name = "F", DirectoryPath = _dir, Origin = new Position { Latitude = 52, Longitude = 5 },
        }, new[]
        {
            new Track
            {
                Name = "AB1", Type = TrackType.ABLine, IsVisible = true,
                Points = new() { new Vec3(0, -100, 0), new Vec3(0, 100, 0) },
            },
        });
        GeoJsonFieldService.SaveFlags(_dir, new[] { new Flag(new Wgs84(52, 5), new GeoCoord(2, 1), new GeoDir(0), FlagColor.Red, 1, "stone") });
        _fields = new FieldService();
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_dir, true); } catch { }
        ConfigurationStore.SetInstance(new ConfigurationStore());
    }

    [Test]
    public async Task Lines_that_could_not_be_read_are_not_deleted_by_the_close()
    {
        var vm = new MainViewModelBuilder { FieldService = _fields }.Build();
        var told = new List<string>();
        vm.FailureReported += told.Add;

        // Another program takes the file once the field itself is read, before its lines are.
        FileStream? held = null;
        _fields.ActiveFieldChanged += (_, f) =>
        {
            if (f != null) held ??= new FileStream(Path.Combine(_dir, "field.geojson"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        };
        await vm.OpenFieldAsync(_dir, "F");
        held!.Dispose();

        Assert.That(vm.IsFieldOpen, Is.True);
        Assert.That(vm.SavedTracks, Is.Empty, "the test's own premise: the lines were not read");

        vm.PlaceFlagAtWorldPosition(5, 5);
        await vm.CloseFieldAsync();
        Assert.That(_fields.FlushWrites(TimeSpan.FromSeconds(10)), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(GeoJsonFieldService.LoadTracks(_dir).Select(t => t.Name), Is.EqualTo(new[] { "AB1" }), "the lines in the file");
            Assert.That(GeoJsonFieldService.LoadFlags(_dir).Select(f => Math.Round(f.Easting)), Is.EqualTo(new[] { 1.0 }), "the flags in the file");
            Assert.That(told, Has.Some.Contains("lines could not be read"));
        });

        // Opened again, they are there and are saved as ever.
        await vm.OpenFieldAsync(_dir, "F");
        Assert.That(vm.SavedTracks.Select(t => t.Name), Is.EqualTo(new[] { "AB1" }));
        vm.SavedTracks[0].Name = "AB2";
        await vm.CloseFieldAsync();
        _fields.FlushWrites(TimeSpan.FromSeconds(10));
        Assert.That(GeoJsonFieldService.LoadTracks(_dir).Select(t => t.Name), Is.EqualTo(new[] { "AB2" }));
    }

    /// <summary>The field's own file held as it opened: it was open as an empty field at the origin of the field before
    /// it, and the close wrote that origin over its own, so the whole field moved.</summary>
    [Test]
    public async Task A_field_whose_file_can_t_be_read_is_not_opened_and_stays_as_it_was()
    {
        var other = Path.Combine(_dir, "Other");
        Directory.CreateDirectory(other);
        GeoJsonFieldService.Save(new Field { Name = "O", DirectoryPath = other, Origin = new Position { Latitude = 40, Longitude = -8 } }, Array.Empty<Track>());
        var vm = new MainViewModelBuilder { FieldService = _fields }.Build();
        var told = new List<string>();
        vm.FailureReported += told.Add;
        await vm.OpenFieldAsync(other, "Other");
        var before = File.ReadAllText(Path.Combine(_dir, "field.geojson"));

        using (new FileStream(Path.Combine(_dir, "field.geojson"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await vm.OpenFieldAsync(_dir, "F");
        Assert.Multiple(() =>
        {
            Assert.That(vm.IsFieldOpen, Is.False);
            Assert.That(vm.ActiveField, Is.Null);
            Assert.That(told, Has.Some.Contains("in use by another program"));
        });

        await vm.CloseFieldAsync();
        _fields.FlushWrites(TimeSpan.FromSeconds(10));
        Assert.That(File.ReadAllText(Path.Combine(_dir, "field.geojson")), Is.EqualTo(before));

        await vm.OpenFieldAsync(_dir, "F");
        Assert.Multiple(() =>
        {
            Assert.That(vm.ActiveField!.Origin!.Latitude, Is.EqualTo(52).Within(1e-9));
            Assert.That(vm.SavedTracks.Select(t => t.Name), Is.EqualTo(new[] { "AB1" }));
        });
    }

    /// <summary>The flags not read were left out without a word.</summary>
    [Test]
    public async Task Flags_that_could_not_be_read_are_told()
    {
        var vm = new MainViewModelBuilder { FieldService = _fields }.Build();
        var told = new List<string>();
        vm.FailureReported += told.Add;
        FileStream? held = null;
        _fields.ActiveFieldChanged += (_, f) =>
        {
            if (f != null) held ??= new FileStream(Path.Combine(_dir, "field.geojson"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        };
        await vm.OpenFieldAsync(_dir, "F");
        held!.Dispose();
        Assert.That(told, Has.Some.Contains("flags could not be read"));
    }
}
