// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Coverage;
using AgOpenWeb.Services.Coverage;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The direction markers of the worked area (#1304): a mark now and then along each painted
/// strip, pointing the way it was driven, kept with the job's coverage.
/// </summary>
[TestFixture, NonParallelizable]
public class CoverageDirectionMarksTests
{
    private string _jobDir = null!;
    private ConfigurationStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _jobDir = Path.Combine(Path.GetTempPath(), $"agopenweb_covmarks_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_jobDir);
        _store = new ConfigurationStore();
        ConfigurationStore.SetInstance(_store);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_jobDir)) Directory.Delete(_jobDir, recursive: true);
    }

    private string MarksFile => Path.Combine(_jobDir, "coverage", "directions.csv");

    private CoverageMapService New()
    {
        var svc = new CoverageMapService(_store);
        svc.SetFieldBounds(-400, 400, -400, 400);
        return svc;
    }

    /// <summary>
    /// A section <paramref name="width"/> m wide painted from (e0, n0) for <paramref name="metres"/>
    /// along <paramref name="heading"/> (degrees, clockwise from north), a point every 2 cm as the
    /// 100 Hz tick paints at 7 km/h.
    /// </summary>
    private static void Drive(CoverageMapService svc, int zone, double e0, double n0, double heading,
        double metres, double width = 3, bool stop = true)
    {
        double h = heading * Math.PI / 180, sin = Math.Sin(h), cos = Math.Cos(h);
        // The left edge is to the left of the way driven.
        (Vec2 l, Vec2 r) At(double d) => (
            new Vec2(e0 + sin * d - cos * width / 2, n0 + cos * d + sin * width / 2),
            new Vec2(e0 + sin * d + cos * width / 2, n0 + cos * d - sin * width / 2));
        var (l0, r0) = At(0);
        svc.StartMapping(zone, l0, r0);
        for (double d = 0.02; d <= metres + 1e-9; d += 0.02)
        {
            var (l, r) = At(d);
            svc.AddCoveragePoint(zone, l, r);
        }
        if (stop) svc.StopMapping(zone);
    }

    private static DirectionMark[] Marks(CoverageMapService svc) => svc.GetDirectionMarks(0, out _);

    [Test]
    public void A_pass_gets_marks_that_point_the_way_it_was_driven()
    {
        var svc = New();
        Drive(svc, 0, 0, -150, heading: 0, metres: 300);      // north
        Drive(svc, 0, 10, 150, heading: 180, metres: 300);    // back south beside it

        var marks = Marks(svc);
        var north = marks.Where(m => m.Easting < 5).ToArray();
        var south = marks.Where(m => m.Easting > 5).ToArray();

        Assert.Multiple(() =>
        {
            // The first after 20 m, then one every 60 m: 20, 80, 140, 200, 260.
            Assert.That(north, Has.Length.EqualTo(5));
            Assert.That(south, Has.Length.EqualTo(5));
            Assert.That(north.Select(m => (double)m.Northing), Is.EqualTo(new[] { -130.0, -70, -10, 50, 110 }).Within(1.1));
            Assert.That(north.Select(m => Math.Cos(m.Heading)), Is.All.GreaterThan(0.999), "north");
            Assert.That(south.Select(m => Math.Cos(m.Heading)), Is.All.LessThan(-0.999), "south");
            Assert.That(marks.Select(m => (double)m.Width), Is.All.InRange(2.99, 3.01));
            Assert.That(north.Select(m => (double)m.Easting), Is.All.InRange(-0.01, 0.01), "in the middle of the strip");
        });
    }

    [Test]
    public void A_strip_painted_backing_up_points_backwards()
    {
        // The tool faces north (its left edge to the west) and is backed south.
        var svc = New();
        svc.StartMapping(0, new Vec2(-1.5, 100), new Vec2(1.5, 100));
        for (double n = 99.98; n >= 50; n -= 0.02)
            svc.AddCoveragePoint(0, new Vec2(-1.5, n), new Vec2(1.5, n));

        var marks = Marks(svc);
        Assert.That(marks, Has.Length.EqualTo(1));
        Assert.That(Math.Cos(marks[0].Heading), Is.LessThan(-0.999));
    }

    [Test]
    public void A_short_strip_gets_no_mark()
    {
        var svc = New();
        for (int i = 0; i < 6; i++)
            Drive(svc, 0, i * 5, 0, heading: 0, metres: 15);  // 90 m in all, never 20 m in one strip
        Assert.That(Marks(svc), Is.Empty);
    }

    /// <summary>
    /// A tool of <paramref name="sections"/> sections of 1 m, its left end at e = 0, driven north from
    /// n0 to n1 as the control tick paints it: every section that is on, then the tick's end.
    /// <paramref name="on"/> says which sections paint at a northing.
    /// </summary>
    private static void DriveTool(CoverageMapService svc, int sections, double n0, double n1, Func<int, double, bool>? on = null)
    {
        var mapping = new bool[sections];
        for (double n = n0; n <= n1 + 1e-9; n += 0.02)
        {
            for (int i = 0; i < sections; i++)
            {
                bool want = on == null || on(i, n);
                var l = new Vec2(i, n);
                var r = new Vec2(i + 1, n);
                if (want && !mapping[i]) svc.StartMapping(i, l, r);
                else if (want) svc.AddCoveragePoint(i, l, r);
                else if (mapping[i]) svc.StopMapping(i);
                mapping[i] = want;
            }
            svc.FlushCoverageUpdate();
        }
    }

    [Test]
    public void Sections_painting_side_by_side_are_one_strip_with_one_mark()
    {
        // A tool of eleven 1 m sections (a bug report of 2026-12-31: a mark for each section was 26 cm
        // wide and not to be seen). AgOpenGPS paints the run as one strip and marks that.
        var svc = New();
        DriveTool(svc, 11, 0, 100);

        var marks = Marks(svc);
        Assert.That(marks, Has.Length.EqualTo(2), "at 20 m and at 80 m");
        Assert.Multiple(() =>
        {
            Assert.That(marks.Select(m => (double)m.Width), Is.All.InRange(10.99, 11.01), "the whole tool");
            Assert.That(marks.Select(m => (double)m.Easting), Is.All.InRange(5.49, 5.51), "in its middle");
            Assert.That(marks.Select(m => (double)m.Northing), Is.EqualTo(new[] { 20.0, 80 }).Within(1.1));
            Assert.That(marks.Select(m => Math.Cos(m.Heading)), Is.All.GreaterThan(0.999));
        });
    }

    [Test]
    public void A_section_off_in_the_middle_makes_two_strips()
    {
        var svc = New();
        DriveTool(svc, 11, 0, 30, on: (i, _) => i != 4);

        var marks = Marks(svc);
        Assert.That(marks, Has.Length.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(marks[0].Easting, Is.EqualTo(2).Within(0.01), "sections 1 to 4");
            Assert.That(marks[0].Width, Is.EqualTo(4).Within(0.01));
            Assert.That(marks[1].Easting, Is.EqualTo(8).Within(0.01), "sections 6 to 11");
            Assert.That(marks[1].Width, Is.EqualTo(6).Within(0.01));
        });
    }

    [Test]
    public void When_the_run_of_sections_changes_its_strips_start_again()
    {
        // All eleven for 15 m, then section 5 goes off: neither part has gone 20 m as it is, so no
        // mark yet at 20 m; each has one 20 m after the change.
        var short30 = New();
        DriveTool(short30, 11, 0, 30, on: (i, n) => i != 4 || n < 15);
        Assert.That(Marks(short30), Is.Empty);

        var svc = New();
        DriveTool(svc, 11, 0, 40, on: (i, n) => i != 4 || n < 15);
        var marks = Marks(svc);
        Assert.That(marks, Has.Length.EqualTo(2));
        Assert.That(marks.Select(m => (double)m.Northing), Is.All.InRange(34.0, 36.1));
    }

    [Test]
    public void With_a_colour_for_each_section_each_has_its_own_marks()
    {
        _store.Tool.IsSectionsNotZones = true;
        _store.Tool.IsMultiColoredSections = true;
        var svc = New();
        DriveTool(svc, 3, 0, 30);

        var marks = Marks(svc);
        Assert.That(marks, Has.Length.EqualTo(3));
        Assert.Multiple(() =>
        {
            Assert.That(marks.Select(m => (double)m.Easting), Is.EqualTo(new[] { 0.5, 1.5, 2.5 }).Within(0.01));
            Assert.That(marks.Select(m => (double)m.Width), Is.All.InRange(0.99, 1.01));
            for (int i = 0; i < 3; i++)
                Assert.That(marks[i].Rgb, Is.EqualTo(_store.Tool.GetSectionColor(i) & 0xFFFFFF), $"section {i + 1}");
        });
    }

    [Test]
    public void The_marks_are_kept_with_the_jobs_coverage()
    {
        var svc = New();
        Drive(svc, 0, 0, -150, heading: 0, metres: 300);
        var before = Marks(svc);
        svc.SaveToFile(_jobDir);

        Assert.That(File.Exists(MarksFile), Is.True);
        Assert.That(File.ReadAllLines(MarksFile)[0], Is.EqualTo("easting,northing,heading,width,color"));

        var again = New();
        again.LoadFromFile(_jobDir);
        var after = Marks(again);

        Assert.That(after, Has.Length.EqualTo(before.Length));
        for (int i = 0; i < before.Length; i++)
            Assert.Multiple(() =>
            {
                Assert.That(after[i].Easting, Is.EqualTo(before[i].Easting).Within(0.01));
                Assert.That(after[i].Northing, Is.EqualTo(before[i].Northing).Within(0.01));
                Assert.That(after[i].Heading, Is.EqualTo(before[i].Heading).Within(0.001));
                Assert.That(after[i].Width, Is.EqualTo(before[i].Width).Within(0.01));
                Assert.That(after[i].Rgb, Is.EqualTo(before[i].Rgb));
            });
    }

    [Test]
    public void Marks_made_after_a_save_are_in_the_next_one()
    {
        var svc = New();
        Drive(svc, 0, 0, -150, heading: 0, metres: 100);
        svc.SaveToFile(_jobDir);
        Drive(svc, 0, 10, -150, heading: 0, metres: 100);
        svc.SaveToFile(_jobDir);

        var again = New();
        again.LoadFromFile(_jobDir);
        Assert.That(Marks(again), Has.Length.EqualTo(4));
    }

    [Test]
    public void Clearing_the_worked_area_clears_its_marks_and_their_file()
    {
        var svc = New();
        Drive(svc, 0, 0, -150, heading: 0, metres: 300);
        svc.SaveToFile(_jobDir);
        svc.GetDirectionMarks(0, out int generation);

        svc.ClearAll();
        Assert.That(svc.GetDirectionMarks(0, out int cleared), Is.Empty);
        Assert.That(cleared, Is.Not.EqualTo(generation), "a reader that holds the old marks is told to start again");

        svc.SaveToFile(_jobDir);
        Assert.That(File.Exists(MarksFile), Is.False);
    }

    [Test]
    public void A_section_that_stays_on_through_a_clear_goes_on_getting_marks()
    {
        var svc = New();
        Drive(svc, 0, 0, -150, heading: 0, metres: 100, stop: false);
        svc.ClearAll();
        for (double n = -50; n <= 0; n += 0.02)
            svc.AddCoveragePoint(0, new Vec2(-1.5, n), new Vec2(1.5, n));

        var marks = Marks(svc);
        Assert.That(marks, Has.Length.EqualTo(1));
        Assert.That(marks[0].Northing, Is.EqualTo(-30).Within(1.1), "20 m after the clear");
    }

    [Test]
    public void Opening_another_job_replaces_the_marks()
    {
        var svc = New();
        Drive(svc, 0, 0, -150, heading: 0, metres: 300);
        svc.GetDirectionMarks(0, out int generation);

        string other = Path.Combine(_jobDir, "other");
        var made = New();
        Drive(made, 0, 50, 0, heading: 90, metres: 30);
        made.SaveToFile(other);

        svc.LoadFromFile(other);
        var marks = svc.GetDirectionMarks(0, out int loaded);
        Assert.That(marks, Has.Length.EqualTo(1));
        Assert.That(loaded, Is.Not.EqualTo(generation));
    }

    [Test]
    public void A_row_that_does_not_read_loses_that_mark_only()
    {
        var svc = New();
        Drive(svc, 0, 0, -150, heading: 0, metres: 300);
        svc.SaveToFile(_jobDir);
        var lines = File.ReadAllLines(MarksFile).ToList();
        lines[2] = "12.5,not a number,0,3,00FF00";
        lines.Add("1,2,3");
        File.WriteAllLines(MarksFile, lines);

        var again = New();
        again.LoadFromFile(_jobDir);
        Assert.That(Marks(again), Has.Length.EqualTo(4));
    }

    [Test]
    public void Only_the_marks_asked_for_are_given()
    {
        var svc = New();
        Drive(svc, 0, 0, -150, heading: 0, metres: 300);
        Assert.That(svc.GetDirectionMarks(3, out _), Has.Length.EqualTo(2));
        Assert.That(svc.GetDirectionMarks(5, out _), Is.Empty);
        Assert.That(svc.GetDirectionMarks(99, out _), Is.Empty);
    }
}
