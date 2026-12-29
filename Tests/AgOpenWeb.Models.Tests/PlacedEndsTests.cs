// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Models.Tests;

/// <summary>
/// Where the operator put a line's A and B, kept beside its points, which run on past them (#1292): the letters on the map
/// stay there whatever is done with the line, as AgOpenGPS's <c>ptA</c> and <c>ptB</c>.
/// </summary>
[TestFixture]
public class PlacedEndsTests
{
    // Made from (0, 0) north to (0, 40), round to (30, 40), and run on 20 m before A and 50 m past B.
    private static TrackModel Line() => new TrackModel
    {
        Name = "L", Type = TrackType.Curve,
        Points = [new(0, -20, 0), new(0, -10, 0), new(0, 0, 0), new(0, 40, 0), new(30, 40, 0), new(60, 40, 0), new(80, 40, 0)],
    }.PlacedAt(new Vec3(0, 0, 0), new Vec3(30, 40, 0));

    private static void At(TrackModel line, Vec2 a, Vec2 b, string why)
    {
        var letters = PlacedEnds.OnLine(line);
        Assert.That(letters, Is.Not.Null, why);
        Assert.That(GeometryMath.Distance(letters!.Value.A, a), Is.LessThan(1e-6), why + ": A");
        Assert.That(GeometryMath.Distance(letters.Value.B, b), Is.LessThan(1e-6), why + ": B");
    }

    [Test]
    public void The_letters_are_where_A_and_B_were_put()
    {
        At(Line(), new(0, 0), new(30, 40), "as made");
        var driven = Line().PlacedAt(new Vec3(0.3, 5, 0), new Vec3(40, 39.5, 0));
        At(driven, new(0, 5), new(40, 40), "put a little beside the line: the place on it nearest each");
    }

    [Test]
    public void Turned_round_they_change_places()
    {
        var line = Line();
        line.Points.Reverse();
        line.Placed = line.Placed!.Swapped();
        At(line, new(30, 40), new(0, 0), "A and B swapped");
    }

    [Test]
    public void The_line_made_longer_or_shorter_leaves_them_until_it_is_cut_back_past_one()
    {
        var line = Line();
        At(line.WithPoints([new(0, -70, 0), .. line.Points]), new(0, 0), new(30, 40), "50 m longer at A");
        At(line.WithPoints([.. line.Points[..^1], new(70, 40, 0)]), new(0, 0), new(30, 40), "10 m shorter at B");
        At(line.WithPoints([.. line.Points[..4], new(10, 40, 0)]), new(0, 0), new(10, 40), "cut back past B: B at the line's end");
    }

    [Test]
    public void The_line_moved_to_the_side_takes_them_with_it()
    {
        var line = Line();
        At(line.WithPoints([.. line.Points.Select(p => new Vec3(p.Easting + (p.Easting < 1 ? 2 : 0), p.Northing - (p.Easting >= 1 || p.Northing > 39 ? 2 : 0), 0))]),
            new(2, 0), new(30, 38), "2 m to the right");
    }

    [Test]
    public void An_end_moved_in_the_editor_is_where_it_was_put_and_the_other_keeps_its_letter()
    {
        var line = Line();
        List<Vec3> endMoved = [.. line.Points[..^1], new(75, 60, 0)];
        var edited = line.WithPoints(endMoved);
        edited.Placed = line.Placed!.Reshaped(line.Points, endMoved);
        At(edited, new(0, 0), new(75, 60), "the end at B moved");

        List<Vec3> middleMoved = [.. line.Points[..3], new(5, 45, 0), .. line.Points[4..]];
        Assert.That(line.Placed.Reshaped(line.Points, middleMoved), Is.EqualTo(line.Placed), "a point in the middle moved: both as they were");
    }

    [Test]
    public void A_line_without_them_a_closed_one_and_one_they_say_nothing_of_have_their_letters_at_their_ends()
    {
        var before = Line();
        before.Placed = null;
        var lap = Line();
        lap.IsClosed = true;
        var elsewhere = Line();
        elsewhere.Points = [new(100, 100, 0), new(200, 100, 0)];
        Assert.Multiple(() =>
        {
            Assert.That(PlacedEnds.OnLine(before), Is.Null, "a track saved before they were kept");
            Assert.That(PlacedEnds.OnLine(lap), Is.Null, "closed");
            Assert.That(PlacedEnds.OnLine(elsewhere), Is.Null, "both nearest the same end of the line");
            Assert.That(PlacedEnds.OnLine(Line().PlacedAt(new Vec3(30, 40, 0), new Vec3(0, 0, 0))), Is.Null, "B before A");
            Assert.That(new PlacedEnds(new Vec2(1, 1), new Vec2(1, 1)).IsKept, Is.False, "one place");
            Assert.That(new PlacedEnds(new Vec2(double.NaN, 1), new Vec2(1, 1)).IsKept, Is.False);
            Assert.That(new PlacedEnds(new Vec2(1, 1), new Vec2(double.PositiveInfinity, 1)).IsKept, Is.False);
        });
    }
}
