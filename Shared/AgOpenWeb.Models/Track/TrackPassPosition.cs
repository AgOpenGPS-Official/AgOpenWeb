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
/// the tractor, as before). A track with no width kept (a file from before it, an AgOpenGPS or ISOXML import) is read
/// in the width in use, as before. AgOpenGPS keeps only the nudge on a track (<c>CTrk.nudgeDistance</c>, added to by
/// <c>CTrack.NudgeTrack</c>) and finds the pass from where the tractor is (<c>CABLine.BuildCurrentABLineList</c>), so its
/// nudge never depends on the width; keeping the pass worked in the same number is AgOpenWeb's.
/// </summary>
public static class TrackPassPosition
{
    /// <summary>A pass width under this is no width (no implement set up): pass 0, no nudge.</summary>
    public const double MinWidth = 0.1;

    /// <summary>The pass and the nudge the track was left on, the pass in passes of
    /// <paramref name="widthMinusOverlap"/> (the width in use).</summary>
    public static (int Pass, double Nudge) Read(Track track, double widthMinusOverlap)
    {
        if (widthMinusOverlap <= MinWidth) return (0, 0);
        double counted = track.PassWidth > MinWidth ? track.PassWidth : widthMinusOverlap;
        int pass = (int)Math.Round(track.NudgeDistance / counted);
        double nudge = track.NudgeDistance - pass * counted;
        if (Math.Abs(counted - widthMinusOverlap) < 1e-6) return (pass, nudge);
        double ran = PassGeometry.Offset(track, pass, counted);
        return (PassGeometry.Nearest(track, ran, widthMinusOverlap), nudge);
    }
}
