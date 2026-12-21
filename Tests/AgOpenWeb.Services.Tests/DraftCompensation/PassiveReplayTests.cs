// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using Mode = AgOpenWeb.Models.Configuration.SimulatorConfig.ReceiverTest;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.DraftCompensation;
using TrackModel = AgOpenWeb.Models.Track.Track;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.DraftCompensation;

public class PassiveReplayTests
{
    [Test]
    public void ReceiverFaultsAreBoundedAndResetBetweenModes()
    {
        var sim = new ImplementGpsSimulator();
        var tool = new ConfigurationStore().Tool;
        var start = DateTime.UnixEpoch;
        ImplementGpsFix Sample(int ms, Mode mode) => sim.Sample(start.AddMilliseconds(ms),
            new Position { Speed = 2 }, new Vec3(0, 0, 0), 0, tool, mode);
        var clean = Sample(0, Mode.Normal);
        var noisy = Sample(0, Mode.Noise);
        Assert.That(noisy.LocalEastingMeters, Is.Not.EqualTo(clean.LocalEastingMeters));
        Assert.That(noisy.LocalEastingMeters, Is.EqualTo(clean.LocalEastingMeters).Within(.02));
        Assert.That(Sample(0, Mode.Delay).FixQuality, Is.Zero);
        Assert.That(Sample(299, Mode.Delay).FixQuality, Is.Zero);
        Assert.That(Sample(300, Mode.Delay).ReceivedUtc, Is.EqualTo(start));
        Assert.That(Sample(400, Mode.Lost).FixQuality, Is.Zero);
        Assert.That(Sample(700, Mode.Delay).FixQuality, Is.Zero);
        Assert.That(Sample(800, Mode.Normal).FixQuality, Is.Positive);
    }

    [TestCase(-1)]
    [TestCase(1)]
    public void Trim_is_bounded_and_resets_after_a_gap(int side)
    {
        var trim = new SlopeTrim();
        double Sample(int ms) => trim.Step(DateTime.UnixEpoch.AddMilliseconds(ms),
            new Vec3(side * ms * .0001, ms * .002, 0), 0, new Vec3(0,0,0), new Vec3(0,10,0), 100, 6, 2, 0, side * .1, 0, 0);
        Assert.That(Sample(0), Is.Zero);
        Assert.That(Sample(100), Is.EqualTo(-side * .035).Within(1e-10));
        Assert.That(Sample(100), Is.EqualTo(-side * .035).Within(1e-10));
        for (int i = 2; i <= 30; i++) Sample(i * 100);
        Assert.That(Sample(3100), Is.EqualTo(-side * .24).Within(.001));
        Assert.That(Sample(4000), Is.Zero);
    }

    [TestCase(1)]
    [TestCase(-1)]
    public void Slip_respects_pass_direction_and_existing_feedback(int direction)
    {
        var trim = new SlopeTrim();
        double Sample(int i, double feedback = 0) => trim.Step(DateTime.UnixEpoch.AddMilliseconds(i * 100),
            new Vec3(.005 * i, .2 * i, 0), 0, new Vec3(0,0,0), new Vec3(0,10 * direction,0),
            100, 6, 2, feedback, 0, 0, 0);
        for (int i = 0; i < 20; i++) Sample(i);
        Assert.That(Sample(20), Is.EqualTo(-direction * .15 * .82).Within(.001));
        for (int i = 21; i < 30; i++) Sample(i, -direction * .15);
        Assert.That(Sample(30, -direction * .15), Is.Zero);
    }

    [TestCase(1)]
    [TestCase(-1)]
    public void Tractor_motion_damps_the_command_in_pass_coordinates(int direction)
    {
        var trim = new SlopeTrim();
        double Sample(int i, double heading) => trim.Step(DateTime.UnixEpoch.AddMilliseconds(i * 100),
            new Vec3(0, i * .2, 0), 0, new Vec3(0, 0, 0), new Vec3(0, direction * 10, 0),
            100, 6, 2, 0, 0, 0, heading);
        Assert.That(Sample(0, 0), Is.Zero);
        Assert.That(Sample(1, .01), Is.EqualTo(-direction * 2 * Math.Sin(.01)).Within(1e-10));
        Assert.That(Sample(2, double.NaN), Is.Zero);
        Assert.That(Sample(3, 0), Is.Zero);
    }

    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(1)]
    public void Replay(int side)
    {
        var config = new ConfigurationStore();
        config.Tool.IsToolRearFixed = config.Tool.IsToolFrontFixed = false;
        config.Tool.IsToolTrailing = config.Tool.ContinuousDraftEnabled = config.Tool.CurveCompensation = true;
        config.Tool.TrailingHitchLength = 6;
        var _guidance = new GuidanceStep(config, null!, null!, null!, null!);
        var headingPlane = new LocalPlane(new Wgs84(48,-97), new SharedFieldProperties());
        Vec3 Point(double s, double error)
        {
            double theta = side*s/60;
            return new(side*60*(1-Math.Cos(theta))+error*Math.Cos(theta),
                side == 0 ? s : 60*Math.Sin(s/60)-error*Math.Sin(theta),theta);
        }
        var track = side == 0 ? TrackModel.FromABLine("AB",Point(-100,0),Point(100,0)) :
            TrackModel.FromCurve("curve",Enumerable.Range(-100,201).Select(i=>Point(i,0)).ToList(),false);
        track.NoPassOffset = true;
        var now = DateTime.UnixEpoch;
        using var service = new PassiveGuidanceService(config, null, null, null, () => now);
        var pos = new Position { Speed=2 };
        var results = new List<double>();
        for(int i=0;i<240;i++)
        {
            now=now.AddMilliseconds(100);
            double s=i*.2;
            var tractor=Point(s+6,0);
            var toolPos=Point(s,.32*Math.Cos(s*.21));
            double toolHeading=side*s/60,headingRad=side*(s+6)/60;
            double driftedEasting=tractor.Easting,driftedNorthing=tractor.Northing;
            bool reverse=i==180,isInYouTurn=i==120;
            double correction = service.Update(_guidance, pos, track, headingPlane, 0, 0,
                driftedEasting, driftedNorthing, headingRad, toolPos, toolHeading,
                supportedPass:true, tractorFixed:true, simulatorEnabled:true, virtualOnly:true,
                hasToolPosition:true, isToolReady:true, autoSteerEngaged:true, reverse, isInYouTurn, false, tractor);
            // Compare the pre-trim AB target with Globe and independently verify the final sum.
            if (side == 0)
            {
                double cap = config.Tool.DraftMaximumOffsetMeters;
                double baseline = Math.Clamp(service.Diagnostics.Feedback + CurvePreview.StraightDamping(
                    service.Feedback.FilteredError, service.Feedback.ErrorRate), -cap, cap);
                Assert.That(correction, Is.EqualTo(Math.Clamp(baseline + service.Diagnostics.Prediction, -cap, cap)));
                if (reverse || isInYouTurn) Assert.That(correction, Is.Zero);
                results.Add(baseline);
            }
            else results.Add(correction);
        }
        // Reference offsets from the unmodified Globe pipeline, recorded before extraction.
        var expected = File.ReadLines(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "DraftCompensation", "GlobeOffsets.csv")).Select(line =>
                double.Parse(line.Split(',')[side+1], System.Globalization.CultureInfo.InvariantCulture));
        Assert.That(results, Is.EqualTo(expected).Within(1e-10));
    }
}
