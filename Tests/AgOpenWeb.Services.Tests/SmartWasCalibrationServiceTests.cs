// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

[TestFixture]
[NonParallelizable] // Mutates ConfigurationStore.Instance and ApplicationState
public class SmartWasCalibrationServiceTests
{
    private IAutoSteerService _autoSteer = null!;
    private SmartWasCalibrationService _service = null!;

    private const int MIN_SAMPLES = 200;
    private const double IN_BOUND_SPEED_MPS = 1.0;     // > 0.5556
    private const double IN_BOUND_XTE_M = 0.1;         // < 0.5

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());

        _autoSteer = Substitute.For<IAutoSteerService>();
        _autoSteer.IsEngaged.Returns(true);

        _speedMps = IN_BOUND_SPEED_MPS;
        _xteMeters = IN_BOUND_XTE_M;

        _clock = new TestClock();
        _service = new SmartWasCalibrationService(_autoSteer, ConfigurationStore.Instance, _clock);
        _service.Start();
        // The path a sample is judged straight on starts 10 m before it.
        _north = 0;
        Drive(StraightHalf + 1);
    }

    // The speed and cross-track error AutoSteerService would pass with each sample.
    private double _speedMps;
    private double _xteMeters;
    // The time between fixes: a tenth of a second a step (10 fixes a second), unless a test says otherwise.
    private TestClock _clock = null!;

    private const double StraightHalf = SmartWasCalibrationService.StraightHalfM;
    private const double Step = 0.2; // a sample every 0.2 m: 10 a second at 7.2 km/h

    // The pivot, driving north on a straight line (x = 0).
    private double _north;

    private void Drive(double metres)
    {
        for (double m = 0; m < metres; m += Step)
        {
            _north += Step;
            _clock.AdvanceSeconds(0.1);
            _service.AddPosition(0, _north, true);
        }
    }

    // A sample a step, on the straight line, then far enough on for every one to be judged.
    private void FeedSamples(int count, Func<int, double> sampleFn)
    {
        for (int i = 0; i < count; i++)
        {
            _north += Step;
            _clock.AdvanceSeconds(0.1);
            _service.AddPosition(0, _north, true);
            _service.AddSample(sampleFn(i), _speedMps, _xteMeters);
        }
        Drive(StraightHalf + 1);
    }

    private static double[] DeterministicNormal(int n, double mean, double stdDev, int seed)
    {
        var rng = new Random(seed);
        var samples = new double[n];
        for (int i = 0; i < n; i++)
        {
            // Box-Muller
            double u1 = 1.0 - rng.NextDouble();
            double u2 = 1.0 - rng.NextDouble();
            double z = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            samples[i] = mean + stdDev * z;
        }
        return samples;
    }

    // 1. Mean/median/stddev correctness
    [Test]
    public void Statistics_NormalDistribution_MatchExpectedWithinTolerance()
    {
        var samples = DeterministicNormal(1000, mean: -0.5, stdDev: 0.2, seed: 42);
        FeedSamples(samples.Length, i => samples[i]);

        var snap = _service.GetSnapshot();
        Assert.That(snap.Mean, Is.EqualTo(-0.5).Within(0.05));
        Assert.That(snap.Median, Is.EqualTo(-0.5).Within(0.05));
        Assert.That(snap.StdDev, Is.EqualTo(0.2).Within(0.05));
        Assert.That(snap.RecommendedOffset, Is.EqualTo(0.5).Within(0.05));
    }

    // 2. Confidence high for clean normal distribution
    [Test]
    public void Confidence_NormalDistribution_ScoresHigh()
    {
        var samples = DeterministicNormal(600, mean: -0.5, stdDev: 0.15, seed: 7);
        FeedSamples(samples.Length, i => samples[i]);

        var snap = _service.GetSnapshot();
        Assert.That(snap.Confidence, Is.GreaterThan(85),
            "A clean N(μ,σ) sample should score very high on the normal-fit terms");
        Assert.That(snap.HasValidCalibration, Is.True);
    }

    // 3. Confidence drops to invalid when |offset| ≥ 10°
    [Test]
    public void Confidence_LargeOffsetExceedsLimit_HasValidCalibrationFalse()
    {
        // Force a large median by feeding samples around -10.5 (still under |angle|<15° gate)
        var samples = DeterministicNormal(500, mean: -10.5, stdDev: 0.1, seed: 13);
        FeedSamples(samples.Length, i => samples[i]);

        var snap = _service.GetSnapshot();
        Assert.That(Math.Abs(snap.RecommendedOffset), Is.GreaterThanOrEqualTo(10.0));
        Assert.That(snap.HasValidCalibration, Is.False,
            "When |recommendedOffset| ≥ 10°, calibration must be marked invalid even if confidence math passes");
    }

    // 4. Min sample gate
    [Test]
    public void HasValidCalibration_BelowMinSamples_StaysFalse()
    {
        FeedSamples(MIN_SAMPLES - 1, _ => 0.1);

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(MIN_SAMPLES - 1));
        Assert.That(snap.HasValidCalibration, Is.False);
    }

    [Test]
    public void HasValidCalibration_AtMinSamples_TriggersAnalysis()
    {
        FeedSamples(MIN_SAMPLES, _ => 0.0);

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(MIN_SAMPLES));
        // With all-zero samples, mean/median/std=0 → magnitudeScore=1, sizeFactor=200/600≈0.33
        // Normal-fit: deviation==0 for all → within1Std=count, pct1=1.0; expected1=0.68 → score1<0
        // The math may or may not cross 40 — we just assert that analysis ran
        Assert.That(snap.Mean, Is.EqualTo(0).Within(1e-9));
    }

    // 5. MAX_SAMPLES rolling buffer
    [Test]
    public void Buffer_ExceedsMax_RollsOff()
    {
        FeedSamples(2500, i => i * 0.001);

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(2000), "Buffer should roll off at MAX_SAMPLES");
    }

    // 6. Gating: speed
    [Test]
    public void Gating_SpeedBelowCutoff_RejectsSamples()
    {
        _speedMps = 0.5; // < 0.5556 m/s (2 km/h)
        FeedSamples(MIN_SAMPLES + 50, _ => 0.1);
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(0));

        _speedMps = 0.6; // > cutoff
        FeedSamples(50, _ => 0.1);
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(50));
    }

    // 7. Gating: XTE
    [Test]
    public void Gating_XteAboveCutoff_RejectsSamples()
    {
        _xteMeters = 0.51; // > 0.5 m
        FeedSamples(MIN_SAMPLES + 50, _ => 0.1);
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(0));

        _xteMeters = -0.49; // negative side, within bound
        FeedSamples(50, _ => 0.1);
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(50));
    }

    // 8. Gating: |angle| > 15° rejected
    [Test]
    public void Gating_AngleAboveLimit_RejectsSamples()
    {
        FeedSamples(50, _ => 16.0);
        FeedSamples(50, _ => -16.0);
        FeedSamples(100, _ => 14.9);

        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(100),
            "Only samples within ±15° should be accumulated");
    }

    // 9. Gating: not engaged
    [Test]
    public void Gating_NotEngaged_RejectsSamples()
    {
        _autoSteer.IsEngaged.Returns(false);
        FeedSamples(MIN_SAMPLES + 50, _ => 0.1);

        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(0));
    }

    // 10. InvertWas does NOT flip samples (#103): the module already applied the
    // inversion, and the zeroing formula is the same either way.
    [Test]
    public void InvertWas_DoesNotFlipSampleSign()
    {
        ConfigurationStore.Instance.AutoSteer.InvertWas = true;
        Drive(StraightHalf + 1); // another set-up starts again: the path before the samples first
        FeedSamples(MIN_SAMPLES, _ => 1.0);

        var snap = _service.GetSnapshot();
        Assert.That(snap.Mean, Is.EqualTo(1.0).Within(1e-9));
        Assert.That(snap.RecommendedOffset, Is.EqualTo(-1.0).Within(1e-9),
            "Reported +1° → offset -= 1° × cpd, same as without Invert WAS");
    }

    // 11. Apply starts again with no samples: the next Apply only with MIN_SAMPLES taken with the new zero. The
    // calibration is handed over and let go in one step, so a second Apply finds nothing.
    [Test]
    public void TakeForApply_HandsOverTheCalibrationOnceAndAsksForNewSamples()
    {
        var samples = DeterministicNormal(600, mean: -0.4, stdDev: 0.15, seed: 3);
        FeedSamples(samples.Length, i => samples[i]);
        Assert.That(_service.GetSnapshot().HasValidCalibration, Is.True);

        Assert.That(_service.TakeForApply(out var taken), Is.True);
        Assert.That(taken.HasValidCalibration, Is.True);
        Assert.That(taken.SampleCount, Is.EqualTo(600));
        Assert.That(taken.RecommendedOffset, Is.EqualTo(0.4).Within(0.03));
        Assert.That(taken.CountsPerDegree, Is.EqualTo(ConfigurationStore.Instance.AutoSteer.CountsPerDegree),
            "handed over with the scale of the set-up it was checked against");
        Assert.That(_service.TakeForApply(out var second), Is.False, "a second Apply finds nothing");
        Assert.That(second.HasValidCalibration, Is.False);

        var after = _service.GetSnapshot();
        Assert.That(after.SampleCount, Is.EqualTo(0));
        Assert.That(after.HasValidCalibration, Is.False, "Apply is not offered again with the samples taken before it");
        Assert.That(after.RecommendedOffset, Is.EqualTo(0));
        Assert.That(_service.IsCollecting, Is.True, "it goes on collecting");

        // The samples right after it have no path known before them.
        FeedSamples(MIN_SAMPLES - 1, _ => 0.05);
        var some = _service.GetSnapshot();
        Assert.That(some.HasValidCalibration, Is.False);
        Assert.That(some.SampleCount, Is.InRange(MIN_SAMPLES - 1 - 51, MIN_SAMPLES - 1 - 49),
            "the first 10 m after Apply (50 samples) are left out");

        var fresh = DeterministicNormal(600, mean: 0.05, stdDev: 0.15, seed: 4);
        FeedSamples(fresh.Length, i => fresh[i]);
        var again = _service.GetSnapshot();
        Assert.That(again.HasValidCalibration, Is.True);
        Assert.That(again.RecommendedOffset, Is.EqualTo(-0.05).Within(0.03));
    }

    // The 7 Dec story: pressed again and again while the tractor comes back to its line after the first press. The
    // way back is a bend: it gives no sample, so nothing is offered to apply again.
    [Test]
    public void The_way_back_to_the_line_after_Apply_gives_nothing_to_apply_again()
    {
        var samples = DeterministicNormal(600, mean: -1.2, stdDev: 0.15, seed: 5);
        FeedSamples(samples.Length, i => samples[i]);
        Assert.That(_service.GetSnapshot().RecommendedOffset, Is.EqualTo(1.2).Within(0.05));

        Assert.That(_service.TakeForApply(out _), Is.True);

        // 44 s at 7 km/h (85 m): the tractor swings 30 cm out and back across its line, over and over, steering up to
        // 2° (a bend of 83 m radius at the top of each swing). A swing of a few centimetres stays inside the 5 cm
        // and is kept: its angles are as much one way as the other.
        double east = 0;
        for (int i = 0; i < 430; i++)
        {
            _north += Step;
            east = 0.3 * Math.Sin(_north / 5.0);
            _service.AddPosition(east, _north, true);
            _service.AddSample(0.25 + 1.8 * Math.Sin(_north / 5.0), _speedMps, east);
        }
        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0));
        Assert.That(snap.HasValidCalibration, Is.False);
    }

    // 12. Reset clears buffer + analysis
    [Test]
    public void Reset_ClearsEverything()
    {
        FeedSamples(MIN_SAMPLES, _ => -0.5);
        _service.Reset();

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0));
        Assert.That(snap.Mean, Is.EqualTo(0));
        Assert.That(snap.Median, Is.EqualTo(0));
        Assert.That(snap.RecommendedOffset, Is.EqualTo(0));
        Assert.That(snap.Confidence, Is.EqualTo(0));
        Assert.That(snap.HasValidCalibration, Is.False);
    }

    // 13. Stop halts accumulation but keeps analysis
    [Test]
    public void Stop_PreservesAnalysisButRejectsNewSamples()
    {
        FeedSamples(MIN_SAMPLES, _ => -0.3);
        var afterCollect = _service.GetSnapshot();

        _service.Stop();
        FeedSamples(50, _ => 0.0);
        var afterStop = _service.GetSnapshot();

        Assert.That(afterStop.SampleCount, Is.EqualTo(afterCollect.SampleCount),
            "Sample count must not grow after Stop");
        Assert.That(afterStop.Median, Is.EqualTo(afterCollect.Median).Within(1e-9));
        Assert.That(_service.IsCollecting, Is.False);
    }

    // SnapshotChanged is wired correctly: it fires as samples are judged (10 m after them).
    [Test]
    public void SnapshotChanged_FiresAsSamplesAreJudged()
    {
        int eventCount = 0;
        _service.SnapshotChanged += (_, _) => eventCount++;

        for (int i = 0; i < 5; i++)
        {
            _north += Step;
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        Assert.That(eventCount, Is.EqualTo(0), "a sample waits for the path after it");

        Drive(StraightHalf + 1);
        Assert.That(eventCount, Is.GreaterThan(0));
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(5));
    }

    // ── Only where the tractor drives straight ──────────────────────────────────

    // A bend of 100 m radius (the wheels 1.5° over on a 2.7 m wheelbase): its samples are left out, the straight
    // ones on each side of it are kept.
    [Test]
    public void A_bend_is_left_out_and_the_straight_stretches_kept()
    {
        FeedSamples(300, _ => 0.1);
        int straightBefore = _service.GetSnapshot().SampleCount;
        Assert.That(straightBefore, Is.EqualTo(300));

        // A quarter of a circle of radius 100 m, to the east, the samples at 1.5°.
        const double r = 100;
        double cx = r, cy = _north;
        for (double a = 0; a <= Math.PI / 2; a += Step / r)
        {
            _service.AddPosition(cx - r * Math.Cos(a), cy + r * Math.Sin(a), true);
            _service.AddSample(1.5, _speedMps, _xteMeters);
        }
        // Then east on a straight line.
        double e = cx, n = cy + r;
        for (int i = 0; i < 300; i++)
        {
            e += Step;
            _service.AddPosition(e, n, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        for (int i = 0; i < 60; i++) { e += Step; _service.AddPosition(e, n, true); }

        var snap = _service.GetSnapshot();
        Assert.That(snap.Median, Is.EqualTo(0.1).Within(1e-9), "no sample of the bend is kept");
        // The straight ones within 10 m of the bend are left out too: the path around them bends.
        Assert.That(snap.SampleCount, Is.LessThan(600).And.GreaterThan(600 - 2 * (int)(StraightHalf / Step) - 2));
    }

    // Backing up 0.8 m on its own line and driving on: every point of the path is on the line and the chord of the 20 m
    // around it is still over 18 m, but the tractor reversed, which is not driving straight. The readings taken then,
    // and the ones whose 20 m hold it, are left out.
    [Test]
    public void A_short_reverse_on_the_line_is_left_out()
    {
        FeedSamples(250, _ => 0.1);
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(250));

        void Go(double metres)
        {
            _north += metres;
            _clock.AdvanceSeconds(0.1);
            _service.AddPosition(0, _north, true);
            _service.AddSample(2.0, _speedMps, _xteMeters);
        }
        for (int i = 0; i < 4; i++) Go(Step);
        for (int i = 0; i < 4; i++) Go(-Step);
        for (int i = 0; i < 4; i++) Go(Step);
        Drive(2 * StraightHalf + 1);

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(250), "no reading around the reverse is kept");
        Assert.That(snap.Median, Is.EqualTo(0.1).Within(1e-9));
    }

    // A gentle bend that still counts as straight: 5 cm off the chord of 20 m is a radius of 1 km.
    [Test]
    public void A_bend_of_two_kilometres_counts_as_straight()
    {
        const double r = 2000;
        for (int i = 0; i < 400; i++)
        {
            double a = (i + 1) * Step / r;
            _service.AddPosition(-r + r * Math.Cos(a), _north + r * Math.Sin(a), true);
            _service.AddSample(0.07, _speedMps, _xteMeters);
        }
        double a0 = 400 * Step / r;
        for (int i = 1; i <= 60; i++)
            _service.AddPosition(-r + r * Math.Cos(a0 + i * Step / r), _north + r * Math.Sin(a0 + i * Step / r), true);

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(400));
    }

    // AutoSteer joining a line: the wheels turn first and the path bends after them. A sample taken as the wheels
    // turn, on a path still straight behind it, waits for the path after it and is left out.
    [Test]
    public void A_sample_is_judged_by_the_path_after_it_too()
    {
        // Straight with the wheels already turned (the first metre of a bend looks straight behind the tractor)...
        for (int i = 0; i < 5; i++)
        {
            _north += Step;
            _service.AddPosition(0, _north, true);
            _service.AddSample(4.0, _speedMps, _xteMeters);
        }
        // ...then the bend those wheels make: 4° on 2.7 m is a radius of 39 m.
        const double r = 39;
        double cy = _north;
        for (double a = Step / r; a < 0.6; a += Step / r)
            _service.AddPosition(r - r * Math.Cos(a), cy + r * Math.Sin(a), true);

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0));
    }

    // Just after Start the path before a sample is not known: it is left out.
    [Test]
    public void A_sample_with_no_path_known_before_it_is_left_out()
    {
        _service.Stop();
        _service.Start();
        FeedSamples(20, _ => 0.1);

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0));
    }

    // A jump of the position (another field's plane, the simulator put elsewhere): the samples waiting have no path
    // after them and are dropped; the path starts again.
    [Test]
    public void A_jump_of_the_position_drops_the_samples_waiting()
    {
        for (int i = 0; i < 20; i++)
        {
            _north += Step;
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        _north += 500;
        Drive(2 * StraightHalf + 1);

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0));
    }

    // After Apply the module may still send a reading or two measured with the zero before (its PGN 252 on the way).
    // The path starts again at Apply, so no reading of the first 10 m after it is kept.
    [Test]
    public void No_reading_of_the_first_10_m_after_Apply_is_kept()
    {
        var samples = DeterministicNormal(600, mean: -1.2, stdDev: 0.15, seed: 7);
        FeedSamples(samples.Length, i => samples[i]);
        Assert.That(_service.TakeForApply(out _), Is.True);

        // Readings of the zero before all the way to 9.8 m on, then judged.
        for (int i = 0; i < 49; i++)
        {
            _north += Step;
            _service.AddPosition(0, _north, true);
            _service.AddSample(-1.2, _speedMps, _xteMeters);
        }
        Drive(StraightHalf + 1);
        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0));

        // From there on the readings count.
        FeedSamples(10, _ => 0.05);
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(10));
    }

    // A gap in the fixes: the path between two fixes more than 1 m apart is not seen, so a bend there could not be
    // told from a straight; the readings waiting are left out.
    [Test]
    public void A_gap_in_the_fixes_drops_the_readings_waiting()
    {
        for (int i = 0; i < 20; i++)
        {
            _north += Step;
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        _north += SmartWasCalibrationService.PathGapM + 0.1;
        _service.AddPosition(0, _north, true);
        Drive(2 * StraightHalf + 1);

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0));
    }

    // Fixes up to 1 m apart (10 a second at 36 km/h, 5 a second at 18 km/h) on a straight line still give samples.
    [Test]
    public void Fixes_up_to_the_gap_apart_on_a_straight_line_give_samples()
    {
        double gap = SmartWasCalibrationService.PathGapM - 0.1;
        for (int i = 0; i < (int)(60 / gap); i++)
        {
            _north += gap;
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        Assert.That(_service.GetSnapshot().SampleCount, Is.GreaterThanOrEqualTo(20));
    }

    // Fixes 1.5 m apart are a gap: between two fixes the path is not seen, and a tractor at its
    // tightest turn that left their chord and came back onto it could have been k L² / 16 off it, 2.8 cm at 1.5 m and the
    // whole 5 cm tolerance at 2 m. Up to 1 m it is 1.25 cm.
    [Test]
    public void Fixes_1_5_m_apart_are_a_gap()
    {
        for (int i = 0; i < 40; i++)
        {
            _north += 1.5;
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0));
    }

    // More readings waiting than the queue holds (the fixes stopped and the module went on): the oldest go, and the
    // ones left in the queue are judged when the tractor drives on.
    [Test]
    public void A_full_queue_lets_the_oldest_readings_go()
    {
        _north += Step;
        _service.AddPosition(0, _north, true);
        for (int i = 0; i < 1030; i++)
            _service.AddSample(0.1, _speedMps, _xteMeters);

        Drive(StraightHalf + 1);

        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(1024));
    }

    // Fixes lost for more than a second are a gap too, even when the next one comes back near the last (the tractor
    // turned and came back, or stood): the path between is not seen.
    [Test]
    public void Fixes_lost_for_more_than_a_second_are_a_gap_even_back_near_the_last_one()
    {
        for (int i = 0; i < 20; i++)
        {
            _north += Step;
            _clock.AdvanceSeconds(0.1);
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        _clock.AdvanceSeconds(SmartWasCalibrationService.PathGapS + 0.1);
        _north += Step;
        _service.AddPosition(0, _north, true);

        Drive(2 * StraightHalf + 1);
        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0));
    }

    // A fix it may not measure by (turned down by the fix checks; the GPS cycle goes on with it and steers by it) is a gap: the readings waiting are left out, none is taken while such fixes
    // come, however straight the places they give, and the path is seen again from the next fix it may measure by.
    [Test]
    public void A_fix_it_may_not_measure_by_is_a_gap_and_no_reading_is_taken_until_one_it_may()
    {
        for (int i = 0; i < 20; i++)
        {
            _north += Step;
            _clock.AdvanceSeconds(0.1);
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        _north += Step;
        _clock.AdvanceSeconds(0.1);
        _service.AddPosition(0, _north, false);

        for (int i = 0; i < 100; i++)
        {
            _north += Step;
            _clock.AdvanceSeconds(0.1);
            _service.AddPosition(0, _north, false);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        // No reading is taken on such fixes.
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(0));

        // Back on fixes it may measure by: the path starts there, so the readings of its first 10 m are not kept...
        for (int i = 0; i < 20; i++)
        {
            _north += Step;
            _clock.AdvanceSeconds(0.1);
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        Drive(StraightHalf + 1);
        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0), "the 20 of the path's first 10 m are left out");

        // ...and the ones after them are.
        FeedSamples(50, _ => 0.1);
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(50));
    }

    // Fixes a little under a second apart on a straight line still give samples.
    [Test]
    public void Fixes_under_a_second_apart_on_a_straight_line_give_samples()
    {
        for (int i = 0; i < 40; i++)
        {
            _north += 1.0;
            _clock.AdvanceSeconds(SmartWasCalibrationService.PathGapS - 0.05);
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        Assert.That(_service.GetSnapshot().SampleCount, Is.GreaterThanOrEqualTo(25));
    }

    // A second Start while it collects changes nothing: it would let the readings waiting go, and the
    // path with them.
    [Test]
    public void A_second_Start_while_collecting_keeps_the_readings_waiting_and_the_path()
    {
        for (int i = 0; i < 30; i++)
        {
            _north += Step;
            _clock.AdvanceSeconds(0.1);
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        var published = new List<SmartWasSnapshot>();
        _service.SnapshotChanged += (_, s) => published.Add(s);

        _service.Start();
        Assert.That(published, Is.Empty, "nothing changed");
        Assert.That(_service.IsCollecting, Is.True);

        Drive(StraightHalf + 1);
        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(30));
    }

    // Start and Stop are told at once: the panel would say Stopped after Start until a reading was judged 10 m on.
    [Test]
    public void Start_and_Stop_are_told_at_once_with_the_readings_waiting_left_out()
    {
        for (int i = 0; i < 30; i++)
        {
            _north += Step;
            _clock.AdvanceSeconds(0.1);
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        var published = new List<SmartWasSnapshot>();
        _service.SnapshotChanged += (_, s) => published.Add(s);

        _service.Stop();
        Assert.That(published, Has.Count.EqualTo(1));
        Assert.That(published[0].IsCollecting, Is.False);

        _service.Start();
        Assert.That(published, Has.Count.EqualTo(2));
        Assert.That(published[1].IsCollecting, Is.True);
        Assert.That(published[1].Version, Is.GreaterThan(published[0].Version));
    }

    // Another steering set-up in use (another vehicle or tool profile, the WAS zero set by hand or by the wizard, the
    // counts per degree, Ackermann, Invert WAS): the readings kept are of the one before, and are let go at the next
    // fix, so a zero is never worked out of two set-ups.
    [TestCase("vehicle")]
    [TestCase("tool")]
    [TestCase("wasOffset")]
    [TestCase("countsPerDegree")]
    [TestCase("ackermann")]
    [TestCase("invertWas")]
    [TestCase("vehicleFile")]
    [TestCase("toolFile")]
    public void Another_steering_setup_starts_again(string change)
    {
        var samples = DeterministicNormal(600, mean: -0.4, stdDev: 0.15, seed: 8);
        FeedSamples(samples.Length, i => samples[i]);
        Assert.That(_service.GetSnapshot().HasValidCalibration, Is.True);

        var published = new List<SmartWasSnapshot>();
        _service.SnapshotChanged += (_, s) => published.Add(s);
        Change(change);
        Drive(Step);

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0));
        Assert.That(snap.HasValidCalibration, Is.False);
        Assert.That(published, Has.Count.GreaterThanOrEqualTo(1), "the screens are told");
        Assert.That(published[^1].SampleCount, Is.EqualTo(0));

        // And it collects again with the new one.
        Drive(StraightHalf + 1);
        FeedSamples(10, _ => 0.05);
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(10));
    }

    // Changed and Apply pressed before the next fix: nothing is applied, and the readings are let go.
    [TestCase("vehicle")]
    [TestCase("tool")]
    [TestCase("wasOffset")]
    public void Apply_refuses_a_calibration_of_another_setup(string change)
    {
        var samples = DeterministicNormal(600, mean: -0.4, stdDev: 0.15, seed: 9);
        FeedSamples(samples.Length, i => samples[i]);
        Assert.That(_service.GetSnapshot().HasValidCalibration, Is.True);

        Change(change);
        Assert.That(_service.TakeForApply(out var taken), Is.False);
        Assert.That(taken.HasValidCalibration, Is.False);
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(0));
    }

    // Stopped and started again with the same set-up, the readings kept stay.
    [Test]
    public void Stopped_and_started_again_in_the_same_setup_keeps_the_readings()
    {
        FeedSamples(MIN_SAMPLES, _ => -0.3);
        _service.Stop();
        _service.Start();
        Drive(StraightHalf + 1);
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(MIN_SAMPLES));
    }

    // Changes one part of the steering set-up; what it gives puts it back as it was.
    private static Action Change(string what)
    {
        var store = ConfigurationStore.Instance;
        var a = store.AutoSteer;
        switch (what)
        {
            case "vehicle": { var was = store.ActiveVehicleProfileName; store.ActiveVehicleProfileName = "Puma 180"; return () => store.ActiveVehicleProfileName = was; }
            case "tool": { var was = store.ActiveToolProfileName; store.ActiveToolProfileName = "Barra pulverizador"; return () => store.ActiveToolProfileName = was; }
            // Another file loaded under the same name.
            case "vehicleFile": { var was = store.ActiveVehicleProfilePath; store.ActiveVehicleProfilePath = "/other/folder/Maxxum 135.json"; return () => store.ActiveVehicleProfilePath = was; }
            case "toolFile": { var was = store.ActiveToolProfilePath; store.ActiveToolProfilePath = "/other/folder/Gaspardo Diretta.json"; return () => store.ActiveToolProfilePath = was; }
            case "wasOffset": { var was = a.WasOffset; a.WasOffset += 50; return () => a.WasOffset = was; }
            case "countsPerDegree": { var was = a.CountsPerDegree; a.CountsPerDegree += 10; return () => a.CountsPerDegree = was; }
            case "ackermann": { var was = a.Ackermann; a.Ackermann -= 10; return () => a.Ackermann = was; }
            case "invertWas": { var was = a.InvertWas; a.InvertWas = !was; return () => a.InvertWas = was; }
            default: throw new ArgumentException(what);
        }
    }

    // A set-up changed and put back between two fixes (a profile loaded and the one before loaded again, the WAS zero
    // moved and back): the readings taken while it was changed are of another set-up, and every reading kept is let go
    // with them (compared at the fix alone, the two would look the same and they would be kept). A
    // change itself is a look too: the screens are told then.
    [TestCase("vehicle")]
    [TestCase("tool")]
    [TestCase("wasOffset")]
    [TestCase("countsPerDegree")]
    [TestCase("ackermann")]
    [TestCase("invertWas")]
    [TestCase("vehicleFile")]
    [TestCase("toolFile")]
    public void A_setup_changed_and_put_back_between_two_fixes_starts_again(string change)
    {
        var samples = DeterministicNormal(600, mean: -0.4, stdDev: 0.15, seed: 12);
        FeedSamples(samples.Length, i => samples[i]);
        Assert.That(_service.GetSnapshot().HasValidCalibration, Is.True);

        var published = new List<SmartWasSnapshot>();
        _service.SnapshotChanged += (_, s) => published.Add(s);
        var putBack = Change(change);
        for (int i = 0; i < 3; i++) _service.AddSample(1.2, _speedMps, _xteMeters); // taken with the set-up changed
        Assert.That(published, Has.Count.EqualTo(1), "told at the change");
        Assert.That(published[0].SampleCount, Is.EqualTo(0));
        putBack();
        Drive(Step);

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0));
        Assert.That(snap.HasValidCalibration, Is.False);

        // Put back and Apply pressed before the next fix: nothing is applied either.
        FeedSamples(samples.Length, i => samples[i]);
        Assert.That(_service.GetSnapshot().HasValidCalibration, Is.True);
        Change(change)();
        Assert.That(_service.TakeForApply(out var taken), Is.False);
        Assert.That(taken.HasValidCalibration, Is.False);
    }

    // The set-up changed with no fix the cycle measures by and no reading that passes its gates after it (the receiver
    // silent or its fixes turned down, the tractor standing, AutoSteer off): the readings and the calibration of the
    // set-up before are let go at the change and the screens told, so Apply is not offered for them meanwhile.
    // Stopped, the calibration kept is let go too.
    [TestCase("vehicle", true)]
    [TestCase("tool", true)]
    [TestCase("wasOffset", true)]
    [TestCase("countsPerDegree", true)]
    [TestCase("ackermann", true)]
    [TestCase("invertWas", true)]
    [TestCase("vehicleFile", true)]
    [TestCase("toolFile", true)]
    [TestCase("wasOffset", false)]
    public void A_setup_change_lets_the_calibration_of_the_one_before_go_at_once(string change, bool collecting)
    {
        var samples = DeterministicNormal(600, mean: -0.4, stdDev: 0.15, seed: 14);
        FeedSamples(samples.Length, i => samples[i]);
        Assert.That(_service.GetSnapshot().HasValidCalibration, Is.True);
        if (!collecting) _service.Stop();

        var published = new List<SmartWasSnapshot>();
        _service.SnapshotChanged += (_, s) => published.Add(s);
        Change(change);
        _service.AddPosition(0, _north + Step, false); // a fix the cycle does not measure by
        _autoSteer.IsEngaged.Returns(false);
        _service.AddSample(0.1, _speedMps, _xteMeters);   // a reading that does not pass its gates

        Assert.That(published, Has.Count.GreaterThanOrEqualTo(1), "the screens are told");
        Assert.That(published[0].HasValidCalibration, Is.False);
        Assert.That(published[0].SampleCount, Is.EqualTo(0));
        Assert.That(published[^1].HasValidCalibration, Is.False);
        Assert.That(_service.GetSnapshot().HasValidCalibration, Is.False);
        Assert.That(_service.TakeForApply(out _), Is.False);
    }

    // A subscriber that throws (a screen's view model whose dispatcher refuses the post as the app closes) never reaches
    // the GPS cycle, the PGN 253 receive thread or the host loop that published, and the other subscribers are still
    // told; it is written to the log.
    [Test]
    public void A_subscriber_that_throws_reaches_neither_the_thread_that_published_nor_the_others()
    {
        var log = new ListLogger();
        _service = new SmartWasCalibrationService(_autoSteer, ConfigurationStore.Instance, _clock, log);
        var told = new List<SmartWasSnapshot>();
        _service.SnapshotChanged += (_, _) => throw new InvalidOperationException("dispatcher closed");
        _service.SnapshotChanged += (_, s) => told.Add(s);

        Assert.DoesNotThrow(() => _service.Start());
        Assert.DoesNotThrow(() => Drive(StraightHalf + 1));
        Assert.DoesNotThrow(() => FeedSamples(MIN_SAMPLES, _ => -0.3));
        Assert.DoesNotThrow(() => _service.AddPosition(0, _north, false)); // a gap
        Assert.DoesNotThrow(() => Change("wasOffset")());
        Assert.DoesNotThrow(() => _service.AddSample(0.1, _speedMps, _xteMeters)); // the set-up looked at
        Assert.DoesNotThrow(() => _service.TakeForApply(out _));
        Assert.DoesNotThrow(() => _service.Reset());
        Assert.DoesNotThrow(() => _service.Stop());

        Assert.That(told, Has.Count.GreaterThan(5), "the other subscriber is told every time");
        Assert.That(told.Any(s => s.SampleCount == MIN_SAMPLES), Is.True);
        Assert.That(log.Warnings, Has.Count.EqualTo(told.Count), "each one it did not take is in the log");
        Assert.That(log.Warnings[0], Does.Contain("dispatcher closed"));
    }

    // A subscriber taken off is told no more; one added twice is told twice until it is taken off once, as an event's
    // own add and remove do.
    [Test]
    public void Subscribers_added_and_taken_off_are_told_as_an_event_tells_them()
    {
        int a = 0, b = 0;
        EventHandler<SmartWasSnapshot> first = (_, _) => a++;
        EventHandler<SmartWasSnapshot> second = (_, _) => b++;
        _service.SnapshotChanged += first;
        _service.SnapshotChanged += second;
        _service.SnapshotChanged += first;
        _service.Reset();
        Assert.That((a, b), Is.EqualTo((2, 1)));

        _service.SnapshotChanged -= first;
        _service.Reset();
        Assert.That((a, b), Is.EqualTo((3, 2)));

        _service.SnapshotChanged -= second;
        _service.SnapshotChanged -= first;
        _service.SnapshotChanged -= first; // no longer there: nothing happens
        _service.Reset();
        Assert.That((a, b), Is.EqualTo((3, 2)));
    }

    // The readings kept on a fix are told on the GPS cycle's thread with nothing allocated: the cycle takes no garbage
    // while a calibration runs.
    [Test]
    public void Readings_kept_on_a_fix_are_told_with_nothing_allocated()
    {
        int told = 0;
        _service.SnapshotChanged += (_, _) => told++;
        // Every path run once before it is measured.
        FeedSamples(20, _ => 0.1);
        for (int i = 0; i < 50; i++)
        {
            _north += Step;
            _clock.AdvanceSeconds(0.1);
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        int before = told;

        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Drive(StraightHalf + 1);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;

        Assert.That(told, Is.GreaterThan(before), "the readings were told");
        Assert.That(_service.GetSnapshot().SampleCount, Is.EqualTo(70));
        Assert.That(bytes, Is.EqualTo(0));
    }

    private sealed class ListLogger : ILogger<SmartWasCalibrationService>
    {
        public readonly List<string> Warnings = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }

    // A snapshot published late (each is published outside the lock) is told from a newer one by its version.
    [Test]
    public void Snapshot_versions_only_grow()
    {
        var versions = new List<long>();
        _service.SnapshotChanged += (_, s) => versions.Add(s.Version);
        FeedSamples(MIN_SAMPLES, _ => -0.3);
        versions.Add(_service.GetSnapshot().Version);
        _service.TakeForApply(out _);
        versions.Add(_service.GetSnapshot().Version);

        Assert.That(versions, Has.Count.GreaterThan(3));
        Assert.That(versions, Is.Ordered.Ascending);
        Assert.That(versions.Distinct().Count(), Is.EqualTo(versions.Count));
    }

    // Reversing along the line: the 20 m around a sample fold back on themselves, the chord is short.
    [Test]
    public void A_path_that_turns_back_is_not_straight()
    {
        for (int i = 0; i < 5; i++)
        {
            _north += Step;
            _service.AddPosition(0, _north, true);
            _service.AddSample(0.1, _speedMps, _xteMeters);
        }
        for (int i = 0; i < 80; i++) { _north -= Step; _service.AddPosition(0, _north, true); }

        var snap = _service.GetSnapshot();
        Assert.That(snap.SampleCount, Is.EqualTo(0));
    }

}
