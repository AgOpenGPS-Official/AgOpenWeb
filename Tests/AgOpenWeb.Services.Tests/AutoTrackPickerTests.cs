// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Track;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// Auto Track's choice of line (<see cref="AutoTrackPicker"/>), driven fix by fix: the tractor turned onto the next side
/// of the headland and backed into the corner, two lines nearly side by side, and what never counts. The behaviour is
/// AgOpenGPS's since its #1253.
/// </summary>
[TestFixture]
public class AutoTrackPickerTests
{
    // A tractor driven at 10 Hz past the lines, with the picker as the view model runs it.
    private sealed class Drive(List<TrackModel> tracks, TrackModel inUse, double width = 12, double offset = 0)
    {
        private readonly AutoTrackPicker _picker = new();
        public TrackModel InUse = inUse;
        public readonly List<string> Taken = new(); // each line taken, in order
        public double E, N, HeadingDeg;

        public Drive At(double e, double n, double headingDeg)
        {
            (E, N, HeadingDeg) = (e, n, headingDeg);
            return this;
        }

        public Drive Fix(double kmh, bool reverse = false)
        {
            double nudge = TrackPassPosition.Read(InUse, width).Nudge;
            var line = _picker.Pick(tracks, InUse, nudge, new(E, N, HeadingDeg * Math.PI / 180, kmh / 3.6, reverse),
                new(width, width, offset));
            if (!ReferenceEquals(line, InUse)) Taken.Add(line.Name);
            InUse = line;
            return this;
        }

        // Straight on (m, backwards when negative), or round a bend of this many degrees to the right.
        public Drive Go(double metres, double bendDeg = 0, double kmh = 6)
        {
            double step = kmh / 3.6 / 10;
            int fixes = (int)Math.Ceiling(Math.Abs(metres) / step);
            for (int i = 0; i < fixes; i++)
            {
                HeadingDeg += bendDeg / fixes;
                double h = HeadingDeg * Math.PI / 180, move = metres / fixes;
                E += Math.Sin(h) * move;
                N += Math.Cos(h) * move;
                Fix(kmh, reverse: metres < 0);
            }
            return this;
        }

        public Drive Stand(int fixes = 30)
        {
            for (int i = 0; i < fixes; i++) Fix(0);
            return this;
        }
    }

    private static TrackModel Line(string name, double ax, double ay, double bx, double by) =>
        TrackModel.FromABLine(name, new Vec3(ax, ay, 0), new Vec3(bx, by, 0));

    // A curve that runs straight, a point every 10 m (a side of the headland as it is recorded).
    private static TrackModel Side(string name, double ax, double ay, double bx, double by)
    {
        double length = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
        int n = (int)(length / 10);
        return TrackModel.FromCurve(name, Enumerable.Range(0, n + 1)
            .Select(i => new Vec3(ax + (bx - ax) * i / n, ay + (by - ay) * i / n, 0)).ToList());
    }

    // The west side of a field and the one after it, each along the fence with the field on its right, meeting at
    // (0, 300) with the next side turned this much to the right of the west one.
    private static List<TrackModel> Corner(double turnDeg, bool curves)
    {
        double h = turnDeg * Math.PI / 180;
        Func<string, double, double, double, double, TrackModel> make = curves ? Side : Line;
        return new() { make("West", 0, 0, 0, 300), make("Next", 0, 300, 300 * Math.Sin(h), 300 + 300 * Math.Cos(h)) };
    }

    [TestCase(90, true)]
    [TestCase(90, false)]
    [TestCase(50, true)]
    [TestCase(50, false)]
    public void Turned_onto_the_next_side_and_backed_into_the_corner_it_keeps_that_side(double turnDeg, bool curves)
    {
        // A 12 m implement on the first pass along the fence: the tractor 6 m from its own line all the way.
        var tracks = Corner(turnDeg, curves);
        var d = new Drive(tracks, tracks[0]).At(6, 200, 0);
        d.Go(70).Go(10, turnDeg);
        // onto the next side's first pass, then back to the fence it has left, and off again
        double h = turnDeg * Math.PI / 180;
        d.At(20 * Math.Sin(h) + 6 * Math.Cos(h), 300 + 20 * Math.Cos(h) - 6 * Math.Sin(h), turnDeg);
        d.Go(2);
        Assert.That(d.Taken, Is.EqualTo(new[] { "Next" }), "turned onto it");
        d.Stand().Go(-20).Stand().Go(60);
        Assert.That(d.Taken, Is.EqualTo(new[] { "Next" }), "backing up, standing and driving off give no other line");
    }

