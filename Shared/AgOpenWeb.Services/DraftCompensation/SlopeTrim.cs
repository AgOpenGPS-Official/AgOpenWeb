// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>Additional tractor target on virtual AB passes, in metres. Reset with the Twol context.</summary>
internal struct SlopeTrim
{
    private DateTime _last;
    private double _offset;

    internal double Step(DateTime now, double error, double rate, double strength, double tow, double speed)
    {
        double dt = (now - _last).TotalSeconds;
        if (_last == default || dt < 0 || dt > .5) _offset = 0;
        _last = now;
        if (dt <= 0 || dt > .5) return _offset;

        // A short, fast drawbar responds sooner. Reduce gain below three seconds of travel.
        double response = Math.Clamp(tow / (3 * Math.Max(speed, .7)), 0, 1);
        double gain = 6 * response * Math.Clamp(strength / 100, .5, 1.25);
        const double previewSeconds = 1;
        double demand = -Math.Clamp(gain * (error + previewSeconds * rate), -.24, .24);
        double step = .35 * Math.Min(.1, dt);
        _offset += Math.Clamp(demand - _offset, -step, step);
        return _offset;
    }
}
