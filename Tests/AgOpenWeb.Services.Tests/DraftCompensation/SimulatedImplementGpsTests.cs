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
using AgOpenWeb.Services.Simulation;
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

    [TestCase(false), TestCase(true)]
    public void StraightDrawbarHasNoInventedDriftAndSlipIsSimulatorOnly(bool enabled)
    {
        var settings = new ConfigurationStore();
        settings.Tool.IsToolTrailing = true;
        settings.Simulator.Enabled = true;
        using var motion = enabled ? new DrillMotionSource(settings) : null;
        var model = new ToolPositionService(settings, motion);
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

    [Test]
    public void Switching_sources_retires_drift_before_the_next_tick_and_preserves_the_drawbar()
    {
        static Vec2 Projection(ToolPositionService service)
        {
            double east = 0, north = 0;
            service.ProjectWorkingPoint(ref east, ref north);
            return new Vec2(east, north);
        }

        var store = new ConfigurationStore();
        store.Tool.IsToolTrailing = true;
        var sim = store.Simulator;
        using var source = new DrillMotionSource(store);
        var model = new ToolPositionService(store, source);
        var nominal = new ToolPositionService(store);
        sim.Drill = new(25, 0, 80, 0);
        Assert.That(source.Current, Is.Null);
        for (int i = 0; i < 150; i++)
        {
            if (i == 40) sim.Enabled = true;
            double angle = i * .01;
            var pivot = new Vec3(10 * (1 - Math.Cos(angle)), 10 * Math.Sin(angle), angle);
            nominal.Update(pivot, angle);
            model.Update(pivot, angle);
            Assert.That(model.ToolHeading, Is.EqualTo(nominal.ToolHeading));
            Assert.That(model.ToolPivotPosition, Is.EqualTo(nominal.ToolPivotPosition));
            var delta = Projection(model);
            double slip = sim.Enabled ? .25 : 0;
            Assert.That(delta.Easting, Is.EqualTo(slip * Math.Cos(model.ToolHeading)).Within(1e-10));
            Assert.That(delta.Northing, Is.EqualTo(-slip * Math.Sin(model.ToolHeading)).Within(1e-10));
            Assert.That(model.ToolPosition.Easting, Is.EqualTo(nominal.ToolPosition.Easting + delta.Easting));
            Assert.That(model.ToolPosition.Northing, Is.EqualTo(nominal.ToolPosition.Northing + delta.Northing));
            Assert.That(model.GetSectionPosition(0, -1, 1).Easting, Is.EqualTo(model.ToolPosition.Easting));
        }
        var first = source.Current;
        sim.Enabled = false;
        Assert.That(source.Current, Is.Null);
        Assert.That(model.ToolPosition, Is.EqualTo(nominal.ToolPosition));
        Assert.That(Projection(model), Is.EqualTo(default(Vec2)));
        sim.Enabled = true;
        Assert.That(source.Current, Is.Not.SameAs(first));
        Assert.That(model.ToolPosition, Is.EqualTo(nominal.ToolPosition));
    }

    [TestCase(false), TestCase(true)]
    public void Motion_updates_and_projection_allocate_nothing_per_tick(bool simulator)
    {
        var store = new ConfigurationStore();
        store.Simulator.Enabled = simulator;
        store.Simulator.Drill = new(10, 20, 80, 2);
        using var source = new DrillMotionSource(store);
        var service = new ToolPositionService(store, source);
        void Tick(int i)
        {
            double east = 0, north = i * .03;
            service.Update(new Vec3(east, north, 0), 0);
            service.ProjectWorkingPoint(ref east, ref north);
        }
        for (int i = 0; i < 100; i++) Tick(i);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; i++) Tick(i);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero);
    }

    [Test]
    public void Wave_lag_reset_and_calibration_use_the_same_signed_motion()
    {
        var sim = new SimulatorConfig { Enabled = true, Drill = new(0, 30, 40, 1) };
        var model = new DrillMotion(sim);
        long start = System.Diagnostics.Stopwatch.Frequency;
        Assert.That(model.SampleAt(default, 0, false, start).Easting, Is.Zero);
        var point = new Vec3(0, 10, 0);
        var lag = model.SampleAt(point, 0, false, start * 2);
        Assert.That(lag.Easting, Is.EqualTo(.30 * (1 - Math.Exp(-.25))).Within(1e-9));
        Assert.That(model.SampleAt(point, 0, true, start * 3).Easting, Is.Zero);
        sim.Preview = new(SimulatorConfig.TestRight, 0, "");
        Assert.That(model.SampleAt(point, Math.PI / 2, false, start * 4).Northing, Is.EqualTo(-.25));
        sim.Preview = new(SimulatorConfig.TestLeft, 0, "");
        Assert.That(model.SampleAt(point, Math.PI / 2, false, start * 5).Northing, Is.EqualTo(.25));
        sim.ResetDrill();
        Assert.That(model.SampleAt(point, 0, false, start * 6).Easting, Is.Zero);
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
