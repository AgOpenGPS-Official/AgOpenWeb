// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.GeoJson;

using MTrack = AgOpenWeb.Models.Track.Track;
using MTrackType = AgOpenWeb.Models.Track.TrackType;

namespace AgOpenWeb.Services.Tests;

[TestFixture]
public class GeoJsonFieldServiceTests
{
    private string _tempDir = null!;

    // Origin near Tuscaloosa, AL (matches default sim position)
    private const double OriginLat = 32.5904;
    private const double OriginLon = -87.1804;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"agvalonia_geojson_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void SaveAndLoad_EmptyField_RoundTrip()
    {
        var field = CreateTestField();

        GeoJsonFieldService.Save(field, tracks: null);

        Assert.That(File.Exists(Path.Combine(_tempDir, "field.geojson")), Is.True);

        var (loaded, tracks) = GeoJsonFieldService.Load(_tempDir);

        Assert.That(loaded.Name, Is.EqualTo(field.Name));
        Assert.That(loaded.Origin.Latitude, Is.EqualTo(OriginLat).Within(1e-6));
        Assert.That(loaded.Origin.Longitude, Is.EqualTo(OriginLon).Within(1e-6));
        Assert.That(tracks, Is.Empty);
    }

    [Test]
    public void SaveAndLoad_WithBoundary_CoordinateAccuracy()
    {
        var field = CreateTestField();
        field.Boundary = new Boundary
        {
            OuterBoundary = CreateSquarePolygon(0, 0, 100)
        };

        GeoJsonFieldService.Save(field, tracks: null);
        var (loaded, _) = GeoJsonFieldService.Load(_tempDir);

        Assert.That(loaded.Boundary, Is.Not.Null);
        Assert.That(loaded.Boundary!.OuterBoundary, Is.Not.Null);
        Assert.That(loaded.Boundary.OuterBoundary!.Points, Has.Count.EqualTo(4));

        // Verify coordinate round-trip accuracy within 1mm (local -> WGS84 -> local)
        var originalPoints = field.Boundary.OuterBoundary!.Points;
        var loadedPoints = loaded.Boundary.OuterBoundary.Points;
        for (int i = 0; i < originalPoints.Count; i++)
        {
            Assert.That(loadedPoints[i].Easting, Is.EqualTo(originalPoints[i].Easting).Within(0.001),
                $"Point {i} Easting accuracy");
            Assert.That(loadedPoints[i].Northing, Is.EqualTo(originalPoints[i].Northing).Within(0.001),
                $"Point {i} Northing accuracy");
        }
    }

    [Test]
    public void SaveAndLoad_WithInnerBoundaries_RoundTrip()
    {
        var field = CreateTestField();
        field.Boundary = new Boundary
        {
            OuterBoundary = CreateSquarePolygon(0, 0, 200),
            InnerBoundaries = new List<BoundaryPolygon>
            {
                CreateSquarePolygon(50, 50, 30),
                CreateSquarePolygon(120, 120, 20),
            }
        };

        GeoJsonFieldService.Save(field, tracks: null);
        var (loaded, _) = GeoJsonFieldService.Load(_tempDir);

        Assert.That(loaded.Boundary!.OuterBoundary, Is.Not.Null);
        Assert.That(loaded.Boundary.InnerBoundaries, Has.Count.EqualTo(2));
    }

    [Test]
    public void SaveAndLoad_WithHeadland_RoundTrip()
    {
        var field = CreateTestField();
        field.Boundary = new Boundary
        {
            OuterBoundary = CreateSquarePolygon(0, 0, 200),
            HeadlandPolygon = CreateSquarePolygon(20, 20, 160),
        };

        GeoJsonFieldService.Save(field, tracks: null);
        var (loaded, _) = GeoJsonFieldService.Load(_tempDir);

        Assert.That(loaded.Boundary!.HeadlandPolygon, Is.Not.Null);
        Assert.That(loaded.Boundary.HeadlandPolygon!.Points, Has.Count.EqualTo(4));
        Assert.That(loaded.Boundary.HeadlandPolygon.Points[0].Easting,
            Is.EqualTo(20).Within(0.001));
    }

