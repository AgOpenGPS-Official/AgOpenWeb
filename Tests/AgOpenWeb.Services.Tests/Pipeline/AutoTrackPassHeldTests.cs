// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// With AutoSteer off the pass shown is the nearest to the tractor. With Auto Track on it stays where it is while the
/// tractor is turned off its line, as AgOpenGPS (its #1253): turning at the end of a pass, the line in use kept the
/// nearest pass and came across the turn with the tractor.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class AutoTrackPassHeldTests
{
    private GpsService _gpsService = null!;
    private GpsPipelineService _pipeline = null!;
    private List<GpsCycleResult> _results = null!;
    private TestClock _clock = null!;

    // The tractor's place east of the origin, in degrees of longitude per metre at 43.7128° N.
    private const double LonPerMetre = 1.0 / (111_320.0 * 0.72286);

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.Vehicle.AntennaPivot = 0;
        config.Vehicle.AntennaOffset = 0;
        config.Vehicle.AntennaHeight = 0;
        config.Tool.Width = 3;
        config.NumSections = 1;
        config.Tool.SetSectionWidth(0, 300);
        config.Tool.Offset = 0;
        config.Tool.Overlap = 0;
        Clock.Set(_clock = new TestClock(new DateTime(2026, 12, 29, 8, 0, 0, DateTimeKind.Utc)));

        _gpsService = new GpsService();
        _gpsService.Start();

        var toolPosition = new ToolPositionService(config);
        var coverage = new CoverageMapService(config);
        var sectionControl = new SectionControlService(toolPosition, coverage, config);
        var autoSteer = new AutoSteerService(new TrackGuidanceService(),
            Substitute.For<IUdpCommunicationService>(), _gpsService, config);

        var headingFusion = Substitute.For<IGpsHeadingFusionService>();
        headingFusion.FuseHeading(Arg.Any<double>(), Arg.Any<double>(), Arg.Any<bool>(),
                Arg.Any<double>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<bool>())
            .Returns(ci => ci.ArgAt<double>(0));

        _pipeline = new GpsPipelineService(
            _gpsService, toolPosition, new TrackGuidanceService(),
            sectionControl, coverage, autoSteer,
            new YouTurnGuidanceService(),
            new YouTurnStateMachine(
                new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance,
                    Substitute.For<AgOpenWeb.Services.Geometry.IPolygonOffsetService>(), config),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, config),
                NullLogger<YouTurnStateMachine>.Instance, config),
            Substitute.For<IAudioService>(),
            new PipelineIntents(),
            headingFusion,
            NullLogger<GpsPipelineService>.Instance,
            config,
            new PositionEstimator());

        _pipeline.SetLocalPlane(new LocalPlane(new Wgs84(43.7128, -74.006), new SharedFieldProperties()));
        _pipeline.SynchronousMode = true;
        _pipeline.Start();

        _results = new List<GpsCycleResult>();
        _pipeline.CycleCompleted += r => _results.Add(r);
    }

    [TearDown]
    public void TearDown()
    {
        _pipeline.Stop();
        _gpsService.Stop();
        Clock.Reset();
    }

    // An AB line north, a 3 m implement: the pass shown, by its number, with the tractor at a place and a heading, a
    // second after the last (the pass is picked again every 0.66 s).
    private int PassShown(Models.Track.Track? newLine, double eastM, double headingDeg, bool autoSteer = false)
    {
        if (newLine != null) _pipeline.SetActiveTrack(newLine, passNumber: 0, nudgeOffset: 0);
        _pipeline.SetAutoSteerEngaged(autoSteer);
        _clock.Advance(TimeSpan.FromSeconds(1));
        _gpsService.UpdateGpsData(new GpsData
        {
            CurrentPosition = new Position
                { Latitude = 43.7128, Longitude = -74.006 + eastM * LonPerMetre, Heading = headingDeg, Speed = 2 },
            FixQuality = 4,
            IsValid = true,
        });
        return _results[^1].Guidance!.HowManyPathsAway;
    }

    private static Models.Track.Track Line() =>
        Models.Track.Track.FromABLine("AB", new Vec3(0, -100, 0), new Vec3(0, 100, 0));

    [TestCase(true, 0, TestName = "With Auto Track on a tractor turned across the line keeps the pass shown")]
    [TestCase(false, 4, TestName = "With Auto Track off the pass shown is the nearest whichever way the tractor faces")]
    public void Turned_off_the_line(bool autoTrack, int shownAcross)
    {
        ConfigurationStore.Instance.Display.AutoTrack = autoTrack;
        Assert.That(PassShown(Line(), 1.5, 0), Is.EqualTo(0), "along the first pass");
        Assert.Multiple(() =>
        {
            Assert.That(PassShown(null, 10.5, 90), Is.EqualTo(shownAcross), "9 m on, turned across the line (looked at ahead of the pivot, a pass further on)");
            Assert.That(PassShown(null, 10.5, 180), Is.EqualTo(3), "turned back along the line: the nearest");
        });
    }

    // The pass is picked, and held, only with AutoSteer off: with it on the pass is the one engaged on, Auto Track or not.
    [TestCase(true, TestName = "With AutoSteer on the pass stays the one engaged on, Auto Track on")]
    [TestCase(false, TestName = "With AutoSteer on the pass stays the one engaged on, Auto Track off")]
    public void With_AutoSteer_on(bool autoTrack)
    {
        ConfigurationStore.Instance.Display.AutoTrack = autoTrack;
        Assert.That(PassShown(Line(), 1.5, 0), Is.EqualTo(0), "along the first pass");
        Assert.Multiple(() =>
        {
            Assert.That(PassShown(null, 10.5, 90, autoSteer: true), Is.EqualTo(0), "9 m on, turned across the line");
            Assert.That(PassShown(null, 10.5, 0, autoSteer: true), Is.EqualTo(0), "along the line, on the fourth pass");
            Assert.That(_results.Exists(r => r.AutoSteerDisengagedThisCycle), Is.False, "AutoSteer stayed on");
            Assert.That(PassShown(null, 10.5, 0), Is.EqualTo(3), "AutoSteer off again: the nearest");
        });
    }
}
