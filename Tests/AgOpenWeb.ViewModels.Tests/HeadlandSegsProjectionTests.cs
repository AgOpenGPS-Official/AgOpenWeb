// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Headland;
using AgOpenWeb.RemoteWiring;
using AgOpenWeb.Services.Headland;
using NUnit.Framework;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The Scene's headland segments: the list is read again at each broadcast (the fingerprint asks for it ten times a
/// second), and a segment's edit line, every point of the headland, only when the segment's line changed.
/// </summary>
[TestFixture]
public class HeadlandSegsProjectionTests
{
    private List<HeadlandSegment> _segments = null!;
    private HeadlandSegsProjection _projection = null!;
    private int _linesMade;

    [SetUp]
    public void SetUp()
    {
        _segments = new List<HeadlandSegment> { Segment("North", 80), Segment("South", 20) };
        _linesMade = 0;
        _projection = new HeadlandSegsProjection(() => _segments, s =>
        {
            _linesMade++;
            return HeadlandGeometry.BuildOffsetLineWithExtensions(s);
        });
    }

    private static HeadlandSegment Segment(string name, double n) => new()
    {
        Name = name,
        Type = HeadlandSegmentType.Line,
        Offset = 12,
        BoundaryPoints = new List<Vec3> { new(0, n + 12, 0), new(100, n + 12, 0) },
        OffsetPoints = new List<Vec3> { new(0, n, 0), new(50, n, 0), new(100, n, 0) },
        StartExtension = 10,
        EndExtension = 5,
    };

    [Test]
    public void Nothing_changed_gives_the_lines_already_made()
    {
        var first = _projection.Segments();
        var second = _projection.Segments();

        Assert.Multiple(() =>
        {
            Assert.That(_linesMade, Is.EqualTo(2), "one for each segment, once");
            Assert.That(second[0].EditLine, Is.SameAs(first[0].EditLine));
            Assert.That(second[1].EditLine, Is.SameAs(first[1].EditLine));
            Assert.That(first[0].EditLine.Select(p => (p.E, p.N)),
                Is.EqualTo(new[] { (-10.0, 80.0), (0.0, 80.0), (50.0, 80.0), (100.0, 80.0), (105.0, 80.0) }), "the overshoots at both ends");
            Assert.That((first[0].Index, first[0].Name, first[0].Type, first[0].Offset), Is.EqualTo((0, "North", "Line", 12.0)));
            Assert.That((first[0].EndA.E, first[0].EndA.N, first[0].EndB.E, first[0].EndB.N), Is.EqualTo((0.0, 92.0, 100.0, 92.0)));
        });
    }

    [Test]
    public void What_is_not_the_line_is_read_afresh_with_no_line_made_again()
    {
        _projection.Segments();

        _segments[1].Name = "By the road";
        _segments[1].IsEffective = true;
        _segments[1].BoundaryPoints = new List<Vec3> { new(1, 30, 0), new(99, 31, 0) };
        var south = _projection.Segments()[1];

        Assert.Multiple(() =>
        {
            Assert.That((south.Name, south.Effective), Is.EqualTo(("By the road", true)));
            Assert.That((south.EndA.E, south.EndB.N), Is.EqualTo((1.0, 31.0)));
            Assert.That(_linesMade, Is.EqualTo(2));
        });
    }

    [Test]
    public void A_line_moved_an_overshoot_changed_or_its_points_emptied_makes_that_line_again()
    {
        var north = _projection.Segments()[0].EditLine;

        _segments[1].OffsetPoints = new List<Vec3> { new(0, 25, 0), new(100, 25, 0) };
        Assert.That(_projection.Segments()[1].EditLine[1].N, Is.EqualTo(25), "another offset");
        _segments[1].EndExtension = 0;
        Assert.That(_projection.Segments()[1].EditLine[^1].E, Is.EqualTo(100), "no overshoot at its end");
        _segments[1].StartExtension = 3;
        Assert.That(_projection.Segments()[1].EditLine[0].E, Is.EqualTo(-3));
        _segments[1].OffsetPoints.Clear(); // as the builder does with too few boundary points
        Assert.That(_projection.Segments()[1].EditLine, Is.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(_projection.Segments()[0].EditLine, Is.SameAs(north), "the other segment's is kept");
            Assert.That(_linesMade, Is.EqualTo(6));
        });
    }

    [Test]
    public void Segments_added_deleted_or_of_another_field_are_the_ones_given()
    {
        _projection.Segments();

        _segments.RemoveAt(0);
        Assert.That(_projection.Segments().Select(s => (s.Index, s.Name, s.EditLine[1].N)), Is.EqualTo(new[] { (0, "South", 20.0) }));
        _segments.Add(Segment("East", 50));
        Assert.That(_projection.Segments().Select(s => (s.Index, s.Name, s.EditLine[1].N)),
            Is.EqualTo(new[] { (0, "South", 20.0), (1, "East", 50.0) }));
        _segments = new List<HeadlandSegment>(); // the field closed
        Assert.That(_projection.Segments(), Is.Empty);
        _segments = new List<HeadlandSegment> { Segment("Another field", 7) };
        Assert.That(_projection.Segments().Single().EditLine[1].N, Is.EqualTo(7));
    }
}
