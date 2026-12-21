// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using Mode = AgOpenWeb.Models.Configuration.SimulatorConfig.ReceiverTest;

namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>GPS worker thread only. Disturb the antenna observation independently of the physical drill pose.</summary>
internal sealed class ImplementGpsSimulator
{
    private readonly Queue<ImplementGpsFix> _delay = new(16);
    private readonly Random _noise = new(371);
    private ImplementGpsFix? _delivered;

    public void Reset()
    {
        _delay.Clear();
        _delivered = null;
    }

    public ImplementGpsFix Sample(DateTime now, Position tractor, Vec3 center, double heading,
        ToolConfig tool, Mode mode)
    {
        var fix = SimulatedImplementGps.Create(now, tractor, center, heading, tool.Offset,
            tool.ImplementGpsAntennaForeAft, tool.ImplementGpsAntennaRight);
        if (mode == Mode.Delay)
        {
            if (_delay.Count == 64 || (_delay.TryPeek(out var first) &&
                (now < first.ReceivedUtc || (now - first.ReceivedUtc).TotalSeconds > 1.25))) Reset();
            _delay.Enqueue(fix);
            while (_delay.TryPeek(out var next) && (now - next.ReceivedUtc).TotalMilliseconds >= 300)
                _delivered = _delay.Dequeue();
            // Never pass null: null selects the real UDP socket.
            return _delivered ?? fix with { FixQuality = 0 };
        }
        if (_delay.Count != 0 || _delivered != null) Reset();
        if (mode == Mode.Lost) return fix with { FixQuality = 0 };
        if (mode != Mode.Noise) return fix;
        double noise = .04 * (_noise.NextDouble() - .5);
        return fix with {
            LocalEastingMeters = fix.LocalEastingMeters + noise * Math.Cos(heading),
            LocalNorthingMeters = fix.LocalNorthingMeters - noise * Math.Sin(heading)
        };
    }
}