    [Test]
    public void SaveAndLoad_WithTracks_RoundTrip()
    {
        var field = CreateTestField();
        var tracks = new List<MTrack>
        {
            new()
            {
                Name = "AB Line 1",
                Type = MTrackType.ABLine,
                Points = new List<Vec3> { new(0, 0, 0), new(0, 100, 0) },
                IsVisible = true,
                NudgeDistance = 1.5,
            },
            new()
            {
                Name = "Curve 1",
                Type = MTrackType.Curve,
                Points = new List<Vec3> { new(10, 0, 0.1), new(15, 50, 0.2), new(20, 100, 0.3) },
                IsVisible = false,
                IsClosed = false,
            },
        };

        GeoJsonFieldService.Save(field, tracks);
        var (_, loadedTracks) = GeoJsonFieldService.Load(_tempDir);

        Assert.That(loadedTracks, Has.Count.EqualTo(2));

        Assert.That(loadedTracks[0].Name, Is.EqualTo("AB Line 1"));
        Assert.That(loadedTracks[0].Type, Is.EqualTo(MTrackType.ABLine));
        Assert.That(loadedTracks[0].Points, Has.Count.EqualTo(2));
        Assert.That(loadedTracks[0].NudgeDistance, Is.EqualTo(1.5).Within(0.001));
        Assert.That(loadedTracks[0].IsVisible, Is.True);

        Assert.That(loadedTracks[1].Name, Is.EqualTo("Curve 1"));
        Assert.That(loadedTracks[1].Type, Is.EqualTo(MTrackType.Curve));
        Assert.That(loadedTracks[1].Points, Has.Count.EqualTo(3));
        Assert.That(loadedTracks[1].IsVisible, Is.False);
    }

    [Test]
    public void SaveAndLoad_TheWidthATracksPassWasCountedIn_IsKept_AndLeftOutWhenNotKnown()
    {
        // nudgeDistance is the pass times this width plus the nudge (TrackPassPosition)
        var field = CreateTestField();
        var tracks = new List<MTrack>
        {
            new() { Name = "Kept", Type = MTrackType.ABLine, Points = new List<Vec3> { new(0, 0, 0), new(0, 100, 0) },
                NudgeDistance = -128, PassWidth = 8 },
            new() { Name = "Not known", Type = MTrackType.ABLine, Points = new List<Vec3> { new(5, 0, 0), new(5, 100, 0) },
                NudgeDistance = 0.4 },
        };

        GeoJsonFieldService.Save(field, tracks);
        var (_, loaded) = GeoJsonFieldService.Load(_tempDir);
        string text = File.ReadAllText(Path.Combine(_tempDir, "field.geojson"));

        Assert.That(loaded[0].PassWidth, Is.EqualTo(8).Within(1e-9));
        Assert.That(loaded[0].NudgeDistance, Is.EqualTo(-128).Within(1e-9));
        Assert.That(loaded[0].UnknownProperties, Is.Null.Or.Empty, "a key the app reads is never kept as unknown");
        Assert.That(loaded[1].PassWidth, Is.EqualTo(0));
        Assert.That(System.Text.RegularExpressions.Regex.Matches(text, "\"passWidth\"").Count, Is.EqualTo(1),
            "written only where it is known: a file without it reads as before");
    }

