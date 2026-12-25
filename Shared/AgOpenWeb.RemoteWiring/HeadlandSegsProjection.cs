// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Headland;
using AgOpenWeb.RemoteServer;

namespace AgOpenWeb.RemoteWiring;

/// <summary>
/// The headland's segments as the Scene sends them: the Field Builder's list, each with its edit line (the offset
/// line and its overshoots) for the map.
///
/// <para>A segment's edit line is kept and given again until the segment's points or overshoots change. The Scene's
/// fingerprint asks for the list on every broadcast (10 Hz), and never looks at the edit lines: a headland round a
/// field was copied point by point ten times a second, twice more for each Scene sent.</para>
///
/// <para><b>Thread:</b> read by the broadcast (the Scene's fingerprint and the Scene itself) and by a new browser's
/// snapshot. The kept lines are one array, swapped whole: two readers at once may both build it, and each gets the
/// lines of the segments it read.</para>
/// </summary>
/// <param name="segments">The field's segments now (the view model's list).</param>
/// <param name="editLine">A segment's edit line, made new at each call.</param>
public sealed class HeadlandSegsProjection(Func<IReadOnlyList<HeadlandSegment>> segments, Func<HeadlandSegment, List<Vec3>> editLine)
{
    // The points' count beside their list: a segment with too few boundary points has its list emptied in place.
    private sealed record Kept(List<Vec3> Points, int Count, double StartExtension, double EndExtension, IReadOnlyList<Vec2Dto> Line)
    {
        public bool IsOf(HeadlandSegment s) => ReferenceEquals(Points, s.OffsetPoints) && Count == s.OffsetPoints.Count
            && StartExtension == s.StartExtension && EndExtension == s.EndExtension;
    }

    private volatile Kept[] _kept = Array.Empty<Kept>();

    public IReadOnlyList<HeadlandSegInfoDto> Segments()
    {
        var segs = segments();
        var before = _kept;
        var kept = new Kept[segs.Count];
        var list = new List<HeadlandSegInfoDto>(kept.Length);
        int n = 0;
        for (; n < kept.Length && n < segs.Count; n++) // the host loop may delete one meanwhile
        {
            var s = segs[n];
            kept[n] = n < before.Length && before[n].IsOf(s) ? before[n] : Project(s);
            var ends = s.BoundaryPoints;
            var endA = ends.Count > 0 ? new Vec2Dto(ends[0].Easting, ends[0].Northing) : new Vec2Dto(0, 0);
            var endB = ends.Count > 0 ? new Vec2Dto(ends[^1].Easting, ends[^1].Northing) : new Vec2Dto(0, 0);
            list.Add(new HeadlandSegInfoDto(n, s.Name, s.Type.ToString(), s.Offset, s.IsEffective, kept[n].Line, endA, endB));
        }
        if (n < kept.Length) Array.Resize(ref kept, n);
        _kept = kept;
        return list;
    }

    private Kept Project(HeadlandSegment s)
    {
        // What the line is made from is read before the line: changed meanwhile, the next look makes it again.
        var points = s.OffsetPoints;
        int count = points.Count;
        double start = s.StartExtension, end = s.EndExtension;
        var edit = editLine(s);
        var line = new List<Vec2Dto>(edit.Count);
        foreach (var p in edit) line.Add(new Vec2Dto(p.Easting, p.Northing));
        return new Kept(points, count, start, end, line);
    }
}
