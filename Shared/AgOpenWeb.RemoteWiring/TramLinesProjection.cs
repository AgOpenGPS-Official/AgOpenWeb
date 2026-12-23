// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.RemoteServer;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.RemoteWiring;

/// <summary>
/// The tram lines as the Scene sends them: the lines the display mode shows (#111), each as a list
/// of <see cref="Vec2Dto"/>. AgOpenGPS draws four collections (the outer and inner boundary tracks,
/// the parallel lines and the boundary-extra passes); all four are gathered here.
///
/// <para>The projection is kept and given again until the lines or the mode change. The Scene's
/// fingerprint asks for it on every broadcast (10 Hz) to count the lines; on a large field with an
/// AB line selected that was every tram line copied ten times a second, tram on or off, and on a
/// CM4 the garbage it made held up the 100 Hz control tick (78 Hz with the field open). The tram
/// service never changes a list it has published (a rebuild swaps in new ones, see
/// <c>TramLineService</c>), so the same four lists and the same mode give the same lines.</para>
///
/// <para><b>Thread:</b> read by the broadcast (the Scene's fingerprint and the Scene itself) and by a
/// new browser's snapshot. The kept projection is one reference, swapped whole: two readers at once
/// may both build it, and each gets lines that match the lists they read.</para>
/// </summary>
public sealed class TramLinesProjection(ITramLineService tram, TramConfig config)
{
    private sealed record Kept(
        IReadOnlyList<Vec2> Outer, IReadOnlyList<Vec2> Inner,
        IReadOnlyList<IReadOnlyList<Vec2>> Extra, IReadOnlyList<IReadOnlyList<Vec2>> Parallel,
        TramDisplayMode Mode, IReadOnlyList<IReadOnlyList<Vec2Dto>> Lines);

    private volatile Kept? _kept;

    public IReadOnlyList<IReadOnlyList<Vec2Dto>> Lines()
    {
        var outer = tram.OuterBoundaryTrack;
        var inner = tram.InnerBoundaryTrack;
        var extra = tram.BoundaryExtraLines;
        var parallel = tram.ParallelTramLines;
        var mode = config.DisplayMode;
        var kept = _kept;
        if (kept is not null && kept.Mode == mode
            && ReferenceEquals(kept.Outer, outer) && ReferenceEquals(kept.Inner, inner)
            && ReferenceEquals(kept.Extra, extra) && ReferenceEquals(kept.Parallel, parallel))
            return kept.Lines;

        var lines = new List<IReadOnlyList<Vec2Dto>>();
        void Add(IReadOnlyList<Vec2>? line)
        {
            if (line == null || line.Count < 2) return;
            var pl = new List<Vec2Dto>(line.Count);
            foreach (var p in line) pl.Add(new Vec2Dto(p.Easting, p.Northing));
            lines.Add(pl);
        }
        // Display mode (#111): All, Lines only (parallel) or Outer only (boundary tracks), as
        // AgOpenGPS's tram.displayMode. Off is gated in the page.
        if (mode != TramDisplayMode.LinesOnly)
        {
            Add(outer);
            Add(inner);
            foreach (var line in extra) Add(line);
        }
        if (mode != TramDisplayMode.OuterOnly)
            foreach (var line in parallel) Add(line);

        _kept = new Kept(outer, inner, extra, parallel, mode, lines);
        return lines;
    }
}
