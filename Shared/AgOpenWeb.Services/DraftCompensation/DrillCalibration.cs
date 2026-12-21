// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using AgOpenWeb.Models.Configuration;
using System.Diagnostics;

namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>Opposing simulated disturbances on a settled AB pass. Time the tractor from the
/// first Twol correction to 63% of that lateral step, excluding the feedback wait.</summary>
public sealed class DrillCalibration
{
    public static void Request(ConfigurationStore config, string command)
    {
        var sim = config.Simulator;
        if (command == "off") sim.Preview = null;
        else if (command == "calibrate" && sim.DrillReceiver != SimulatorConfig.ReceiverTest.Normal)
            sim.Preview = new(0, 0, "Select Normal GPS first");
        else if (command == "calibrate" && sim.Drill == null)
            sim.Preview = new(-1, Models.Tool.RigGeometry.Stamp(config.Vehicle, config.Tool),
                "Waiting for straight pass", SimulatorConfig.ResponseSettings.Capture(config));
    }

    private SimulatorConfig.PreviewSetting? _session;
    private double _settledAt = -1, _right;
    private double _start, _commandAt, _heading, _speed, _east, _north, _step, _initial;

    private SimulatorConfig.PreviewSetting? _pendingFrom, _pendingTo;

    public SimulatorConfig.PreviewSetting Step(SimulatorConfig sim, SimulatorConfig.PreviewSetting state, bool valid,
        double error, double offset, double east, double north, double heading, double speed,
        double? time = null)
    {
        // The next fix can precede the host applying the last transition.
        if (ReferenceEquals(state, _pendingFrom)) return _pendingTo!;
        var next = Advance(sim, state, valid, error, offset, east, north, heading, speed, time);
        _pendingFrom = ReferenceEquals(next, state) ? null : state;
        _pendingTo = next;
        return next;
    }

    private SimulatorConfig.PreviewSetting Advance(SimulatorConfig sim, SimulatorConfig.PreviewSetting state, bool valid,
        double error, double offset, double east, double north, double heading, double speed,
        double? time = null)
    {
        double now = time ?? Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        SimulatorConfig.PreviewSetting Finish(string message) => state with { Seconds = 0, Status = message };

        if (!double.IsFinite(error + offset + east + north + heading) || !valid || sim.Drill != null || !double.IsFinite(speed) || speed < .7)
        {
            return Finish("Use Level on an engaged straight drawbar pass");
        }
        if (!ReferenceEquals(state, _session))
        {
            if (Math.Abs(error) > .025 || Math.Abs(offset) > .025)
            {
                return Finish("Center the drill first");
            }
            _right = 0;
            _start = now;
            _commandAt = -1;
            _initial = offset;
            _heading = heading;
            _speed = speed;
            _session = state with { Seconds = SimulatorConfig.TestRight, Status = "1/2 · Testing right drift" };
            return _session;
        }
        if (now - _start > 15 || Math.Abs(speed - _speed) > .2 * _speed || Math.Cos(heading - _heading) < .97)
        {
            return Finish("Test interrupted or timed out");
        }
        if (state.Seconds == SimulatorConfig.Recentering)
        {
            if (Math.Abs(error) > .025 || Math.Abs(offset) > .025 || Math.Cos(heading - _heading) < .99996)
            {
                _settledAt = -1;
                return state;
            }
            if (_settledAt < 0) _settledAt = now;
            if (now - _settledAt < 2) return state;
            _start = now;
            _initial = offset;
            _commandAt = -1;
            _heading = heading;
            _session = state with { Seconds = SimulatorConfig.TestLeft, Status = "2/2 · Testing left drift" };
            return _session;
        }
        if (_commandAt < 0)
        {
            if (Math.Abs(offset - _initial) < .02) return state;
            _step = Math.Abs(offset - _initial);
            _east = east;
            _north = north;
            _commandAt = now;
            return state;
        }
        double left = (north-_north)*Math.Sin(_heading) - (east-_east)*Math.Cos(_heading);
        if ((state.Seconds == SimulatorConfig.TestRight ? left : -left) < .632 * _step) return state;
        double delay = now - _commandAt;
        if (delay is < .1 or > 5)
        {
            return Finish("Response out of range");
        }
        if (state.Seconds == SimulatorConfig.TestRight)
        {
            _right = delay;
            _start = now;
            _settledAt = -1;
            _session = state with { Seconds = SimulatorConfig.Recentering, Status = "Centering before left test" };
            return _session;
        }
        return state with {
            Seconds = (_right + delay) / 2, RightDriftSeconds = _right,
            LeftDriftSeconds = delay, Status = "Calibrated"
        };
    }
}
