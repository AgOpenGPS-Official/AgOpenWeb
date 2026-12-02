// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>Where a U-turn hands over to the line of the pass it is for.</summary>
public static class TurnLanding
{
    /// <summary>
    /// Does the turn hand over to the line it is for beyond either end of that line? Nothing is steered there:
    /// AutoSteer goes off at once ("past end of curve") or the tractor takes the nearest pass. A
    /// pass ends short of the turn where its line stops in the field: the inner passes of an open
    /// curve whose ends face each other, whose two ends meet in a V, each further back than the
    /// last (#694: a turn skipping two rows, built at the end of the pass it left, came out 18 m
    /// past the end of the pass it was for). An AB line and a curve's run-on (200 m past an end that
    /// is not A or B) are never passed.
    /// <para>
    /// A hand-over short of the end the line is then driven from is not past it: behind that end and
    /// the turn ending into the line, the tractor drives on to where the line begins and is steered
    /// along it (<see cref="EntersFrom"/>). It is how a turn into the corner left out of a
    /// boundary curve lands when the corner is the headland: built in the strip past A, it hands
    /// over before the next pass's line begins, as every pass's line ends at the curve's end (a
    /// 16 m implement, 2026-11-30: every turn there was refused and AutoSteer went off past the end
    /// of the pass).
    /// </para>
    /// </summary>
    public static bool PastLineEnd(List<Vec3> path, Models.Track.Track? next)
    {
        // An AB line's next pass is its A and B only, and guidance runs on past them: curves only.
        if (next == null || next.Points.Count <= 2 || next.IsClosed || path.Count == 0) return false;
        // Where the turn hands over to the line: the arc's last few metres are not driven
        // (EarlyCompletionLookahead), and a little more for the steering to settle on the line.
        double back = 0;
        int k = path.Count - 1;
        while (k > 0 && back < HandOverCheckM)
        {
            double sE = path[k].Easting - path[k - 1].Easting, sN = path[k].Northing - path[k - 1].Northing;
            back += Math.Sqrt(sE * sE + sN * sN);
            k--;
        }
        var end = path[k];
        // The way the turn leaves the tractor: its last stretch.
        int k2 = Math.Max(0, path.Count - 3);
        double hE = path[^1].Easting - path[k2].Easting, hN = path[^1].Northing - path[k2].Northing;
        var line = next.Points;
        // The nearest point of the line to where the turn ends: past an end when it is that end
        // itself, more than the tolerance away (in the line, it is abreast of the turn's end).
        double best = double.MaxValue;
        bool atEnd = false, atStart = false;
        for (int i = 1; i < line.Count; i++)
        {
            var a = line[i - 1];
            var b = line[i];
            double sE = b.Easting - a.Easting, sN = b.Northing - a.Northing, l2 = sE * sE + sN * sN;
            double t = l2 < 1e-12 ? 0 : ((end.Easting - a.Easting) * sE + (end.Northing - a.Northing) * sN) / l2;
            bool beforeStart = i == 1 && t < 0, pastLast = i == line.Count - 1 && t > 1;
            t = Math.Clamp(t, 0, 1);
            double dE = a.Easting + sE * t - end.Easting, dN = a.Northing + sN * t - end.Northing;
            double d = dE * dE + dN * dN;
            if (d < best) { best = d; atEnd = beforeStart || pastLast; atStart = beforeStart; }
        }
        if (!atEnd || Math.Sqrt(best) <= LandingPastEndToleranceM) return false;
        return !EntersFrom(line, atStart, end, hE, hN);
    }

    /// <summary>
    /// <paramref name="p"/> lies behind the line's first point (<paramref name="atStart"/>) or its
    /// last, more behind it than to its side (the end is ahead of the tractor, not beside it), and
    /// the turn ends (<paramref name="hE"/>, <paramref name="hN"/>) going into the line within 30°
    /// of its way there: the tractor is short of where the line begins, the way it drives, not past
    /// it. A turn that crosses the line's end sideways is past it (#694, the turn skipping two rows:
    /// 4 m beside the end, 1 m behind it, leaving at 84° to the line).
    /// </summary>
    private static bool EntersFrom(List<Vec3> line, bool atStart, Vec3 p, double hE, double hN)
    {
        // The line's way into itself from that end, over its first couple of metres.
        var e = atStart ? line[0] : line[^1];
        double iE = 0, iN = 0;
        for (int j = 1; j < line.Count; j++)
        {
            var q = atStart ? line[j] : line[^(j + 1)];
            iE = q.Easting - e.Easting;
            iN = q.Northing - e.Northing;
            if (iE * iE + iN * iN >= EntryDirectionM * EntryDirectionM) break;
        }
        double il = Math.Sqrt(iE * iE + iN * iN), hl = Math.Sqrt(hE * hE + hN * hN);
        if (il < 1e-9 || hl < 1e-9) return false;
        iE /= il; iN /= il;
        double pE = p.Easting - e.Easting, pN = p.Northing - e.Northing;
        double along = pE * iE + pN * iN;           // < 0: behind the end
        double aside = Math.Abs(pE * iN - pN * iE); // off the line run on from it
        double heading = (hE * iE + hN * iN) / hl;  // 1: the turn ends going straight into the line
        return along < 0 && aside <= -along && heading >= MinEntryCos;
    }

    /// <summary>How far into the line its direction at an end is taken over.</summary>
    private const double EntryDirectionM = 2.0;

    /// <summary>The turn ends within 30° of the line's way at its end.</summary>
    private static readonly double MinEntryCos = Math.Cos(30 * Math.PI / 180);

    /// <summary>A turn's end this far past its line's end is the line's own point spacing.</summary>
    public const double LandingPastEndToleranceM = 1.0;

    /// <summary>How far back from the turn's end its hand-over to the line is checked: the 4 m of
    /// arc not driven (<c>EarlyCompletionLookahead</c>) and 2 m to settle.</summary>
    public const double HandOverCheckM = 6.0;
}
