// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>
/// A track's pass and nudge, kept as one number, are read in the pass width they were counted in. A
/// tester's track was left on pass -16 with an 8 m boom and opened with a 3 m drill: read in 3 m it was pass -43
/// and a nudge of +1 m nobody made, and the day's passes ran 1 m right of the line (3 Dec 2026).
/// </summary>
[TestFixture]
public class TrackPassPositionTests
{
    private static Track.Track Line(double nudgeDistance, double passWidth, bool followBoundary = false)
    {
        var t = Track.Track.FromABLine("A+ 15:45", new Vec3(0, 0, 0), new Vec3(0, 100, 0));
        t.NudgeDistance = nudgeDistance;
        t.PassWidth = passWidth;
        t.NoPassOffset = followBoundary;
        return t;
    }

    [Test]
    public void A_track_left_with_an_8_m_boom_has_no_nudge_with_a_3_m_drill()
    {
        var (pass, nudge) = TrackPassPosition.Read(Line(-128, 8), 3);

        Assert.That(nudge, Is.EqualTo(0).Within(1e-9), "read in 3 m it was +1 m: -128 = -43 x 3 + 1");
        // pass -16 of 8 m ran 124 m left of the line; the 3 m pass nearest it is -42 (124.5 m)
        Assert.That(pass, Is.EqualTo(-42));
        Assert.That(PassGeometry.Offset(Line(0, 0), pass, 3), Is.EqualTo(-124.5).Within(1e-9));
    }

    [Test]
    public void The_nudge_the_operator_made_stays_with_another_implement()
    {
        var (pass, nudge) = TrackPassPosition.Read(Line(-16 * 8 + 0.25, 8), 3);
        Assert.That(nudge, Is.EqualTo(0.25).Within(1e-9));
        Assert.That(pass, Is.EqualTo(-42));

        (pass, nudge) = TrackPassPosition.Read(Line(5 * 3 - 0.4, 3), 8);
        Assert.That(nudge, Is.EqualTo(-0.4).Within(1e-9));
        Assert.That(pass, Is.EqualTo(2), "pass 5 of 3 m ran 16.5 m right; 8 m pass 2 runs at 20, pass 1 at 12: 2 is nearer");
    }

    [Test]
    public void With_the_same_implement_it_reads_as_it_always_did()
    {
        Reads(TrackPassPosition.Read(Line(-16 * 8 + 0.3, 8), 8), -16, 0.3);
        Reads(TrackPassPosition.Read(Line(7 * 3.2 - 0.1, 3.2), 3.2), 7, -0.1);
    }

    [Test]
    public void A_track_with_no_width_kept_is_read_in_the_width_in_use_as_before()
    {
        // saved before the width was kept: -149 with the drill is pass -50 and the +1 m already in it
        Reads(TrackPassPosition.Read(Line(-149, 0), 3), -50, 1.0);
        // an AgOpenGPS track keeps its nudge only: any width reads it
        Reads(TrackPassPosition.Read(Line(0.35, 0), 6), 0, 0.35);
    }

    [Test]
    public void A_boundary_follow_track_has_no_half_width_and_maps_its_pass_the_same_way()
    {
        var (pass, nudge) = TrackPassPosition.Read(Line(3 * 8, 8, followBoundary: true), 3);
        Assert.That(nudge, Is.EqualTo(0).Within(1e-9));
        Assert.That(pass, Is.EqualTo(8), "24 m from the line is 3 m pass 8 when passes start on the line");
    }

    [Test]
    public void No_implement_width_is_pass_0_and_no_nudge()
    {
        Reads(TrackPassPosition.Read(Line(-128, 8), 0), 0, 0.0);
        Reads(TrackPassPosition.Read(Line(-128, 8), TrackPassPosition.MinWidth), 0, 0.0);
    }

    // A nudge of half a pass or more (the nudge window's half a tool, snap to pivot): one number cannot tell it from
    // the nudge the other way on the next pass, so the nudge is kept beside it.
    [TestCase(1, 4.0)]   // half a pass: 12 m, which Math.Round read as pass 2 and -4 m
    [TestCase(2, 5.0)]   // more than half: 21 m, pass 3 and -3 m
    [TestCase(-3, -6.5)]
    public void A_nudge_of_half_a_pass_or_more_is_kept_with_another_implement(int pass, double nudge)
    {
        var line = Line(0, 0);
        Put(line, TrackPassPosition.Keep(pass, nudge, 8));

        Assert.That(line.NudgeDistance, Is.EqualTo(pass * 8 + nudge).Within(1e-9), "the number other programs read");
        Reads(TrackPassPosition.Read(line, 8), pass, nudge);
        Assert.That(TrackPassPosition.Read(line, 3).Nudge, Is.EqualTo(nudge).Within(1e-9),
            "with a 3 m drill the nudge made, not the one of the next pass (lines 1 to 2 m apart)");
    }

