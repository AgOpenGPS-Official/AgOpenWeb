// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models.Track;

/// <summary>
/// The pass a track was left on and its nudge, kept between sessions as one number,
/// <see cref="Track.NudgeDistance"/>: the pass times the pass width (the implement's width less its overlap) plus the
/// nudge. Read with another width than it was counted in, the remainder is not the nudge: a track left on pass -16
/// with an 8 m boom (-128 m), opened with a 3 m drill, read as pass -43 and a nudge of +1 m that nobody made, and every
/// pass of the day ran 1 m right of the line (a tester's field, 3 Dec 2026). So the width is kept beside it
/// (<see cref="Track.PassWidth"/>) and the number is read in that width: with another implement the nudge stays what it
/// was, and the pass is the one of the new width nearest where the old one ran (guidance then takes the pass nearest
/// the tractor, as before). The nudge is kept beside the number too (<see cref="Track.Nudge"/>): one number cannot hold a
/// nudge of half a pass or more (<see cref="Split"/>). A track with no width kept (a file from before it, an AgOpenGPS
/// or ISOXML import) is read in the width in use, as before. AgOpenGPS keeps only the nudge on a track (<c>CTrk.nudgeDistance</c>, added to by
/// <c>CTrack.NudgeTrack</c>) and finds the pass from where the tractor is (<c>CABLine.BuildCurrentABLineList</c>), so its
/// nudge never depends on the width; keeping the pass worked in the same number is AgOpenWeb's.
/// </summary>
public static class TrackPassPosition
{
    /// <summary>A pass width under this is no width (no implement set up): pass 0, no nudge.</summary>
    public const double MinWidth = 0.1;

    /// <summary>A width or a nudge kept is under this (m), either way: a larger one is a number typed wrong.</summary>
    public const double MaxKept = 1000;

    /// <summary>A width kept beside the number (<see cref="Track.PassWidth"/>, <c>passWidth</c> in the field file):
    /// over <see cref="MinWidth"/> and under <see cref="MaxKept"/>. One rule for what is kept, written and read.</summary>
    public static bool IsKeptWidth(double width) => width > MinWidth && width < MaxKept;

    /// <summary>A nudge kept beside the number (<see cref="Track.Nudge"/>, <c>nudge</c> in the field file): a finite
    /// number under <see cref="MaxKept"/> either way, kept only with a width (<see cref="IsKeptWidth"/>).</summary>
    public static bool IsKeptNudge(double nudge) => double.IsFinite(nudge) && Math.Abs(nudge) < MaxKept;

    /// <summary>The pass and the nudge the track was left on, the pass in passes of
    /// <paramref name="widthMinusOverlap"/> (the width in use).</summary>
    public static (int Pass, double Nudge) Read(Track track, double widthMinusOverlap)
    {
        if (widthMinusOverlap <= MinWidth) return (0, 0);
        double counted = IsKeptWidth(track.PassWidth) ? track.PassWidth : widthMinusOverlap;
        var (pass, nudge) = Split(track, counted);
        if (Math.Abs(counted - widthMinusOverlap) < 1e-6) return (pass, nudge);
        double ran = PassGeometry.Offset(track, pass, counted);
        return (PassGeometry.Nearest(track, ran, widthMinusOverlap), nudge);
    }

    /// <summary>How near a whole number of passes the number must be, less the nudge kept, to be read with it (m).</summary>
    public const double WholePassesWithin = 0.001;