    [Test]
    public void SaveAndLoad_TheNudgeKeptBesideTheNumber_IsKept_AndLeftOutWithoutAWidth()
    {
        // a nudge of half a pass or more cannot be told from nudgeDistance alone (TrackPassPosition)
        var field = CreateTestField();
        var tracks = new List<MTrack>
        {
            new() { Name = "Half a pass", Type = MTrackType.ABLine, Points = new List<Vec3> { new(0, 0, 0), new(0, 100, 0) },
                NudgeDistance = 12, PassWidth = 8, Nudge = 4 },
            new() { Name = "No width", Type = MTrackType.ABLine, Points = new List<Vec3> { new(5, 0, 0), new(5, 100, 0) },
                NudgeDistance = 0.4, Nudge = 0.4 },
        };

        GeoJsonFieldService.Save(field, tracks);
        var (_, loaded) = GeoJsonFieldService.Load(_tempDir);
        string text = File.ReadAllText(Path.Combine(_tempDir, "field.geojson"));

        Assert.That(loaded[0].Nudge, Is.EqualTo(4).Within(1e-9));
        Assert.That(loaded[0].UnknownProperties, Is.Null.Or.Empty, "a key the app reads is never kept as unknown");
        Assert.That(AgOpenWeb.Models.Track.TrackPassPosition.Read(loaded[0], 3).Nudge, Is.EqualTo(4).Within(1e-9));
        Assert.That(loaded[1].Nudge, Is.Null);
        Assert.That(System.Text.RegularExpressions.Regex.Matches(text, "\"nudge\"").Count, Is.EqualTo(1),
            "written only with the width it was counted in");
    }

    [Test]
    public void SaveAndLoad_APassWidthOrANudgeOfAKilometreOrMore_IsNeitherWrittenNorRead()
    {
        // what is written is what is read: a number typed wrong is left out both ways, and the track is read from
        // nudgeDistance alone, as a file without the keys
        var field = CreateTestField();
        var tracks = new List<MTrack>
        {
            new() { Name = "Nudge", Type = MTrackType.ABLine, Points = new List<Vec3> { new(0, 0, 0), new(0, 100, 0) },
                NudgeDistance = 1016, PassWidth = 8, Nudge = 1000 },
            new() { Name = "Width", Type = MTrackType.ABLine, Points = new List<Vec3> { new(5, 0, 0), new(5, 100, 0) },
                NudgeDistance = 3000, PassWidth = 1500, Nudge = 0 },
            new() { Name = "Narrow", Type = MTrackType.ABLine, Points = new List<Vec3> { new(10, 0, 0), new(10, 100, 0) },
                NudgeDistance = 0.2, PassWidth = 0.05, Nudge = 0.2 },   // under MinWidth: no width, as the app reads it
        };

        GeoJsonFieldService.Save(field, tracks);
        var (_, loaded) = GeoJsonFieldService.Load(_tempDir);
        string text = File.ReadAllText(Path.Combine(_tempDir, "field.geojson"));

        Assert.That(System.Text.RegularExpressions.Regex.Matches(text, "\"nudge\"").Count, Is.Zero);
        Assert.That(System.Text.RegularExpressions.Regex.Matches(text, "\"passWidth\"").Count, Is.EqualTo(1), "the first track's 8 m");
        Assert.That((loaded[0].PassWidth, loaded[0].Nudge), Is.EqualTo((8.0, (double?)null)), "the 8 m kept, its nudge not");
        Assert.That((loaded[1].PassWidth, loaded[1].Nudge), Is.EqualTo((0.0, (double?)null)));
        Assert.That((loaded[2].PassWidth, loaded[2].Nudge), Is.EqualTo((0.0, (double?)null)));
        Assert.That(loaded.Select(t => t.NudgeDistance), Is.EqualTo(new[] { 1016.0, 3000.0, 0.2 }));
    }