    [Test]
    public void A_number_written_without_its_nudge_is_read_as_before()
    {
        var line = Line(0, 0);
        Put(line, TrackPassPosition.Keep(2, 0.3, 8));
        line.NudgeDistance = 3 * 8 - 0.2; // another program moved the line and left the nudge as it was
        Reads(TrackPassPosition.Read(line, 8), 3, -0.2);

        Put(line, TrackPassPosition.Reset(line));
        Reads(TrackPassPosition.Read(line, 8), 0, 0.0);
        Reads(TrackPassPosition.Read(line, 3), 1, 0.0); // pass 0 of 8 m ran 4 m out: the 3 m pass nearest it
    }

    [Test]
    public void A_and_B_swapped_mirror_the_pass_and_the_nudge_kept()
    {
        var line = Line(0, 0);
        Put(line, TrackPassPosition.Keep(2, 5.0, 8));
        Put(line, TrackPassPosition.Mirror(line, -1, 8));
        Reads(TrackPassPosition.Read(line, 8), -3, -5.0);
        Assert.That(line.NudgeDistance, Is.EqualTo(-21 - 8).Within(1e-9), "as before: -nudgeDistance - one pass");

        var boundary = Line(0, 0, followBoundary: true);
        Put(boundary, TrackPassPosition.Keep(2, 4.0, 8));
        Put(boundary, TrackPassPosition.Mirror(boundary, 0, 8));
        Reads(TrackPassPosition.Read(boundary, 8), -2, -4.0);
    }

    [TestCase(0.0)]
    [TestCase(0.05)]   // under MinWidth: no implement set up
    [TestCase(1500.0)] // a width not kept (MaxKept): a number typed wrong
    public void A_and_B_swapped_with_no_width_mirror_the_distance_and_keep_no_nudge(double width)
    {
        // A track with no width kept, swapped with no implement set up: the number is mirrored as a distance, with no
        // pass to step over (a width under MinWidth is none, as Read counts it), never split by a width that is none,
        // and no nudge or width is kept with it.
        var line = Line(5.0, 0);
        line.Nudge = 5.0;
        Assert.That(TrackPassPosition.Mirror(line, -1, width), Is.EqualTo(new TrackPassPosition.Kept(-5.0, 0, null)));
        Assert.That(TrackPassPosition.Keep(3, 0.2, width), Is.EqualTo(new TrackPassPosition.Kept(3 * width + 0.2, 0, null)),
            "nor kept by a save with no width");
    }

    [Test]
    public void What_is_kept_is_what_the_field_file_keeps()
    {
        // The width and the nudge kept beside the number follow the field file's rule (written and read the same), so a
        // track reads the same before a save and once its field is opened again.
        Assert.That(TrackPassPosition.Keep(1, 1000, 8), Is.EqualTo(new TrackPassPosition.Kept(1008, 8, null)), "a nudge of a kilometre");
        Assert.That(TrackPassPosition.Keep(1, 0.3, 1500), Is.EqualTo(new TrackPassPosition.Kept(1500.3, 0, null)), "a width of 1.5 km");
        var narrow = Line(0.2, 0.05);
        narrow.Nudge = 0.2;
        Assert.That(TrackPassPosition.Reset(narrow), Is.EqualTo(new TrackPassPosition.Kept(0, 0, null)), "a width under MinWidth");
        Assert.That(new[] { 0.1, 0.11, 999.9, 1000 }.Select(TrackPassPosition.IsKeptWidth), Is.EqualTo(new[] { false, true, true, false }));
        Assert.That(new[] { -999.9, 1000, double.NaN, double.PositiveInfinity }.Select(TrackPassPosition.IsKeptNudge),
            Is.EqualTo(new[] { true, false, false, false }));
    }

    [Test]
    public void The_helpers_work_out_what_to_keep_and_leave_the_track_as_it_was()
    {
        var line = Line(12, 8);
        line.Nudge = 4.0;
        Assert.That(TrackPassPosition.Mirror(line, -1, 8), Is.EqualTo(new TrackPassPosition.Kept(-20, 8, -4.0)));
        Assert.That(TrackPassPosition.Reset(line), Is.EqualTo(new TrackPassPosition.Kept(0, 8, 0)));
        Assert.That((line.NudgeDistance, line.PassWidth, line.Nudge), Is.EqualTo((12.0, 8.0, (double?)4.0)),
            "the caller sets the three together on the track");
    }

    /// <summary>What a helper worked out, set on the track as the view model sets it.</summary>
    private static void Put(Track.Track track, TrackPassPosition.Kept kept) =>
        (track.NudgeDistance, track.PassWidth, track.Nudge) = kept;

    private static void Reads((int Pass, double Nudge) read, int pass, double nudge)
    {
        Assert.That(read.Pass, Is.EqualTo(pass));
        Assert.That(read.Nudge, Is.EqualTo(nudge).Within(1e-9));
    }
}
