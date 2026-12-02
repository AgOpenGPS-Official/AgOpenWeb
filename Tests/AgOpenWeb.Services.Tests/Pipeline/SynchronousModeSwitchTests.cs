// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// The scenario rigs start the app with the simulator on (a fresh data folder), turn it off,
/// then switch the pipeline to its test mode, where each fix runs its cycle on the sender's
/// thread. Turning the simulator off sends one last stationary fix, whose cycle runs in the
/// background; the rig's first fix entered a cycle while that one still ran (the ISOBUS
/// harness, C1, the night of 1 Dec 2026: "A GPS cycle was entered while another was running").
/// Switching to the test mode waits for a cycle already running.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class SynchronousModeSwitchTests
{
    private static readonly Wgs84 Origin = new(43.7128, -74.006);

    private GpsService _gps = null!;
    private AutoSteerService _autoSteer = null!;
    private GpsPipelineService _pipeline = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        var udp = Substitute.For<IUdpCommunicationService>();
        _gps = new GpsService();
        _gps.Start();
        var toolPosition = new ToolPositionService(config);
        var coverage = new CoverageMapService(config);
        var sectionControl = new SectionControlService(toolPosition, coverage, config);
        _autoSteer = new AutoSteerService(new TrackGuidanceService(), udp, _gps, config);
        _autoSteer.Start();
        _pipeline = new GpsPipelineService(
            _gps, toolPosition, new TrackGuidanceService(),
            sectionControl, coverage, _autoSteer,
            new YouTurnGuidanceService(),
            new YouTurnStateMachine(
                new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance,
                    Substitute.For<AgOpenWeb.Services.Geometry.IPolygonOffsetService>(), config),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, config),
                NullLogger<YouTurnStateMachine>.Instance, config),
            Substitute.For<IAudioService>(),
            new PipelineIntents(),
            new GpsHeadingFusionService(config),
            NullLogger<GpsPipelineService>.Instance,
            config,
            new PositionEstimator());
        _pipeline.SetLocalPlane(new LocalPlane(Origin, new SharedFieldProperties()));
        _pipeline.Start();
    }

    [TearDown]
    public void TearDown()
    {
        _pipeline.Stop();
        _autoSteer.Stop();
        _gps.Stop();
    }

    private static GpsData Fix() => new()
    {
        CurrentPosition = new Position { Latitude = Origin.Latitude, Longitude = Origin.Longitude, Heading = 90, Speed = 0 },
        FixQuality = 4,
        ImuValid = true,
        ImuHeading = 90,
        IsValid = true,
    };

    [Test]
    public void Switching_to_the_test_mode_waits_for_the_cycle_running_in_the_background()
    {
        using var inCycle = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int backgroundDone = 0;
        bool first = true;
        _pipeline.CycleCompleted += _ =>
        {
            if (!first) return;
            first = false;
            inCycle.Set();
            release.Wait(TimeSpan.FromSeconds(5)); // the cycle is still running here
            Volatile.Write(ref backgroundDone, 1);
        };

        _gps.UpdateGpsData(Fix()); // the simulator's last fix: its cycle runs in the background
        Assert.That(inCycle.Wait(TimeSpan.FromSeconds(5)), Is.True, "the background cycle started");

        var releaser = Task.Run(async () => { await Task.Delay(200); release.Set(); });
        _pipeline.SynchronousMode = true;

        Assert.That(Volatile.Read(ref backgroundDone), Is.EqualTo(1),
            "the test mode began while the background cycle still ran: the next fix would enter a second cycle");
        releaser.Wait();
    }
}
