// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>Virtual AB drawbar only. Estimate slip perpendicular to the drill, independently
/// of the tractor's steering lag. All offsets are in metres, positive right of the pass.</summary>
internal struct SlopeTrim
{
    private DateTime _last;
    private double _east, _north, _offset, _drift;

    internal double Step(DateTime now, Vec3 position, double heading, Vec3 a, Vec3 b,
        double strength, double tow, double speed, double feedback, double error, double rate)
    {
        double dt = (now - _last).TotalSeconds;
        if (dt == 0) return _offset;
        double de = position.Easting - _east, dn = position.Northing - _north;
        _last = now;
        _east = position.Easting;
        _north = position.Northing;
        double sin = Math.Sin(heading), cos = Math.Cos(heading);
        double forward = de * sin + dn * cos;
        double alignment = (b.Easting - a.Easting)*sin + (b.Northing - a.Northing)*cos;
        if (dt < 0 || dt > .5 || !(forward > .25*speed*dt && forward < 2*speed*dt)
            || !double.IsFinite(alignment) || alignment == 0)
            return _drift = _offset = 0;

        // A drawbar moving without side slip follows its own heading, even while turning.
        // Scale the lateral/forward travel ratio by drawbar length for the steady draft.
        double lateral = de * cos - dn * sin;
        double sample = Math.Clamp(Math.Sign(alignment) * tow * lateral / forward, -.24, .24);
        _drift += (sample - _drift) * dt / (.05 + dt);
        // Supply only the correction that Twol has not already provided.
        double gain = Math.Clamp(strength / 100, .5, 1.25);
        double demand = -Math.Clamp(gain * (.82 * _drift + .8 * error + 1.2 * rate), -.24, .24);
        if (feedback * demand > 0)
            demand -= Math.CopySign(Math.Min(Math.Abs(feedback), Math.Abs(demand)), demand);
        double step = .35 * Math.Min(.1, dt);
        _offset += Math.Clamp(demand - _offset, -step, step);
        return _offset;
    }
}
