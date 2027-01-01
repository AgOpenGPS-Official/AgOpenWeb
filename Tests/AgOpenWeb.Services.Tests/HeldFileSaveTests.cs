// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using AgOpenWeb.Models;
using AgOpenWeb.Services.GeoJson;
using AgOpenWeb.Services.Storage;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// On Windows another program (an antivirus, the search indexer) opens a file just written for a moment, and a move
/// over it is refused meanwhile. A field made from a KML writes field.geojson and saves it again with the boundary
/// milliseconds later: refused at the first try, the import ended with "Access to the path is denied". A folder in
/// the file's place refuses the move the same way on every system.
/// </summary>
[TestFixture]
public class HeldFileSaveTests
{
    private string _dir = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"AgOpenWeb_Held_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    /// <summary>The file can't be replaced until a moment after its new content is written beside it.</summary>
    private static Thread HoldForAMoment(string path)
    {
        Directory.CreateDirectory(path);
        var letGo = new Thread(() =>
        {
            var until = Environment.TickCount64 + 10_000;
            while (!File.Exists(path + ".tmp") && Environment.TickCount64 < until) Thread.Sleep(1);
            Thread.Sleep(50);
            try { Directory.Delete(path); } catch (IOException) { } // the test failed and took its folder away
        }) { IsBackground = true, Priority = ThreadPriority.Highest };
        letGo.Start();
        return letGo;
    }

    [Test]
    public void A_field_file_held_for_a_moment_is_saved_all_the_same()
    {
        var file = Path.Combine(_dir, "field.geojson");
        var letGo = HoldForAMoment(file);

        GeoJsonFieldService.Save(new Field
        {
            Name = "Held",
            DirectoryPath = _dir,
            Origin = new Position { Latitude = 40, Longitude = -8 },
        }, tracks: null);

        letGo.Join();
        Assert.That(GeoJsonFieldService.Load(_dir).field.Name, Is.EqualTo("Held"));
        Assert.That(File.Exists(file + ".tmp"), Is.False);
    }

    [Test]
    public void A_settings_file_held_for_a_moment_is_saved_all_the_same()
    {
        var file = Path.Combine(_dir, "config.json");
        var letGo = HoldForAMoment(file);

        AtomicJsonFile.WriteJson(file, new[] { 7 }, new JsonSerializerOptions());

        letGo.Join();
        Assert.That(File.ReadAllText(file), Is.EqualTo("[7]"));
    }

    [Test]
    public void A_file_that_stays_held_is_named_and_what_was_there_is_kept()
    {
        var file = Path.Combine(_dir, "field.geojson");
        Directory.CreateDirectory(file);
        File.WriteAllText(file + ".tmp", "new");

        var refused = Assert.Catch(() => AtomicJsonFile.MoveIntoPlace(file + ".tmp", file))!;

        Assert.That(refused, Is.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>());
        Assert.That(refused.Message, Does.StartWith("field.geojson can't be replaced: "));
        Assert.That(refused.Message, Does.Not.Contain(_dir), "it is shown on every screen: the name, never the folder");
        Assert.That(Directory.Exists(file), Is.True);
        Assert.That(File.ReadAllText(file + ".tmp"), Is.EqualTo("new"));
    }

    [Test]
    public void A_file_that_was_never_written_is_refused_at_once()
    {
        var file = Path.Combine(_dir, "field.geojson");
        Assert.Throws<FileNotFoundException>(() => AtomicJsonFile.MoveIntoPlace(file + ".tmp", file));
    }
}
