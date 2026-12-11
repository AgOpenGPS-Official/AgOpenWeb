// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Pipeline;

namespace AgOpenWeb.Services.Tests.Pipeline;

[TestFixture]
public class ManualSteerMachineLoopTests
{
    [Test]
    public void Tick_WhenNotRunning_DoesNotFire()
    {
        var loop = new ManualSteerMachineLoop();
        int count = 0;
        loop.Ticked += _ => count++;

        loop.Tick(123);

        Assert.That(count, Is.EqualTo(0));
        Assert.That(loop.IsRunning, Is.False);
    }

    [Test]
    public void Tick_WhenRunning_FiresWithTimestamp()
    {
        var loop = new ManualSteerMachineLoop();
        long observedTs = -1;
        loop.Ticked += ts => observedTs = ts;
        loop.Start();

        loop.Tick(42);

        Assert.That(observedTs, Is.EqualTo(42));
    }

    [Test]
    public void Tick_AfterStop_DoesNotFire()
    {
        var loop = new ManualSteerMachineLoop();
        int count = 0;
        loop.Ticked += _ => count++;
        loop.Start();
        loop.Tick(1);
        loop.Stop();

        loop.Tick(2);

        Assert.That(count, Is.EqualTo(1));
        Assert.That(loop.IsRunning, Is.False);
    }

    [Test]
    public void Start_IsIdempotent()
    {
        var loop = new ManualSteerMachineLoop();
        loop.Start();
        loop.Start();

        Assert.That(loop.IsRunning, Is.True);
    }

    [Test]
    public void DefaultFrequency_Is100Hz()
    {
        var loop = new ManualSteerMachineLoop();
        Assert.That(loop.FrequencyHz, Is.EqualTo(100.0));
        // A hand-driven loop has no timer, so it must not claim a delivered rate.
        Assert.That(loop.MeasuredHz, Is.Zero);
        Assert.That(loop.WorstTickMs, Is.Zero);
        Assert.That(loop.IsStalled, Is.False);
    }
}

