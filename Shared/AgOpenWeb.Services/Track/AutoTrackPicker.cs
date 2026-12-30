// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Track;

/// <summary>Where the tractor is as Auto Track looks: its pivot (m), the way it faces (rad), its speed (m/s, the sign
/// does not matter) and whether it goes backwards.</summary>
public readonly record struct AutoTrackFix(double Easting, double Northing, double HeadingRad, double SpeedMps, bool IsReverse);

/// <summary>The implement Auto Track counts the passes with: the pass width (its width less the overlap), its whole
/// width and its offset (+ right of the tractor), all in metres.</summary>
public readonly record struct AutoTrackTool(double WidthMinusOverlap, double Width, double Offset);

/// <summary>
/// Auto Track: which of the field's lines the tractor is on, looked at while AutoSteer is off. The behaviour is
/// AgOpenGPS's since its #1253 (CTrack.UpdateAutoTrack). Before that, the line nearest the front of the tractor within
/// 57° was taken, looked at at 1 Hz, whatever the tractor did, and a corner of the headland was where it went wrong: turned
/// onto the next side, stopped and backed towards the fence, the tractor came nearer the side it had left and was given
/// that line again.
/// <list type="bullet">
/// <item>Only a line the tractor goes along counts, either way: within <see cref="AlongDeg"/> of it, a curve by its
/// stretch nearest the tractor.</item>
/// <item>A line is as good as the tractor is on one of its <i>passes</i>, not near the line itself, which is the edge
/// between two passes: on the first pass of a line the tractor is half an implement from it.</item>
/// <item>Turned onto a line (within <see cref="TurnedOntoDeg"/> of it and <see cref="TurnedMoreDeg"/> nearer its way than
/// the line in use's), the tractor is given it at once.</item>
/// <item>Otherwise another line must be better by <see cref="BetterByM"/> and stay the best over
/// <see cref="ConfirmM"/> of driving. Never while backing up.</item>
/// <item>Standing still (under <see cref="StandingKmh"/>) nothing changes.</item>
/// </list>
/// <para>Thread: the host loop, by the view model at each GPS fix (<see cref="Pick"/>, <see cref="Forget"/>); its state
/// is read nowhere else. <see cref="IsAlong"/> has none and is asked by the GPS cycle too.</para>
/// </summary>
public sealed class AutoTrackPicker
{
    /// <summary>How far off a line's way the tractor may head and still go along it (deg).</summary>
    public const double AlongDeg = 25;

    /// <summary>Turned onto a line: heading within this of its way (deg); backing up, within
    /// <see cref="TurnedOntoReverseDeg"/>.</summary>
    public const double TurnedOntoDeg = 20;

    /// <inheritdoc cref="TurnedOntoDeg"/>
    public const double TurnedOntoReverseDeg = 10;

    /// <summary>Turned onto a line: heading at least this much nearer its way than the line in use's (deg).</summary>
    public const double TurnedMoreDeg = 15;

    /// <summary>How much better than the line in use another one must be (m).</summary>
    public const double BetterByM = 1;

    /// <summary>How far another line must stay the best before it is taken (m driven).</summary>
    public const double ConfirmM = 2;

    /// <summary>Under this speed the tractor stands (km/h).</summary>
    public const double StandingKmh = 1;

    /// <summary>The lines are looked at again after this much driving (m).</summary>
    public const double LookEveryM = 0.5;

    // A degree off a line's way counts as this much off its pass (m).
    private const double PerDegreeM = 0.1;
    // Another line's passes far from the line itself count for less: this share of the way to its first pass is added.
    private const double FirstPassShare = 0.5;
    // Another line counts only with its first pass this near (m), or two implements for a wide one.
    private const double NearM = 50;
    // An open curve is run on straight this far past its ends (m).
    private const double PastEndsM = 10;
    // Two fixes further apart than this are a jump, not driving (m).
    private const double JumpM = 10;

    private (double E, double N)? _lastLook;
    private TrackModel? _lastSelected;
    private TrackModel? _better; // the line that is better than the one in use, not taken yet
    private double _betterForM;  // how far it has been

