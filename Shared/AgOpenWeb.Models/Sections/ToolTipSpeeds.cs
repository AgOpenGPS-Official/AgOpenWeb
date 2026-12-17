// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Models.Sections;

/// <summary>
/// How fast the implement's two tips go: the left edge of section 1 and the right edge of the last section. PGN 229
/// carries them in bytes 13 and 14 (Lspeed, Rspeed) for a rate controller's or a planter drive's turn compensation: in
/// a bend the outer tip goes faster than the tractor and the inner one slower. The rule is AgOpenGPS's
/// (<c>Position.designer.cs</c>, <c>CalculateSectionLookAhead</c>: <c>tool.farLeftSpeed</c>, <c>farRightSpeed</c>):
/// each tip's way since the last sample over the time it took, in m/s, at most <see cref="MaxTimesVehicle"/> times the
/// tractor's speed (its <c>meterPerSecPerPixel</c>), a tip going backwards (against the implement's heading, or the
/// tractor reversing) or slower than <see cref="MinMps"/> counted as <see cref="MinMps"/>, and each sample taken in at
/// <see cref="NewShare"/> of the speed (the rest the speed before). AgOpenGPS samples once a fix; here the 100 Hz
/// control tick asks every tick and a sample is taken each <see cref="SampleSeconds"/> of the tick's clock, as
/// AgOpenGPS at 10 Hz. A gap of more than <see cref="MaxGapSeconds"/> (no pose, the clock set back), or the tips moved across the
/// implement (the section widths or the tool offset changed: the tips' distances across), starts
/// again from where the tips are, so that way is never read as speed, and the first sample after it is the speed told
/// whole, with nothing of the speeds from before it (until then those are told, at most a sample's time). Ours: the
/// first sample is taken whole (AgOpenGPS's average starts at 0 and takes a second or two to come up to the speed, its
/// first seconds standing reading 0), so the speed told is never under <see cref="MinMps"/> once a sample is taken; a
/// look that is no number, or no sections or no pose, tells 0 until the next samples (<see cref="Reset"/>). Before
/// this, both bytes were the tractor's speed in km/h × 10 (#1094).
///
/// <para><b>Thread:</b> the control tick's (<c>ControlTick</c>), which owns it and runs one tick at a time;
/// <see cref="LeftMps"/> and <see cref="RightMps"/> are read on that tick and handed to AutoSteer's state.</para>
/// </summary>
public sealed class ToolTipSpeeds
{
    /// <summary>Seconds between two samples (AgOpenGPS samples once a fix, at 10 Hz).</summary>
    public const double SampleSeconds = 0.1;

    /// <summary>A longer time since the last sample is a gap: start again from where the tips are.</summary>
    public const double MaxGapSeconds = 1.0;

    /// <summary>The least speed told, m/s: a tip standing, slower or going backwards is told this (AgOpenGPS).</summary>
    public const double MinMps = 0.1;

    /// <summary>A tip is told at most this many times the tractor's speed (AgOpenGPS: the tractor's km/h × 4.5 in
    /// tenths of m/s), so a jump of the pose is never read as a fast tip.</summary>
    public const double MaxTimesVehicle = 1.62;

    /// <summary>The share of each new sample in the speed told (AgOpenGPS: 0.3, the speed before 0.7).</summary>
    public const double NewShare = 0.3;

    /// <summary>A tip moved across the implement by more than this (m) between two looks starts again from there.</summary>
    public const double AcrossLeewayM = 0.001;

    // A sample is due this much before SampleSeconds: looks a tenth of a second apart on the clock read 0.3 - 0.2 as
    // 0.09999999999999998 s, which put every other sample off to the next look.
    private const double SampleLeewaySeconds = 1e-6;

    private bool _started;
    private bool _fresh;
    private double _lastSeconds;
    private Vec2 _lastLeft;
    private Vec2 _lastRight;
    private double _lastLeftAcross;
    private double _lastRightAcross;

    /// <summary>The left tip's speed, m/s (0 before the first sample).</summary>
    public double LeftMps { get; private set; }

    /// <summary>The right tip's speed, m/s (0 before the first sample).</summary>
    public double RightMps { get; private set; }