[TestFixture]
public class SteerMachineLoopServiceTests
{
    [Test]
    public void Constructor_RejectsNonPositiveFrequency()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SteerMachineLoopService(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SteerMachineLoopService(-50));
    }

    [Test]
    public void Start_BeginsTickingAtConfiguredRate()
    {
        // Use 50 Hz for a faster test (20 ms period). Run for ~200 ms,
        // expect roughly 10 ticks (allow generous bounds for OS scheduling).
        using var loop = new SteerMachineLoopService(frequencyHz: 50);
        var timestamps = new List<long>();
        loop.Ticked += ts => { lock (timestamps) timestamps.Add(ts); }
;
        loop.Start();
        Thread.Sleep(220);
        loop.Stop();

        int count;
        lock (timestamps) count = timestamps.Count;
        Assert.That(count, Is.GreaterThanOrEqualTo(7),
            "Expected at least 7 ticks in 220 ms at 50 Hz");
        Assert.That(count, Is.LessThanOrEqualTo(15),
            "Expected at most 15 ticks in 220 ms at 50 Hz (large jitter cap)");
    }

    [Test]
    public void Start_IsIdempotent()
    {
        using var loop = new SteerMachineLoopService(frequencyHz: 50);
        loop.Start();
        loop.Start();
        Assert.That(loop.IsRunning, Is.True);
        loop.Stop();
    }

    [Test]
    public void Stop_StopsFiringTicks()
    {
        using var loop = new SteerMachineLoopService(frequencyHz: 100);
        int countAfterStop = 0;
        int countWhileRunning = 0;
        loop.Ticked += _ => Interlocked.Increment(ref countWhileRunning);
        loop.Start();
        Thread.Sleep(50);
        loop.Stop();

        // Switch the counter — anything firing after Stop is a bug.
        loop.Ticked += _ => Interlocked.Increment(ref countAfterStop);
        Thread.Sleep(50);

        Assert.That(loop.IsRunning, Is.False);
        Assert.That(countAfterStop, Is.EqualTo(0));
    }

    [Test]
    public void TickedTimestamps_AreMonotonicallyIncreasing()
    {
        using var loop = new SteerMachineLoopService(frequencyHz: 100);
        var timestamps = new List<long>();
        loop.Ticked += ts => { lock (timestamps) timestamps.Add(ts); };
        loop.Start();
        Thread.Sleep(100);
        loop.Stop();

        long[] copy;
        lock (timestamps) copy = timestamps.ToArray();
        for (int i = 1; i < copy.Length; i++)
        {
            Assert.That(copy[i], Is.GreaterThanOrEqualTo(copy[i - 1]),
                $"Tick {i} timestamp regressed from previous");
        }
    }

    [Test]
    public void Tick_ManualHookFiresEvent()
    {
        // Manual Tick should fire even on production impl — useful for
        // synthetic ticks at startup and for diagnostics.
        using var loop = new SteerMachineLoopService(frequencyHz: 100);
        long observed = -1;
        loop.Ticked += ts => observed = ts;

        loop.Tick(99);

        Assert.That(observed, Is.EqualTo(99));
    }

    [Test]
    public void Dispose_StopsLoop()
    {
        var loop = new SteerMachineLoopService(frequencyHz: 100);
        loop.Start();
        Thread.Sleep(20);
        loop.DisposeAsync().AsTask().Wait();

        Assert.That(loop.IsRunning, Is.False);
    }

    // The rate shown in the dev overlay and the bug report dump has to be what the loop
    // delivered, not what it asked for: on Windows the 10 ms timer runs at ~65 Hz.
    [Test]
    public void MeasuredRate_IsWhatTheLoopDelivers_NotTheRateItAsks()
    {
        using var loop = new SteerMachineLoopService(frequencyHz: 100);
        var timestamps = new List<long>();
        loop.Ticked += ts => { lock (timestamps) timestamps.Add(ts); };
        loop.Start();
        Thread.Sleep(2400); // two one-second measurement windows
        loop.Stop();

        long[] copy;
        lock (timestamps) copy = timestamps.ToArray();
        Assert.That(copy.Length, Is.GreaterThan(20), "the loop must tick");

        double delivered = (copy.Length - 1) / Clock.Current.ElapsedSeconds(copy[0], copy[^1]);
        Assert.Multiple(() =>
        {
            Assert.That(loop.MeasuredHz, Is.EqualTo(delivered).Within(delivered * 0.1),
                $"MeasuredHz must report what the loop delivers ({delivered:0.0} Hz), not the " +
                $"{loop.FrequencyHz:0} Hz it asks for — on Windows its timer gives ~65 Hz.");
            Assert.That(loop.MeasuredHz, Is.LessThanOrEqualTo(loop.FrequencyHz * 1.02),
                "the measured rate cannot exceed the requested one");
            Assert.That(loop.WorstTickMs, Is.GreaterThan(0), "a worst gap is recorded");
        });
    }

    [Test]
    public void BeforeASecondOfTicks_NoRateIsClaimed()
    {
        using var loop = new SteerMachineLoopService(frequencyHz: 100);

        Assert.Multiple(() =>
        {
            Assert.That(loop.MeasuredHz, Is.Zero, "nothing measured yet");
            Assert.That(loop.WorstTickMs, Is.Zero, "no gap yet");
        });
    }

    // The loop must actually deliver the 100 Hz it asks for, not Windows' default ~65 Hz: the
    // section phases count seconds at the requested rate, so a slow timer stretches them. This
    // guards the high-resolution timer the loop holds while it runs (HighResolutionTimers).
    [Test]
    public void TheLoopDeliversTheRateItAsksFor()
    {
        using var loop = new SteerMachineLoopService(frequencyHz: 100);
        loop.Start();
        Thread.Sleep(2400);
        loop.Stop();

        Assert.That(loop.MeasuredHz, Is.EqualTo(100).Within(15),
            $"the loop asked for 100 Hz and delivered {loop.MeasuredHz:0.0} Hz. Below ~85 Hz a " +
            $"seconds-based section phase runs long by the same factor; Windows' default 15.6 ms " +
            $"timer granularity gives ~65 Hz, so the loop must hold 1 ms while it runs.");
    }

    // A window's rate is the intervals it covers divided by their span, so the tick that opens the
    // window must not be counted in it: that reports one extra tick per window, i.e. +1 Hz. At
    // 100 Hz that is a rounding error nobody notices; at 10 Hz it is 10%.
    [Test]
    public void TheWindowCountsIntervalsNotTheTickThatOpensIt()
    {
        using var loop = new SteerMachineLoopService(frequencyHz: 10);
        var timestamps = new List<long>();
        loop.Ticked += ts => { lock (timestamps) timestamps.Add(ts); };
        loop.Start();
        Thread.Sleep(2200); // one window closes about a second after the first tick
        loop.Stop();

        long[] copy;
        lock (timestamps) copy = timestamps.ToArray();
        Assert.That(copy.Length, Is.GreaterThan(2), "the loop must tick");
        double delivered = (copy.Length - 1) / Clock.Current.ElapsedSeconds(copy[0], copy[^1]);

        Assert.That(loop.MeasuredHz, Is.EqualTo(delivered).Within(delivered * 0.04),
            $"a {delivered:0.0} Hz loop measured {loop.MeasuredHz:0.0} Hz. The tick that opens the " +
            $"measurement window covers no interval yet; counting it reports one tick too many per " +
            $"window, which reads as {delivered + 1:0.0} Hz here.");
    }

    // A loop that is started but whose task never gets to run must read as stalled: the watchdog
    // is stamped by Start, so silence is counted from then, not from a first tick that may never
    // come. The gated clock parks the loop's own thread on its way to that first tick, which is
    // the one way to hold a real loop in this state long enough to look at it.
    [Test]
    public void ALoopThatWasStartedButNeverTickedReadsStalled()
    {
        var clock = new GatedClock();
        clock.AdvanceSeconds(1); // like a real timestamp: Start's stamp must not be the 0 that means "never started"
        Clock.Set(clock);
        using var loop = new SteerMachineLoopService(frequencyHz: 100);
        try
        {
            loop.Start();
            Thread.Sleep(200); // the loop's task reaches the clock and stops there
            clock.AdvanceSeconds(3); // three seconds, and not one tick measured

            Assert.Multiple(() =>
            {
                Assert.That(loop.IsRunning, Is.True, "the loop claims to be running");
                Assert.That(loop.IsStalled, Is.True,
                    "a loop that has not ticked since Start is not healthy, it is silent");
                Assert.That(loop.MeasuredHz, Is.Zero);
            });
        }
        finally
        {
            clock.Release(); // let the parked loop thread finish before Stop waits for it
            loop.Stop();
            Clock.Reset();
        }
    }

    /// <summary>A clock that holds every thread but the test's own inside <see cref="GetTimestamp"/>,
    /// so a loop can be running and still never reach its first tick.</summary>
    private sealed class GatedClock : IClock
    {
        private readonly int _owner = Environment.CurrentManagedThreadId;
        private readonly ManualResetEventSlim _open = new();
        private long _ticks;

        public void Release() => _open.Set();

        public void AdvanceSeconds(double seconds)
            => Interlocked.Add(ref _ticks, (long)(seconds * Stopwatch.Frequency));

        public long GetTimestamp()
        {
            if (Environment.CurrentManagedThreadId != _owner) _open.Wait(TimeSpan.FromSeconds(10));
            return Interlocked.Read(ref _ticks);
        }

        public long Frequency => Stopwatch.Frequency;
        public double ElapsedSeconds(long start, long end) => (double)(end - start) / Stopwatch.Frequency;
        public double ElapsedMs(long start, long end) => (double)(end - start) / Stopwatch.Frequency * 1000.0;
        public DateTime Now => DateTime.UnixEpoch;
        public DateTime UtcNow => DateTime.UnixEpoch;
        public double TimeScale { get; set; } = 1.0;
    }

    // A subscriber that blocks stops the loop dead — the tick raises synchronously — while the
    // loop still says it is running. The last healthy rate must not go on being reported: the
    // dev overlay and the dump would claim a 100 Hz control loop that is steering nothing.
    [Test]
    public void AStalledLoopReportsNoRate()
    {
        using var loop = new SteerMachineLoopService(frequencyHz: 100);
        using var gate = new ManualResetEventSlim();
        int ticks = 0;
        loop.Ticked += _ =>
        {
            // Let a full measurement window pass, then block the loop thread.
            if (Interlocked.Increment(ref ticks) > 120) gate.Wait(TimeSpan.FromSeconds(10));
        };

        loop.Start();
        try
        {
            Thread.Sleep(1500); // >1 s of ticks: a healthy rate has been measured
            Assert.That(loop.MeasuredHz, Is.GreaterThan(0), "a rate was measured before the stall");

            Thread.Sleep(3000); // past the silence threshold (2 s at 100 Hz)
            Assert.Multiple(() =>
            {
                Assert.That(loop.IsRunning, Is.True, "the loop still claims to be running");
                Assert.That(loop.IsStalled, Is.True, "a silent running loop is stalled");
                Assert.That(loop.MeasuredHz, Is.Zero, "a stalled loop must not report its last rate");
                Assert.That(loop.WorstTickMs, Is.Zero, "nor its last gap");
            });
        }
        finally
        {
            gate.Set();
            loop.Stop();
        }

        // Stopped is not stalled: the rate it last delivered is still the answer, for a dump
        // written after shutdown.
        Assert.Multiple(() =>
        {
            Assert.That(loop.IsStalled, Is.False, "a stopped loop is not a stalled one");
            Assert.That(loop.MeasuredHz, Is.GreaterThan(0),
                "a stopped loop still reports the rate it delivered");
        });
    }
}
