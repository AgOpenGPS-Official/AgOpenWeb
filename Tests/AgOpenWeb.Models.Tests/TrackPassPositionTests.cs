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

    private static void Reads((int Pass, double Nudge) read, int pass, double nudge)
    {
        Assert.That(read.Pass, Is.EqualTo(pass));
        Assert.That(read.Nudge, Is.EqualTo(nudge).Within(1e-9));
    }
}