    /// <summary>
    /// The pass and the nudge the track's number holds, in passes of <paramref name="counted"/>. With the nudge kept
    /// beside it (<see cref="Track.Nudge"/>), that nudge: one number cannot tell a nudge of half a pass or more from
    /// the nudge the other way on the next pass (pass 1 and +4 m with an 8 m boom is 12 m, as is pass 2 and -4 m), the
    /// same lines with that implement and lines 1 m apart with a 3 m drill. The nudge window's half a tool and snap to
    /// pivot, and a few snap-distance nudges, make such nudges. Only while the number is a whole number of passes from
    /// it: a number written without it (a program that does not know the key) is read as before.
    /// </summary>
    private static (int Pass, double Nudge) Split(Track track, double counted)
    {
        if (IsKeptWidth(track.PassWidth) && track.Nudge is double kept && IsKeptNudge(kept))
        {
            int whole = (int)Math.Round((track.NudgeDistance - kept) / counted);
            if (Math.Abs(track.NudgeDistance - kept - whole * counted) < WholePassesWithin) return (whole, kept);
        }
        int pass = (int)Math.Round(track.NudgeDistance / counted);
        return (pass, track.NudgeDistance - pass * counted);
    }

    /// <summary>What a track keeps of where it was left: its number (<see cref="Track.NudgeDistance"/>), the width
    /// it was counted in (<see cref="Track.PassWidth"/>) and the nudge (<see cref="Track.Nudge"/>), to be set on it
    /// together. The functions below only work them out: a model holds no behaviour but pure helpers.</summary>
    public readonly record struct Kept(double NudgeDistance, double PassWidth, double? Nudge);

    /// <summary>A track left on <paramref name="pass"/> with <paramref name="nudge"/>, in passes of
    /// <paramref name="widthMinusOverlap"/>, as a save keeps it. The width and the nudge are kept only as the field
    /// file keeps them (<see cref="IsKeptWidth"/>, <see cref="IsKeptNudge"/>), so the track reads the same before a
    /// save and after it is opened again. With no width (no implement set up) no nudge is kept beside the number: there
    /// are no passes to tell it from.</summary>
    public static Kept Keep(int pass, double nudge, double widthMinusOverlap)
    {
        bool width = IsKeptWidth(widthMinusOverlap);
        return new(pass * widthMinusOverlap + nudge, width ? widthMinusOverlap : 0, width && IsKeptNudge(nudge) ? nudge : null);
    }

    /// <summary>What <paramref name="track"/> keeps of the pass and nudge it is driven on, from the GPS cycle's mirror
    /// (<paramref name="mirror"/>, <c>State.Guidance</c>), in passes of <paramref name="widthMinusOverlap"/>; none while
    /// the mirror is another track's: right after a track is chosen it holds the last one's until the next cycle (#107).</summary>
    public static Kept? Driven(Track? track, State.GuidanceState mirror, double widthMinusOverlap) =>
        track != null && ReferenceEquals(mirror.ActiveTrack, track) ? Keep(mirror.HowManyPathsAway, mirror.NudgeOffset, widthMinusOverlap) : null;

    /// <summary>The nudge reset: pass 0 and no nudge, the width the track was counted in kept.</summary>
    public static Kept Reset(Track track)
    {
        bool width = IsKeptWidth(track.PassWidth);
        return new(0, width ? track.PassWidth : 0, width ? 0 : null);
    }

    /// <summary>
    /// A and B swapped: "right of the line" flips with the direction, so pass n is pass <paramref name="mirror"/> - n
    /// (-n - 1, as pass n is n + ½ widths out; -n on a boundary-follow track) and the nudge is the other way, in passes
    /// of <paramref name="widthMinusOverlap"/> (the width the track was counted in, else the one in use). With no
    /// width (no implement set up, none kept) the number is mirrored as a distance, with no pass to step over (a width
    /// under <see cref="MinWidth"/> or one not kept, <see cref="IsKeptWidth"/>, counts as none), and no nudge is kept: it is not
    /// split by a width that is none.
    /// </summary>
    public static Kept Mirror(Track track, int mirror, double widthMinusOverlap)
    {
        if (!IsKeptWidth(widthMinusOverlap))
            return new(0.0 - track.NudgeDistance, 0, null); // 0 - x: no "-0" in the file
        var (pass, nudge) = Split(track, widthMinusOverlap);
        return Keep(mirror - pass, 0.0 - nudge, widthMinusOverlap); // 0 - x: no "-0" in the file
    }
}
