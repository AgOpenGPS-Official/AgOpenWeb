// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using TrackType = AgOpenWeb.Models.Track.TrackType;
using AgOpenWeb.Services.GeoJson;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// A field's saves are written on a thread of their own (#1245), and on Windows a read is refused in the moment the
/// file is replaced: a field with a headland saves it while it opens, and the read of its lines right after it was
/// refused ("being used by another process"). The field opened with no lines (four of the field jobs in the night
/// of 29 December 2026). A file opened with no sharing refuses a read the same way on every system.
/// </summary>
[TestFixture]
public class HeldFileReadTests
{
    private string _dir = null!;
    private string File_ => Path.Combine(_dir, "field.geojson");

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"AgOpenWeb_HeldRead_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        GeoJsonFieldService.Save(new Field
        {
            Name = "Held",
            DirectoryPath = _dir,
            Origin = new Position { Latitude = 40, Longitude = -8 },
        }, new[]
        {
            new Models.Track.Track
            {
                Name = "AB 1", Type = TrackType.ABLine, IsVisible = true,
                Points = new() { new Vec3(0, 0, 0), new Vec3(0, 100, 0) },
            },
        });
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Test]
    public void A_fields_lines_are_read_when_its_file_is_held_for_a_moment()
    {
        var held = new FileStream(File_, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var letGo = new Thread(() => { Thread.Sleep(60); held.Dispose(); }) { IsBackground = true };
        letGo.Start();

        var tracks = GeoJsonFieldService.LoadTracks(_dir);

        letGo.Join();
        Assert.That(tracks.Select(t => t.Name), Is.EqualTo(new[] { "AB 1" }));
    }

    [Test]
    public void A_file_held_for_good_is_refused_and_one_not_there_at_once()
    {
        using (new FileStream(File_, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.That(() => GeoJsonFieldService.LoadTracks(_dir), Throws.InstanceOf<IOException>());

        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.That(() => GeoJsonFieldService.LoadTracks(Path.Combine(_dir, "none")), Throws.InstanceOf<FileNotFoundException>());
        Assert.That(clock.ElapsedMilliseconds, Is.LessThan(400), "not tried again");
    }

    /// <summary>A field.geojson that could not be opened was renamed as a damaged one, once its holder had let go: the
    /// field opened empty, with no boundary and no lines.</summary>
    [Test]
    public void A_field_file_that_is_held_is_not_set_aside_as_damaged()
    {
        using (new FileStream(File_, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.That(() => new FieldService().LoadField(_dir), Throws.InstanceOf<InvalidDataException>());

        Assert.That(Directory.GetFiles(_dir).Select(Path.GetFileName), Is.EqualTo(new[] { "field.geojson" }));
        Assert.That(new FieldService().LoadField(_dir).Name, Is.EqualTo("Held"));
    }

    /// <summary>What happened in the field jobs: a save on the writer's thread and a read, over and over.</summary>
    [Test]
    public void A_field_read_while_it_is_saved_on_the_writers_thread_always_has_its_lines()
    {
        var fields = new FieldService();
        for (int i = 0; i < 200; i++)
        {
            fields.WriteInBackground(GeoJsonFieldService.PrepareSaveFlags(_dir, Array.Empty<Flag>()), ex => Assert.Fail(ex.Message));
            Assert.That(GeoJsonFieldService.LoadTracks(_dir), Has.Count.EqualTo(1), $"read {i}");
        }
        Assert.That(fields.FlushWrites(TimeSpan.FromSeconds(10)), Is.True);
    }
}
