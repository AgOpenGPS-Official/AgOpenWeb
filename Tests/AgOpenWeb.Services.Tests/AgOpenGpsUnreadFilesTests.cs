// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.IO;
using AgOpenWeb.Models;
using AgOpenWeb.Services.GeoJson;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// #1391: opening a field deleted an AgOpenGPS file its import had read nothing of. One with data in
/// it is set aside as .unread; the empty ones AgOpenGPS makes with a field are deleted as before.
/// </summary>
[TestFixture]
public class AgOpenGpsUnreadFilesTests
{
    private string _dir = null!;
    private readonly FieldService _fields = new();

    [SetUp]
    public void SetUp()
    {
        var root = Directory.CreateTempSubdirectory("aow-unread-").FullName;
        _dir = _fields.CreateField(root, "North", new Position { Latitude = 52, Longitude = 5 }).DirectoryPath;
    }

    [TearDown]
    public void TearDown() => Directory.Delete(Path.GetDirectoryName(_dir)!, true);

    // Each with a count that can't be read, or its header gone: the import reads nothing.
    [TestCase("Flags.txt", "$Flags\n?\n52.0,5.0,1.0,2.0,0.0,0,1,Stone\n")]
    [TestCase("Contour.txt", "3\n1.0,2.0,0.0\n1.0,3.0,0.0\n1.0,4.0,0.0\n")]
    [TestCase("RecPath.txt", "$RecPath\n?\n1.0,2.0,0.0,5.0,False\n1.0,3.0,0.0,5.0,False\n")]
    [TestCase("Lane.rec", "$RecPath\n?\n1.0,2.0,0.0,5.0,False\n1.0,3.0,0.0,5.0,False\n")]
    [TestCase("ABLines.txt", "North,?,1.0,2.0\n")]
    public void AFileWithDataTheImportDidNotRead_IsSetAside(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);

        _fields.LoadField(_dir);

        Assert.That(File.Exists(path), Is.False, "not imported again on the next open");
        Assert.That(File.ReadAllText(path + ".unread"), Is.EqualTo(text));
    }

    [Test]
    public void ASecondOne_DoesNotReplaceTheFirst()
    {
        var path = Path.Combine(_dir, "Flags.txt");
        foreach (var stone in new[] { "first", "second" })
        {
            File.WriteAllText(path, $"$Flags\n?\n52.0,5.0,1.0,2.0,0.0,0,1,{stone}\n");
            _fields.LoadField(_dir);
        }

        Assert.That(File.ReadAllText(path + ".unread"), Does.Contain("first"));
        Assert.That(File.ReadAllText(path + ".unread2"), Does.Contain("second"));
    }

    [Test]
    public void ABoundaryThatCannotBeRead_IsSetAside_WithItsHeadland()
    {
        File.Delete(Path.Combine(_dir, "field.geojson"));
        File.WriteAllText(Path.Combine(_dir, "Field.txt"), "2025-June-15 10:30:00 AM\n$FieldDir\nNorth\n$Offsets\n0,0\nConvergence\n0\nStartFix\n52.0,5.0\n");
        foreach (var name in new[] { "Boundary.txt", "Headland.Txt" })
            File.WriteAllText(Path.Combine(_dir, name), "$Boundary\nFalse\n?\n0,0,0\n100,0,0\n100,80,0\n0,80,0\n");

        var field = _fields.LoadField(_dir);

        Assert.That(field.Boundary?.OuterBoundary, Is.Null);
        Assert.That(File.Exists(Path.Combine(_dir, "Boundary.txt.unread")), Is.True);
        Assert.That(File.Exists(Path.Combine(_dir, "Headland.Txt.unread")), Is.True);
    }

    [Test]
    public void TheEmptyFilesAgOpenGpsMakesWithAField_AreDeleted()
    {
        foreach (var (name, text) in new[] { ("Flags.txt", "$Flags\n0\n"), ("Contour.txt", "$Contour\n"), ("RecPath.txt", "$RecPath\n0\n"),
                     ("TrackLines.txt", "$TrackLines\n"), ("Headlines.txt", "$HeadLines\n") })
            File.WriteAllText(Path.Combine(_dir, name), text);

        _fields.LoadField(_dir);

        Assert.That(Directory.GetFiles(_dir, "*.txt*"), Is.Empty);
    }

    [Test]
    public void AFileThatWasRead_IsDeleted()
    {
        File.WriteAllText(Path.Combine(_dir, "Flags.txt"), "$Flags\n1\n52.0,5.0,1.0,2.0,0.0,0,1,Stone\n");

        _fields.LoadField(_dir);

        Assert.That(GeoJsonFieldService.LoadFlags(_dir), Has.Count.EqualTo(1));
        Assert.That(Directory.GetFiles(_dir, "Flags*"), Is.Empty);
    }
}