    /// <summary>What has been seen so far is let go: Auto Track off, AutoSteer on, no line in use.</summary>
    public void Forget()
    {
        _lastLook = null;
        _lastSelected = null;
        NoneBetter();
    }

    /// <summary>The line to use: <paramref name="selected"/> or, as the rules above say, another of
    /// <paramref name="tracks"/>.</summary>
    /// <param name="tracks">The field's lines; hidden ones, recorded paths and contours never count.</param>
    /// <param name="selected">The line in use.</param>
    /// <param name="selectedNudge">The nudge it is driven with now (m); the others' is the one they were left with.</param>
    /// <param name="at">Where the tractor is.</param>
    /// <param name="tool">The implement.</param>
    public TrackModel Pick(IReadOnlyList<TrackModel> tracks, TrackModel selected, double selectedNudge,
        in AutoTrackFix at, in AutoTrackTool tool)
    {
        if (!ReferenceEquals(selected, _lastSelected)) NoneBetter();
        _lastSelected = selected;
        double driven = _lastLook is { } last ? GeometryMath.Distance(last.E, last.N, at.Easting, at.Northing) : 0;
        if (Math.Abs(at.SpeedMps) * 3.6 < StandingKmh || driven > JumpM)
        {
            NoneBetter();
            _lastLook = (at.Easting, at.Northing);
            return selected;
        }
        if (_lastLook != null && driven < LookEveryM) return selected;
        _lastLook = (at.Easting, at.Northing);

        var (best, inUse) = Look(tracks, selected, selectedNudge, at, tool);
        if (best.Track == null || ReferenceEquals(best.Track, selected)) return Keep(selected);

        double turnedOnto = at.IsReverse ? TurnedOntoReverseDeg : TurnedOntoDeg;
        if (best.OffDeg <= turnedOnto && inUse.OffDeg >= best.OffDeg + TurnedMoreDeg) return Take(best.Track);
        if (at.IsReverse || best.Score > inUse.Score - BetterByM) return Keep(selected);

        if (!ReferenceEquals(best.Track, _better)) (_better, _betterForM) = (best.Track, 0);
        else _betterForM += driven;
        return _betterForM >= ConfirmM ? Take(best.Track) : selected;
    }

    /// <summary>Does the tractor go along this line, either way? Turned further off it than <see cref="AlongDeg"/> (a turn at
    /// the headland), the line keeps the pass it was on, as AgOpenGPS with Auto Track on: picked by the nearest one there,
    /// the line jumped to a pass the tractor only crosses, and was then the better line again. A water pivot's passes are
    /// always the nearest. Any thread: it reads only what it is given.</summary>
    public static bool IsAlong(TrackModel track, double easting, double northing, double headingRad) =>
        track.IsPivot || track.Points.Count < 2 || PlaceOn(track, new(easting, northing, headingRad, 0, false)).OffDeg <= AlongDeg;

    // A line as the tractor is on it: how far its way is off the tractor's heading (deg) and how far the tractor is from
    // being on it (m, the least is the best; infinite when it does not count).
    private readonly record struct Seen(TrackModel? Track, double OffDeg, double Score);

    private static (Seen Best, Seen InUse) Look(IReadOnlyList<TrackModel> tracks, TrackModel selected, double selectedNudge,
        in AutoTrackFix at, in AutoTrackTool tool)
    {
        var best = new Seen(null, 180, double.PositiveInfinity);
        var inUse = new Seen(selected, 180, double.PositiveInfinity);
        for (int i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            if (!track.IsVisible || !track.IsGuidanceTrack || track.Points.Count < 2) continue;
            bool isSelected = ReferenceEquals(track, selected);
            var place = PlaceOn(track, at);

            double score = double.PositiveInfinity;
            if (place.OffDeg <= AlongDeg)
            {
                double nudge = isSelected ? selectedNudge : TrackPassPosition.Read(track, tool.WidthMinusOverlap).Nudge;
                var (offPass, offFirst) = OffItsPasses(track, place, nudge, tool);
                double toPass = Math.Sqrt(offPass * offPass + place.PastEndM * place.PastEndM);
                double toFirst = Math.Sqrt(offFirst * offFirst + place.PastEndM * place.PastEndM);
                if (isSelected) score = toPass;
                else if (toFirst <= Math.Max(2 * tool.Width, NearM)) score = toPass + FirstPassShare * offFirst;
                score += PerDegreeM * place.OffDeg;
            }
            if (isSelected) inUse = new(track, place.OffDeg, score);
            if (score < best.Score) best = new(track, place.OffDeg, score);
        }
        return (best, inUse);
    }