    /// <summary>
    /// One look at the tips, at <paramref name="seconds"/> on the tick's clock. A sample is taken once
    /// <see cref="SampleSeconds"/> have passed since the last one; nothing changes before that.
    /// </summary>
    /// <param name="toolCentre">The implement's working centre, on the field's plane.</param>
    /// <param name="toolHeading">The implement's heading, radians (0 north, clockwise).</param>
    /// <param name="leftAcross">The left tip's distance right of the centre, m (the left edge of section 1, negative
    /// left), as the section control places it: the section widths and the tool offset.</param>
    /// <param name="rightAcross">The right tip's: the right edge of the last section.</param>
    /// <param name="vehicleSpeedMps">The tractor's speed, m/s.</param>
    /// <param name="reversing">The tractor reversing: both tips go backwards.</param>
    /// <param name="seconds">Now, seconds on the tick's clock.</param>
    public void Sample(Vec2 toolCentre, double toolHeading, double leftAcross, double rightAcross,
        double vehicleSpeedMps, bool reversing, double seconds)
    {
        if (!double.IsFinite(toolCentre.Easting) || !double.IsFinite(toolCentre.Northing)
            || !double.IsFinite(toolHeading) || !double.IsFinite(leftAcross) || !double.IsFinite(rightAcross)
            || !double.IsFinite(vehicleSpeedMps) || !double.IsFinite(seconds))
        {
            Reset();
            return;
        }
        var leftTip = Across(toolCentre, toolHeading, leftAcross);
        var rightTip = Across(toolCentre, toolHeading, rightAcross);
        double dt = seconds - _lastSeconds;
        if (!_started || dt < 0 || dt > MaxGapSeconds
            || Math.Abs(leftAcross - _lastLeftAcross) > AcrossLeewayM
            || Math.Abs(rightAcross - _lastRightAcross) > AcrossLeewayM)
        {
            Begin(leftTip, rightTip, leftAcross, rightAcross, seconds);
            _fresh = true;
            return;
        }
        if (dt < SampleSeconds - SampleLeewaySeconds) return;

        double max = MaxTimesVehicle * Math.Abs(vehicleSpeedMps);
        double left = TipMps(_lastLeft, leftTip, toolHeading, dt, max, reversing);
        double right = TipMps(_lastRight, rightTip, toolHeading, dt, max, reversing);
        // The first sample after a start (again) is the speed: blended with the speeds from before a gap or a move
        // across, it would be off by 0.7 of how far those were from it.
        LeftMps = _fresh ? left : Told(LeftMps, left);
        RightMps = _fresh ? right : Told(RightMps, right);
        _fresh = false;
        Begin(leftTip, rightTip, leftAcross, rightAcross, seconds);
    }

    /// <summary>Forget the speeds and the last sample: 0 told until the next samples.</summary>
    public void Reset()
    {
        _started = false;
        LeftMps = 0;
        RightMps = 0;
    }

    private void Begin(Vec2 leftTip, Vec2 rightTip, double leftAcross, double rightAcross, double seconds)
    {
        _lastLeft = leftTip;
        _lastRight = rightTip;
        _lastLeftAcross = leftAcross;
        _lastRightAcross = rightAcross;
        _lastSeconds = seconds;
        _started = true;
    }

    // As SectionControlService.SectionWorldPosition: a distance across the implement, right of its heading (+).
    private static Vec2 Across(Vec2 centre, double heading, double right)
    {
        double perp = heading + Math.PI / 2.0;
        return new Vec2(centre.Easting + Math.Sin(perp) * right, centre.Northing + Math.Cos(perp) * right);
    }

    // One tip's speed over a sample: its way over the time, held to the most a tip goes, told as MinMps when it goes
    // backwards or slower (AgOpenGPS: the speed made negative, then raised to 0.1).
    private static double TipMps(Vec2 from, Vec2 to, double heading, double dt, double max, bool reversing)
    {
        double de = to.Easting - from.Easting;
        double dn = to.Northing - from.Northing;
        double mps = Math.Sqrt(de * de + dn * dn) / dt;
        if (mps > max) mps = max;
        bool backwards = reversing || de * Math.Sin(heading) + dn * Math.Cos(heading) < 0;
        if (backwards) return MinMps;
        return mps < MinMps ? MinMps : mps;
    }

    // The speed told after a sample: the sample taken in at NewShare (each sample is at least MinMps, and so is the
    // first one, taken whole, so the speed told never falls under it).
    private static double Told(double before, double sample)
        => Math.Max(MinMps, before * (1 - NewShare) + sample * NewShare);
}