    [Test]
    public void Load_ANudgeWithoutItsPassWidth_OrNoNumberADoubleHolds_IsNotRead_AndTheFieldOpens()
    {
        // The two are written together: a nudge with no width (a file edited by hand, another program) is not read, as
        // it would be put to a width worked out later. A number past what a double holds reads as infinity, and is not
        // kept: the field opens.
        var field = CreateTestField();
        var tracks = new List<MTrack>
        {
            new() { Name = "No width", Type = MTrackType.ABLine, Points = new List<Vec3> { new(0, 0, 0), new(0, 100, 0) },
                NudgeDistance = 12, PassWidth = 8, Nudge = 4 },
            new() { Name = "Too big", Type = MTrackType.ABLine, Points = new List<Vec3> { new(5, 0, 0), new(5, 100, 0) },
                NudgeDistance = 12, PassWidth = 8, Nudge = 4 },
        };
        GeoJsonFieldService.Save(field, tracks);
        string path = Path.Combine(_tempDir, "field.geojson");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        var features = json["features"]!.AsArray().Where(f => f!["properties"]?["passWidth"] is not null).ToList();
        Assert.That(features, Has.Count.EqualTo(2));
        features[0]!["properties"]!.AsObject().Remove("passWidth");
        features[1]!["properties"]!["nudge"] = 4.123456;   // a mark, then written past what a double holds
        File.WriteAllText(path, json.ToJsonString().Replace("4.123456", "1e9999"));
        Assert.That(File.ReadAllText(path), Does.Contain("1e9999"), "the second track's nudge written past a double");

        var (_, loaded) = GeoJsonFieldService.Load(_tempDir);

        Assert.That((loaded[0].PassWidth, loaded[0].Nudge), Is.EqualTo((0.0, (double?)null)), "a nudge without its width");
        Assert.That((loaded[1].PassWidth, loaded[1].Nudge), Is.EqualTo((8.0, (double?)null)), "a nudge no double holds");
        Assert.That(loaded.Select(t => t.NudgeDistance), Is.EqualTo(new[] { 12.0, 12.0 }));
    }

