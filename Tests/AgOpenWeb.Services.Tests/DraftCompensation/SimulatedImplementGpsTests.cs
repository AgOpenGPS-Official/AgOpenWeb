// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.DraftCompensation;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Tool;
using NUnit.Framework;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.DraftCompensation;

[TestFixture]
public sealed class SimulatedImplementGpsTests
{
    private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public void SimulatedAntennaUsesDrillHeadingAndSectionCentre()
    {
        var tractor = new Position { Latitude = 48, Longitude = -97, Heading = 0, Speed = 2 };
        var fix = SimulatedImplementGps.Create(Epoch, tractor, new Vec3(10, 20, 0), Math.PI/2, .2,
            antennaForeAftMeters: 1, antennaRightMeters: 0.3);

        Assert.Multiple(() =>
        {
            Assert.That(fix.LocalEastingMeters, Is.EqualTo(11).Within(1e-9));
            Assert.That(fix.LocalNorthingMeters, Is.EqualTo(19.5).Within(1e-9));
            Assert.That(fix.FixQuality, Is.EqualTo(4));
            Assert.That(fix.HasDualHeading, Is.True);
        });
    }

    [Test]
    public void DrillRightOfFixedPassCommandsTractorLeft()
    {
        DateTime now = Epoch;
        using var receiver = new ImplementGpsUdpReceiver();
        using var guidance = new ContinuousDraftGuidance(receiver, () => now);
        var plane = new LocalPlane(new Wgs84(48, -97), new SharedFieldProperties());
        var track = TrackModel.FromABLine("A-B", new Vec3(0, -100, 0), new Vec3(0, 100, 0));
        var tractor = new Position { Latitude = 48, Longitude = -97, Heading = 0, Speed = 2 };
        double offset = 0;

        for (int i = 0; i < 30; i++)
        {
            now = Epoch.AddMilliseconds(i * 200);
            double north = i * 0.4;
            var fix = SimulatedImplementGps.Create(now, tractor,
                new Vec3(.2, north - 6, 0), 0, 0, 1.2, .25);
            offset = guidance.Update(2, 0, north, track, plane, 0,
                enabled: true, autoSteerEngaged: true, reversing: false, inTurn: false,
                antennaForeAftMeters: 1.2, antennaRightMeters: 0.25, maximumOffsetMeters: 1, simulatedFix: fix);
        }

        Assert.That(offset, Is.LessThan(0), "a simulated implement right of the pass must steer the tractor left");
    }

    [TestCase(false), TestCase(true), NonParallelizable]
    public void StraightDrawbarHasNoInventedDriftAndSlipIsSimulatorOnly(bool enabled)
    {
        var before = FeatureSwitches.Enabled;
        try
        {
            FeatureSwitches.Enabled = enabled ? SwitchedFeature.PassiveGuidance : SwitchedFeature.None;
            CheckSlip(enabled);
        }
        finally { FeatureSwitches.Enabled = before; }
    }

    private static void CheckSlip(bool enabled)
    {
        var settings = new ConfigurationStore();
        settings.Tool.IsToolTrailing = true;
        settings.Simulator.Enabled = true;
        var model = new ToolPositionService(settings);
        for (int i = 0; i < 100; i++) model.Update(new Vec3(10, i * .1, 0), 0);
        Assert.That(model.ToolPosition.Easting, Is.EqualTo(10).Within(.001));
        settings.Simulator.Drill = new(-30, 0, 80, 0);
        model.Update(new Vec3(10, 10, 0), 0);
        Assert.That(model.ToolPosition.Easting, Is.EqualTo(enabled ? 9.7 : 10).Within(.001));
        settings.Simulator.Enabled = false;
        model.Update(new Vec3(10, 10.1, 0), 0);
        Assert.That(model.ToolPosition.Easting, Is.EqualTo(10).Within(.001));
        Assert.That(settings.Simulator.Drill, Is.Null);
    }

    [TestCase(-.6)]
    [TestCase(.6)]
    public void TractorCanBeOffLineWhileDrillIsExactlyCentred(double tractorEast)
    {
        DateTime now = Epoch;
        using var guidance = new ContinuousDraftGuidance(new ImplementGpsUdpReceiver(), () => now);
        var plane = new LocalPlane(new Wgs84(48, -97), new SharedFieldProperties());
        var track = TrackModel.FromABLine("AB", new Vec3(0,-100,0), new Vec3(0,100,0));
        var tractor = new Position { Speed = 2 };
        for (int i = 0; i < 40; i++)
        {
            now = now.AddMilliseconds(200);
            var fix = SimulatedImplementGps.Create(now, tractor, new Vec3(0, i*.4, 0), .2, 0, 1, .3);
            guidance.Update(2, tractorEast, i*.4+6, track, plane, 0, true, true, false, false,
                1, .3, 1, simulatedFix: fix);
            Assert.That(guidance.HasValidImplementError, Is.True);
            Assert.That(guidance.ImplementCrossTrackErrorMeters, Is.Zero.Within(1e-8));
        }
    }
}
