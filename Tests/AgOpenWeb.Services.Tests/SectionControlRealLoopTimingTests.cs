// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Coverage;
using AgOpenWeb.Models.Sections;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// Section phases are configured in seconds, so they must last those seconds on the real control
/// loop whatever the host's timer resolution. <see cref="SteerMachineLoopService"/> asks for 100 Hz
/// (a 10 ms <see cref="System.Threading.PeriodicTimer"/>), but Windows' default ~15.6 ms timer
/// granularity makes it tick at ~65 Hz. Section control converts the configured seconds into ticks
/// at the loop's *requested* 100 Hz, so every phase runs ~1.55× long on Windows and exact on Linux
/// (high-resolution timers). These tests run the production loop and the real
/// <see cref="SectionControlService"/> rather than a hand-driven tick loop, so they fail on Windows
/// today and pass once a phase follows elapsed time (or the loop really delivers 100 Hz).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton; these tests run real timers
public class SectionControlRealLoopTimingTests
{
    private const double PhaseSeconds = 2.0;
    private const double ToleranceSeconds = 0.4; // ±20 % — well under the ~55 % the bug adds

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        Clock.Reset();
    }

    [TearDown]
    public void TearDown() => Clock.Reset();

    [Test]
    public void TurnOffDelay_TwoSeconds_TakesTwoSecondsOnTheRealControlLoop()
    {
        var (seconds, ticks) = MeasurePhase(turnOn: false);

        Assert.That(seconds, Is.EqualTo(PhaseSeconds).Within(ToleranceSeconds),
            $"A {PhaseSeconds:0.0} s turn-off delay took {seconds:0.00} s ({ticks} ticks, " +
            $"{ticks / seconds:0.0} ticks/s) on the real control loop. The phases count ticks at " +
            $"the loop's requested 100 Hz; a host whose timer cannot deliver the 10 ms period " +
            $"(Windows: ~15.6 ms, ~65 Hz) stretches every phase by the same factor.");
    }

    [Test]
    public void LookAheadOn_TwoSeconds_TakesTwoSecondsOnTheRealControlLoop()
    {
        var (seconds, ticks) = MeasurePhase(turnOn: true);

        Assert.That(seconds, Is.EqualTo(PhaseSeconds).Within(ToleranceSeconds),
            $"A {PhaseSeconds:0.0} s look-ahead-on phase took {seconds:0.00} s ({ticks} ticks, " +
            $"{ticks / seconds:0.0} ticks/s) on the real control loop. The phases count ticks at " +
            $"the loop's requested 100 Hz; a host whose timer cannot deliver the 10 ms period " +
            $"(Windows: ~15.6 ms, ~65 Hz) stretches every phase by the same factor.");
    }

    /// <summary>
    /// Runs one section in Auto on a real <see cref="SteerMachineLoopService"/> and measures, in
    /// wall-clock seconds, how long the configured phase lasts: from the first tick that asks the
    /// section on/off to the tick the section's <c>IsOn</c> follows, using the loop's own
    /// <see cref="Clock.Current"/> timestamps.
    /// </summary>
    private static (double seconds, int ticks) MeasurePhase(bool turnOn)
    {
        bool lookOffCovered = false;
        var uncovered = new CoverageResult(0, false, false, 0);
        var coverage = Substitute.For<ICoverageMapService>();
        coverage.GetSegmentCoverageMulti(default, default, default, default, default)
            .ReturnsForAnyArgs(_ => (
                uncovered,
                uncovered,
                lookOffCovered ? new CoverageResult(1.0, true, true, 0) : uncovered));

        var tool = ConfigurationStore.Instance.Tool;
        tool.SetAllSectionWidths(800); // one 8 m section
        tool.Offset = 0;
        tool.LookAheadOnSetting = turnOn ? PhaseSeconds : 0;
        // With look-ahead off at 0 the section's off phase is the plain "turn off delay", and the
        // module bit follows IsOn, so this is the section's real off time, not only its paint.
        tool.LookAheadOffSetting = 0;
        tool.TurnOffDelay = turnOn ? 0 : PhaseSeconds;
        tool.SlowSpeedCutoff = 0;
        tool.IsSectionOffWhenOut = false;
        tool.IsHeadlandSectionControl = false;

        var service = new SectionControlService(
            Substitute.For<IToolPositionService>(), coverage, ConfigurationStore.Instance);
        service.SetFieldContext(new SectionFieldContext(SquareBoundary(), null, true, false));
        service.SetAllAuto();

        using var loop = new SteerMachineLoopService(100);
        service.TickHz = loop.FrequencyHz; // as WebBackend.WireCrossServices wires it

        long startTs = 0, endTs = 0;
        int startTick = 0, tick = 0, endTick = 0;
        bool started = false, finished = false;
        using var done = new ManualResetEventSlim();

        loop.Ticked += ts =>
        {
            if (finished) return;
            tick++;

            service.Update(new Vec3(100, 100, 0), 0, 0, 5.0);
            var section = service.SectionStates[0];

            if (turnOn)
            {
                if (!started && section.SectionOnRequest)
                {
                    started = true;
                    startTs = ts;
                    startTick = tick;
                }
                if (started && section.IsOn)
                {
                    endTs = ts;
                    endTick = tick;
                    finished = true;
                    done.Set();
                }
            }
            else
            {
                // Let the section come on, then make its look-off ground already worked; the
                // next tick asks it off and the off phase starts.
                if (!started && section.IsOn) lookOffCovered = true;
                if (!started && section.SectionOffRequest)
                {
                    started = true;
                    startTs = ts;
                    startTick = tick;
                }
                if (started && !section.IsOn)
                {
                    endTs = ts;
                    endTick = tick;
                    finished = true;
                    done.Set();
                }
            }
        };

        loop.Start();
        bool completed = done.Wait(TimeSpan.FromSeconds(15));
        loop.Stop();

        var s = service.SectionStates[0];
        Assert.That(completed, Is.True,
            $"The {(turnOn ? "turn-on" : "turn-off")} phase did not finish in 15 s " +
            $"(IsOn={s.IsOn}, OnRequest={s.SectionOnRequest}, OffRequest={s.SectionOffRequest}).");

        return (Clock.Current.ElapsedSeconds(startTs, endTs), endTick - startTick);
    }

    private static Boundary SquareBoundary()
    {
        var poly = new BoundaryPolygon();
        poly.Points.Add(new BoundaryPoint(0, 0, 0));
        poly.Points.Add(new BoundaryPoint(200, 0, 0));
        poly.Points.Add(new BoundaryPoint(200, 200, 0));
        poly.Points.Add(new BoundaryPoint(0, 200, 0));
        poly.UpdateBounds();
        return new Boundary { OuterBoundary = poly };
    }
}