    [Test]
    public void SaveAndLoad_WhereAAndBWerePut_IsKept_AndATrackWithoutItOpensAsBefore()
    {
        // the line is run on past the two places, so its points don't tell them (#1292)
        var field = CreateTestField();
        var tracks = new List<MTrack>
        {
            new MTrack { Name = "Put", Type = MTrackType.Curve, Points = [new(0, -60, 0), new(5, 50, 0), new(0, 180, 0)] }
                .PlacedAt(new Vec3(2, 10, 0), new Vec3(4, 90, 0)),
            new() { Name = "Before", Type = MTrackType.ABLine, Points = [new(50, 0, 0), new(50, 100, 0)] },
        };

        GeoJsonFieldService.Save(field, tracks);
        var (_, loaded) = GeoJsonFieldService.Load(_tempDir);

        Assert.That(loaded[0].Placed, Is.Not.Null);
        Assert.That(GeometryMath.Distance(loaded[0].Placed!.A, new Vec2(2, 10)), Is.LessThan(0.001), "A, to the millimetre");
        Assert.That(GeometryMath.Distance(loaded[0].Placed!.B, new Vec2(4, 90)), Is.LessThan(0.001), "B, to the millimetre");
        Assert.That(loaded[0].UnknownProperties, Is.Null.Or.Empty, "a key the app reads is never kept as unknown");
        Assert.That(loaded[0].Points[0].Northing, Is.EqualTo(-60).Within(0.001), "the line itself as it was");
        Assert.That(loaded[1].Placed, Is.Null, "a field saved before it was kept: the letters at the line's two ends");
        Assert.That(loaded[1].Points, Has.Count.EqualTo(2));
        var put = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(_tempDir, "field.geojson")))!["features"]!.AsArray()
            .Select(f => f!["properties"]!).Single(p => p["placedA"] is not null);
        Assert.That(put["placedA"]!.AsArray().Select(n => n!.GetValue<double>()), Is.EqualTo(new[] { OriginLon, OriginLat }).Within(0.001),
            "[lon, lat], as every position in the file");
    }

    [Test]
    [TestCase("null"), TestCase("[]"), TestCase("[-87.18]"), TestCase("\"here\""), TestCase("[\"a\", 32.59]"), TestCase("[-87.18, 1e9999]"), TestCase("[32.59, -187.18]")]
    public void Load_APlacedPointThatIsNoPlace_IsNotRead_NorTheOther_AndTheFieldOpens(string written)
    {
        var field = CreateTestField();
        GeoJsonFieldService.Save(field, [new MTrack { Name = "Put", Type = MTrackType.Curve, Points = [new(0, -60, 0), new(5, 50, 0), new(0, 180, 0)] }
            .PlacedAt(new Vec3(2, 10, 0), new Vec3(4, 90, 0))]);
        string path = Path.Combine(_tempDir, "field.geojson");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        json["features"]!.AsArray().Single(f => f!["properties"]!["placedB"] is not null)!["properties"]!["placedB"] = "a mark";
        File.WriteAllText(path, json.ToJsonString().Replace("\"a mark\"", written));

        var (_, loaded) = GeoJsonFieldService.Load(_tempDir);

        Assert.That(loaded.Single().Placed, Is.Null);
        Assert.That(loaded.Single().Points, Has.Count.EqualTo(3));
    }

    [Test]
    public void SaveAndLoad_TrackHeadings_AreSegmentHeadings()
    {
        // A track's headings are worked out again on load: each point takes the heading of the
        // segment starting there, the last repeats the one before, whatever was stored.
        var field = CreateTestField();
        var tracks = new List<MTrack>
        {
            new()
            {
                Name = "Heading Test",
                Type = MTrackType.Curve,
                Points = new List<Vec3>
                {
                    new(0, 0, 0),       // stored north; the segment runs at 45°
                    new(50, 50, 0),     // stored north; the segment runs east
                    new(100, 50, 3.1416),
                },
            }
        };

        GeoJsonFieldService.Save(field, tracks);
        var (_, loadedTracks) = GeoJsonFieldService.Load(_tempDir);

        var expected = new[] { Math.PI / 4, Math.PI / 2, Math.PI / 2 };
        for (int i = 0; i < 3; i++)
        {
            Assert.That(loadedTracks[0].Points[i].Heading,
                Is.EqualTo(expected[i]).Within(0.0001),
                $"Point {i} heading");
        }
    }

    [Test]
    public void Background_RoundTrips_AndSurvivesSavingTheField()
    {
        var field = CreateTestField();
        GeoJsonFieldService.Save(field, tracks: null);
        var background = new FieldBackground(FieldBackground.DefaultImageFile, 52.01, 4.99, 52.0, 5.01,
            new MercatorBounds(555_000, 557_000, 6_800_000, 6_802_000));

        GeoJsonFieldService.SaveBackground(_tempDir, background);
        GeoJsonFieldService.Save(field, tracks: null); // a boundary edit, say

        Assert.That(GeoJsonFieldService.LoadBackground(_tempDir), Is.EqualTo(background));

        GeoJsonFieldService.SaveBackground(_tempDir, null);
        Assert.That(GeoJsonFieldService.LoadBackground(_tempDir), Is.Null);
    }

    [Test]
    public void SaveAndLoad_FieldMetadata_Preserved()
    {
        var field = CreateTestField();
        field.Convergence = 1.23;
        field.CreatedDate = new DateTime(2025, 6, 15, 10, 30, 0, DateTimeKind.Local);
        field.LastModifiedDate = new DateTime(2025, 6, 16, 14, 0, 0, DateTimeKind.Local);

        GeoJsonFieldService.Save(field, tracks: null);
        var (loaded, _) = GeoJsonFieldService.Load(_tempDir);

        Assert.That(loaded.Convergence, Is.EqualTo(1.23).Within(1e-6));
        Assert.That(loaded.CreatedDate.Year, Is.EqualTo(2025));
        Assert.That(loaded.CreatedDate.Month, Is.EqualTo(6));
        Assert.That(loaded.CreatedDate.Day, Is.EqualTo(15));
    }

    [Test]
    public void Exists_ReturnsFalse_WhenNoFile()
    {
        Assert.That(GeoJsonFieldService.Exists(_tempDir), Is.False);
    }

    [Test]
    public void Exists_ReturnsTrue_AfterSave()
    {
        var field = CreateTestField();
        GeoJsonFieldService.Save(field, tracks: null);

        Assert.That(GeoJsonFieldService.Exists(_tempDir), Is.True);
    }

    [Test]
    public void Load_ThrowsOnMissingFile()
    {
        Assert.Throws<FileNotFoundException>(() => GeoJsonFieldService.Load(_tempDir));
    }

    [Test]
    public void GeoJsonOutput_IsValidJson()
    {
        var field = CreateTestField();
        field.Boundary = new Boundary
        {
            OuterBoundary = CreateSquarePolygon(0, 0, 100)
        };

        GeoJsonFieldService.Save(field, tracks: null);

        var json = File.ReadAllText(Path.Combine(_tempDir, "field.geojson"));
        // Should not throw
        var doc = System.Text.Json.JsonDocument.Parse(json);

        var root = doc.RootElement;
        Assert.That(root.GetProperty("type").GetString(), Is.EqualTo("FeatureCollection"));
        Assert.That(root.GetProperty("features").GetArrayLength(), Is.GreaterThan(0));
    }

    // ---------------------------------------------------------------
    // FieldService integration (auto-detect path)
    // ---------------------------------------------------------------

    [Test]
    public void FieldService_SaveWritesOnlyGeoJson_AndLoadReadsIt()
    {
        var fieldService = new FieldService();
        var field = CreateTestField();
        field.Boundary = new Boundary
        {
            OuterBoundary = CreateSquarePolygon(0, 0, 100)
        };

        fieldService.SaveField(field);

        Assert.That(File.Exists(Path.Combine(_tempDir, "field.geojson")), Is.True, "GeoJSON file");
        Assert.That(File.Exists(Path.Combine(_tempDir, "Field.txt")), Is.False, "no AgOpenGPS Field.txt");
        Assert.That(File.Exists(Path.Combine(_tempDir, "Boundary.txt")), Is.False, "no AgOpenGPS Boundary.txt");

        var loaded = fieldService.LoadField(_tempDir);
        Assert.That(loaded.Origin.Latitude, Is.EqualTo(OriginLat).Within(1e-6));
        Assert.That(loaded.Boundary, Is.Not.Null);
        Assert.That(loaded.Boundary!.OuterBoundary, Is.Not.Null);
        Assert.That(loaded.Boundary.OuterBoundary!.Points, Has.Count.EqualTo(4));
    }

    [Test]
    public void FieldService_WithoutGeoJsonOrAgOpenGpsFiles_Throws()
    {
        Assert.Throws<FileNotFoundException>(() => new FieldService().LoadField(_tempDir));
    }

    [Test]
    public void FieldService_FieldExists_DetectsGeoJson()
    {
        var fieldService = new FieldService();

        Assert.That(fieldService.FieldExists(_tempDir), Is.False);

        // Create only a GeoJSON file (no Field.txt)
        var field = CreateTestField();
        GeoJsonFieldService.Save(field, tracks: null);

        Assert.That(fieldService.FieldExists(_tempDir), Is.True);
    }

    // ---------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------

    private Models.Field CreateTestField()
    {
        return new Models.Field
        {
            Name = Path.GetFileName(_tempDir),
            DirectoryPath = _tempDir,
            Origin = new Position { Latitude = OriginLat, Longitude = OriginLon },
            CreatedDate = DateTime.Now,
            LastModifiedDate = DateTime.Now,
        };
    }

    private static BoundaryPolygon CreateSquarePolygon(double originE, double originN, double size)
    {
        var polygon = new BoundaryPolygon
        {
            IsDriveThrough = false,
            Points = new List<BoundaryPoint>
            {
                new(originE, originN, 0),
                new(originE + size, originN, Math.PI / 2),
                new(originE + size, originN + size, Math.PI),
                new(originE, originN + size, 3 * Math.PI / 2),
            }
        };
        polygon.UpdateBounds();
        return polygon;
    }
}
