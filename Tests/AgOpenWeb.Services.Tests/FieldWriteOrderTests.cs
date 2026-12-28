// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.GeoJson;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The field's saves queued off the host loop (#1245) against everything else that touches its files:
/// a read sees them, a delete comes after them, and their content is what it was when they were made.
/// A write held (an SD card erasing) is a write in the queue that waits on a gate.
/// </summary>
[TestFixture]
public class FieldWriteOrderTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private string _dir = null!;
    private FieldService _fields = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "aow-order-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        GeoJsonFieldService.Save(Field(52, 5), tracks: null);
        _fields = new FieldService();
    }

    [TearDown]
    public void TearDown() { try { Directory.Delete(_dir, true); } catch { } }

    private Field Field(double lat, double lon) =>
        new() { Name = "F", DirectoryPath = _dir, Origin = new Position { Latitude = lat, Longitude = lon } };

    private ManualResetEventSlim Hold()
    {
        var gate = new ManualResetEventSlim();
        _fields.WriteInBackground(null, () => gate.Wait(Wait));
        return gate;
    }

    private static void Fail(Exception ex) => Assert.Fail(ex.ToString());

    [Test]
    public void A_read_of_the_field_waits_for_the_saves_queued_before_it()
    {
        var gate = Hold();
        _fields.WriteInBackground(GeoJsonFieldService.PrepareSaveFlags(_dir, new[] { new Flag(3, 4, FlagColor.Red, 1, "rock") }), Fail);
        ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(200); gate.Set(); });

        var flags = _fields.PeekFlags(_dir);
        Assert.That(flags.Select(f => f.Name), Is.EqualTo(new[] { "rock" }), "read without the flag still waiting to be written");
    }

    [Test]
    public void Contours_deleted_after_strips_were_appended_are_gone()
    {
        var gate = Hold();
        _fields.WriteInBackground(null, () => GeoJsonFieldService.AppendContours(_dir, new[] { new List<Vec3> { new(0, 0, 0), new(0, 10, 0) } }));
        _fields.WriteInBackground(GeoJsonFieldService.PrepareDeleteContours(_dir), Fail);
        gate.Set();

        Assert.That(_fields.FlushWrites(Wait), Is.True);
        Assert.That(GeoJsonFieldService.LoadContours(_dir), Is.Empty, "a strip queued before the delete was written after it");
    }

    [Test]
    public void A_save_has_the_tracks_as_they_were_when_it_was_made()
    {
        var gate = Hold();
        var track = new Models.Track.Track { Name = "AB 1", Type = TrackType.ABLine, Points = new() { new Vec3(0, 0, 0), new Vec3(0, 100, 0) } };
        _fields.WriteInBackground(GeoJsonFieldService.PrepareSaveTracks(_dir, new[] { track }), Fail);
        track.Name = "renamed while the save waited";
        track.Points.Add(new Vec3(50, 150, 0));
        gate.Set();

        Assert.That(_fields.FlushWrites(Wait), Is.True);
        var saved = GeoJsonFieldService.LoadTracks(_dir).Single();
        Assert.Multiple(() =>
        {
            Assert.That(saved.Name, Is.EqualTo("AB 1"));
            Assert.That(saved.Points, Has.Count.EqualTo(2));
            Assert.That(saved.Points[1].Northing, Is.EqualTo(100).Within(1e-6));
        });
    }

    [Test]
    public void A_save_made_for_one_origin_is_not_written_into_a_field_that_moved()
    {
        var gate = Hold();
        Exception? failed = null;
        _fields.WriteInBackground(null, () => GeoJsonFieldService.Save(Field(53, 6), tracks: null)); // queued, not yet written
        // made now, against the origin the file still has; written after the origin moved
        _fields.WriteInBackground(GeoJsonFieldService.PrepareSaveFlags(_dir, new[] { new Flag(3, 4, FlagColor.Red, 1, "rock") }), ex => failed = ex);
        gate.Set();

        Assert.That(_fields.FlushWrites(Wait), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(GeoJsonFieldService.LoadFlags(_dir), Is.Empty, "a flag placed against the old origin, in the wrong place");
            Assert.That(failed, Is.InstanceOf<InvalidDataException>(), "and the caller is told");
        });
    }
}
