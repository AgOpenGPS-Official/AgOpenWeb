// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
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
/// <para>A line is sent without the points that add nothing to it (<see cref="Drawn"/>): the service
/// gives one every few metres, straight or not, and they were nearly all of every Scene sent, one at
/// each U-turn laid out (11,094 points for the 72 lines of a 15 ha field, 70 of them straight: 87 of the frame's
/// 96 KB, and 1,080 points sent).</para>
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
            lines.Add(Drawn(line));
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

    /// <summary>How far, in metres, a point left out may lie from the line sent: what the page leaves out as it
    /// draws a line (<c>SIMPLIFY_TOL_M</c> in <c>js/map-draw.js</c>), 0.4 of a pixel at the closest zoom.</summary>
    public const double ToleranceM = 0.002;

    /// <summary>
    /// The line without the points within <see cref="ToleranceM"/> of the line joining the ones kept
    /// (Douglas-Peucker, a stack in place of recursion, so a long line can't overflow it): a straight one is its two
    /// ends, a curve keeps its shape. The first and the last point are always kept.
    /// </summary>
    internal static IReadOnlyList<Vec2Dto> Drawn(IReadOnlyList<Vec2> line)
    {
        int n = line.Count;
        var keep = new bool[n];
        keep[0] = keep[n - 1] = true;
        int kept = 2;
        var stretches = new Stack<(int From, int To)>();
        stretches.Push((0, n - 1));
        while (stretches.Count > 0)
        {
            var (from, to) = stretches.Pop();
            var a = line[from];
            double de = line[to].Easting - a.Easting, dn = line[to].Northing - a.Northing;
            double lengthSq = de * de + dn * dn;
            int furthest = -1;
            double most = ToleranceM;
            for (int i = from + 1; i < to; i++)
            {
                double e = line[i].Easting - a.Easting, north = line[i].Northing - a.Northing;
                // From the stretch itself, not the line on past its ends; a closed one (its end is its start) is a point.
                double along = lengthSq > 1e-18 ? Math.Clamp((e * de + north * dn) / lengthSq, 0, 1) : 0;
                double offE = e - along * de, offN = north - along * dn;
                double off = Math.Sqrt(offE * offE + offN * offN);
                if (off > most) { most = off; furthest = i; }
            }
            if (furthest < 0) continue;
            keep[furthest] = true;
            kept++;
            stretches.Push((from, furthest));
            stretches.Push((furthest, to));
        }

        var drawn = new List<Vec2Dto>(kept);
        for (int i = 0; i < n; i++)
            if (keep[i]) drawn.Add(new Vec2Dto(line[i].Easting, line[i].Northing));
        return drawn;
    }
}