    [Test]
    public void Turned_onto_a_line_it_is_taken_at_once_backing_up_too()
    {
        var tracks = Corner(90, curves: false);
        var ahead = new Drive(tracks, tracks[0]).At(20, 294, 75).Fix(6);
        var askew = new Drive(tracks, tracks[0]).At(20, 294, 75).Fix(6, reverse: true);
        var back = new Drive(tracks, tracks[0]).At(20, 294, 82).Fix(6, reverse: true);
        Assert.Multiple(() =>
        {
            Assert.That(ahead.InUse.Name, Is.EqualTo("Next"), "15° off its way");
            Assert.That(askew.InUse.Name, Is.EqualTo("West"), "backing up it must be within 10°");
            Assert.That(back.InUse.Name, Is.EqualTo("Next"), "8° off its way");
        });
    }

    [Test]
    public void Of_two_lines_nearly_side_by_side_the_one_whose_pass_is_driven_is_kept()
    {
        // B is 3 m beside A, a 12 m implement on A's first pass: 6 m from A, 3 m from B.
        var tracks = new List<TrackModel> { Line("A", 0, 0, 0, 300), Line("B", 3, 0, 3, 300) };
        var d = new Drive(tracks, tracks[0]).At(6, 10, 0).Go(200);
        Assert.That(d.Taken, Is.Empty);
        // off A's pass, onto B's (9 m): B is better by 3 m
        d.At(9, 100, 0).Go(1.5);
        Assert.That(d.Taken, Is.Empty, "not before 2 m of driving");
        d.Go(2);
        Assert.That(d.Taken, Is.EqualTo(new[] { "B" }));
    }

    [Test]
    public void A_line_better_for_less_than_2_m_of_driving_is_not_taken()
    {
        var tracks = new List<TrackModel> { Line("A", 0, 0, 0, 300), Line("B", 3, 0, 3, 300) };
        var d = new Drive(tracks, tracks[0]).At(9, 10, 0).Go(1.5).At(6, 11.5, 0).Go(3).At(9, 14.5, 0).Go(1.5);
        Assert.That(d.Taken, Is.Empty, "3 m in all, but not one after the other");
    }

    [Test]
    public void Standing_or_backing_up_nothing_changes()
    {
        var tracks = new List<TrackModel> { Line("West", 0, 0, 0, 300), Line("East", 40, 0, 40, 300) };
        Assert.Multiple(() =>
        {
            Assert.That(new Drive(tracks, tracks[0]).At(34, 50, 0).Stand(100).Taken, Is.Empty);
            Assert.That(new Drive(tracks, tracks[0]).At(34, 50, 0).Go(-30).Taken, Is.Empty);
        });
    }

    [Test]
    public void Another_place_to_drive_from_is_not_driving_there()
    {
        // The tractor put somewhere else (the simulator, a jump of the receiver): 100 m are not 2 m driven beside B.
        var tracks = new List<TrackModel> { Line("West", 0, 0, 0, 300), Line("East", 36, 0, 36, 300) };
        var d = new Drive(tracks, tracks[0]).At(6, 50, 0).Go(5);
        d.At(30, 200, 0).Fix(6);
        Assert.That(d.Taken, Is.Empty);
    }

    [TestCase(29, false)] // more than 25° off the line's way
    [TestCase(24, true)]
    [TestCase(204, true)] // the other way along it
    [TestCase(90, false)]
    public void Only_a_line_the_tractor_goes_along_counts(double headingDeg, bool counts)
    {
        // West is crossed square, East is the line looked at.
        var tracks = new List<TrackModel> { Line("West", 0, 0, 100, 0), Line("East", 40, 0, 40, 300) };
        var d = new Drive(tracks, tracks[0]).At(34, 50, headingDeg);
        for (int i = 0; i < 40; i++, d.N += 0.17) d.Fix(6);
        Assert.That(d.Taken, counts ? Is.EqualTo(new[] { "East" }) : Is.Empty);
    }

    [Test]
    public void A_curve_counts_by_its_stretch_beside_the_tractor()
    {
        // North for 100 m, then east: beside its first stretch a tractor heading east crosses it.
        var bent = TrackModel.FromCurve("Bent", new() { new(0, 0, 0), new(0, 50, 0), new(0, 100, 0), new(50, 100, 0), new(100, 100, 0) });
        var far = Line("Far", 0, 166, 100, 166); // no pass of it is near either place
        var tracks = new List<TrackModel> { far, bent };
        Assert.Multiple(() =>
        {
            Assert.That(new Drive(tracks, far).At(4, 30, 90).Go(8).Taken, Is.Empty, "it only crosses it there");
            Assert.That(new Drive(tracks, far).At(30, 94, 90).Go(8).Taken, Is.EqualTo(new[] { "Bent" }));
        });
    }