    // Where the tractor is on a line: right of it going A to B (m, + right), past an open curve's end run on (m), how far
    // the line's way is off its heading either way (deg) and whether it faces the way A to B.
    private readonly record struct Place(double RightM, double PastEndM, double OffDeg, bool SameWay);

    private static Place PlaceOn(TrackModel track, in AutoTrackFix at)
    {
        var points = track.Points;
        double right, past = 0, heading;
        if (track.IsABLine)
            (right, heading) = OffStretch(points[0], points[1], at.Easting, at.Northing);
        else
        {
            int nearest = -1, last = points.Count - 2;
            double nearestSq = double.PositiveInfinity;
            for (int i = 0; i <= last; i++)
            {
                double dE = points[i + 1].Easting - points[i].Easting, dN = points[i + 1].Northing - points[i].Northing;
                double lengthSq = dE * dE + dN * dN;
                if (lengthSq < 1e-10) continue;
                double runOn = track.IsClosed ? 0 : PastEndsM / Math.Sqrt(lengthSq);
                double t = ((at.Easting - points[i].Easting) * dE + (at.Northing - points[i].Northing) * dN) / lengthSq;
                t = Math.Clamp(t, i == 0 ? -runOn : 0, i == last ? 1 + runOn : 1);
                double sq = GeometryMath.DistanceSquared(at.Northing, at.Easting,
                    points[i].Northing + t * dN, points[i].Easting + t * dE);
                if (sq < nearestSq) (nearestSq, nearest) = (sq, i);
            }
            if (nearest < 0) return new(0, double.PositiveInfinity, 180, true); // all its points at one place
            (right, heading) = OffStretch(points[nearest], points[nearest + 1], at.Easting, at.Northing);
            past = Math.Sqrt(Math.Max(0, nearestSq - right * right));
        }
        double off = Math.Abs(Math.IEEERemainder(at.HeadingRad - heading, 2 * Math.PI)) * 180 / Math.PI;
        return new(right, past, Math.Min(off, 180 - off), off < 90);
    }

    // How far right of the line through a and b (going a to b) a point is, and that line's heading. The heading is worked
    // out: a point's own may never have been set.
    private static (double RightM, double HeadingRad) OffStretch(Vec3 a, Vec3 b, double easting, double northing)
    {
        double dE = b.Easting - a.Easting, dN = b.Northing - a.Northing;
        double length = Math.Sqrt(dE * dE + dN * dN);
        if (length < 1e-5) return (GeometryMath.Distance(easting, northing, a.Easting, a.Northing), a.Heading);
        return (((easting - a.Easting) * dN - (northing - a.Northing) * dE) / length, Math.Atan2(dE, dN));
    }

    // How far the tractor is from the nearest of the line's passes and from its first one on either side (m).
    private static (double OffPassM, double OffFirstM) OffItsPasses(TrackModel track, Place place, double nudge, in AutoTrackTool tool)
    {
        double width = tool.WidthMinusOverlap, right = place.RightM;
        if (!(width > TrackPassPosition.MinWidth)) return (Math.Abs(right), Math.Abs(right));
        double toolShift = PassGeometry.ToolShift(tool.Offset, place.SameWay);
        double Off(int pass) => Math.Abs(right - PassGeometry.Offset(track, pass, width, nudge, toolShift));
        double first = track.NoPassOffset ? Off(0) : Math.Min(Off(0), Off(-1));
        return (Off(PassGeometry.Nearest(track, right, width, nudge, toolShift)), first);
    }

    private void NoneBetter() => (_better, _betterForM) = (null, 0);

    private TrackModel Keep(TrackModel selected)
    {
        NoneBetter();
        return selected;
    }

    private TrackModel Take(TrackModel track)
    {
        NoneBetter();
        _lastSelected = track;
        return track;
    }
}