    [Test]
    public void Past_an_open_curve_s_end_it_counts_for_less_the_further_the_tractor_is()
    {
        var shortSide = Side("Short", 0, 0, 0, 100);
        var other = Line("Other", 36, 0, 36, 300);
        var tracks = new List<TrackModel> { shortSide, other };
        // 6 m east is Short's first pass and Other's third.
        Assert.Multiple(() =>
        {
            Assert.That(new Drive(tracks, other).At(6, 50, 0).Go(4).Taken, Is.Empty, "both are driven alike there");
            Assert.That(new Drive(tracks, shortSide).At(8, 104, 0).Go(4).Taken, Is.Empty, "within 10 m of its end");
            Assert.That(new Drive(tracks, shortSide).At(12, 180, 0).Go(4).Taken, Is.EqualTo(new[] { "Other" }));
        });
    }

    [Test]
    public void Another_line_far_from_the_tractor_does_not_count()
    {
        // 90 m from East's line, on a pass of it and 6 m off any of West's.
        var tracks = new List<TrackModel> { Line("West", 0, 0, 0, 300), Line("East", 114, 0, 114, 300) };
        Assert.That(new Drive(tracks, tracks[0]).At(24, 50, 0).Go(10).Taken, Is.Empty);
    }

    [Test]
    public void The_nudge_and_the_tool_s_offset_are_the_pass_s()
    {
        // Two lines alike but for B's nudge of 3 m: the tractor on the pass as nudged is on B.
        var a = Line("A", 0, 0, 0, 300);
        var b = Line("B", 0, 0, 0, 300);
        (b.NudgeDistance, b.PassWidth, b.Nudge) = (3, 12, 3); // pass 0
        var tracks = new List<TrackModel> { a, b };
        Assert.Multiple(() =>
        {
            Assert.That(new Drive(tracks, a).At(9, 50, 0).Go(4).InUse.Name, Is.EqualTo("B"));
            Assert.That(new Drive(tracks, b).At(6, 50, 0).Go(4).InUse.Name, Is.EqualTo("A"));
            // an implement 3 m to the right: the tractor runs 3 m left of its pass going A to B
            Assert.That(new Drive(tracks, a, offset: 3).At(6, 50, 0).Go(4).InUse.Name, Is.EqualTo("B"));
            Assert.That(new Drive(tracks, a, offset: 3).At(3, 50, 0).Go(4).InUse.Name, Is.EqualTo("A"));
        });
    }

    [Test]
    public void Hidden_lines_recorded_paths_and_contours_never_count()
    {
        var west = Line("West", 0, 0, 0, 300);
        var hidden = Line("Hidden", 40, 0, 40, 300);
        hidden.IsVisible = false;
        var points = new List<Vec3> { new(40, 0, 0), new(40, 150, 0), new(40, 300, 0) };
        foreach (var other in new[] { hidden, TrackModel.FromRecordedPath("Path", points), TrackModel.FromContour("Contour", points) })
            Assert.That(new Drive(new() { west, other }, west).At(34, 50, 0).Go(10).Taken, Is.Empty, other.Name);
    }

    [Test]
    public void The_line_in_use_hidden_or_with_its_points_at_one_place_gives_way()
    {
        var spot = TrackModel.FromCurve("Spot", new() { new(0, 0, 0), new(0, 0, 0), new(0, 0, 0) });
        var hidden = Line("Hidden", 0, 0, 0, 300);
        hidden.IsVisible = false;
        var east = Line("East", 40, 0, 40, 300);
        Assert.Multiple(() =>
        {
            Assert.That(new Drive(new() { spot, east }, spot).At(34, 50, 0).Go(4).InUse.Name, Is.EqualTo("East"));
            Assert.That(new Drive(new() { hidden, east }, hidden).At(34, 50, 0).Go(4).InUse.Name, Is.EqualTo("East"));
        });
    }

    [Test]
    public void Along_a_line_is_within_25_degrees_of_its_way_either_way()
    {
        var line = Line("A", 0, 0, 0, 300);
        var pivot = TrackModel.FromPivot("Pivot", new Vec3(0, 0, 0), 50);
        bool Along(TrackModel t, double deg) => AutoTrackPicker.IsAlong(t, 6, 50, deg * Math.PI / 180);
        Assert.Multiple(() =>
        {
            Assert.That(new[] { 0, 24, -24, 180, 156, 204, 359 }.All(deg => Along(line, deg)), Is.True);
            Assert.That(new[] { 26, 90, 154, 270, -26 }.Any(deg => Along(line, deg)), Is.False);
            Assert.That(Along(pivot, 0) && Along(pivot, 90), Is.True, "a water pivot's pass is always the nearest");
        });
    }
}
