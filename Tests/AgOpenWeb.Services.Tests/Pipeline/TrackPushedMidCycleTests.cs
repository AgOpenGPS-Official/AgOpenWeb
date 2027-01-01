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
using NUnit.Framework;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// A track pushed while a cycle is under way is the next cycle's, with its pass and nudge. The cycle took the pass
/// and nudge at its start and read the track a little later, so a track pushed between the two was steered, and
/// named in the result, with the last track's pass and nudge; the view model took that for the new track's own pair
/// and pushed it back (a U-turn completed in that cycle, or any push before the next one), and the new line opened
/// on the old one's pass and nudge (issue #1199).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class TrackPushedMidCycleTests
{
    private readonly Wgs84 _origin = new(39.4194605, -7.529441833);
    private LocalPlane _plane = null!;
    private GpsService _gpsService = null!;
    private GpsPipelineService _pipeline = null!;
    private HookedIntents _intents = null!;
    private List<GpsCycleResult> _results = null!;

    /// <summary>The pipeline's intents, with a hook run as a cycle drains them: just after it took the host's changes.</summary>
    private sealed class HookedIntents : IPipelineIntents
    {
        private readonly PipelineIntents _inner = new();
        public Action? OnDrain;
        public void RequestManualYouTurn(bool turnLeft) => _inner.RequestManualYouTurn(turnLeft);
        public void RequestClearYouTurn() => _inner.RequestClearYouTurn();
        public void RequestGuidanceSnap(bool left) => _inner.RequestGuidanceSnap(left);
        public void RequestGuidanceNudge(double deltaMeters) => _inner.RequestGuidanceNudge(deltaMeters);
        public void RequestGuidanceResetNudge() => _inner.RequestGuidanceResetNudge();
        public PipelineIntentBatch Drain()
        {
            var hook = OnDrain;
            OnDrain = null;
            hook?.Invoke();
            return _inner.Drain();
        }
    }

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.Vehicle.AntennaPivot = 0;
        config.Vehicle.AntennaOffset = 0;
        config.Vehicle.AntennaHeight = 0;
        config.Vehicle.Wheelbase = 2.5;
        config.Tool.Width = 8;
        config.NumSections = 1;
        config.Tool.SetSectionWidth(0, 800);
        config.Tool.Overlap = 0;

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
        _intents = new HookedIntents();
        _pipeline = new GpsPipelineService(
            _gpsService, toolPosition, new TrackGuidanceService(),
            sectionControl, coverage, autoSteer,
            new YouTurnGuidanceService(),
            new YouTurnStateMachine(
                new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance,
                    new Geometry.PolygonOffsetService(), config),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, config),
                NullLogger<YouTurnStateMachine>.Instance, config),
            Substitute.For<IAudioService>(),
            _intents,
            headingFusion,
            NullLogger<GpsPipelineService>.Instance,
            config,
            new PositionEstimator());

        _plane = new LocalPlane(_origin, new SharedFieldProperties());
        _pipeline.SetLocalPlane(_plane);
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
    }

    private static TrackModel North(string name, double e) => new()
    {
        Name = name,
        Type = AgOpenWeb.Models.Track.TrackType.ABLine,
        Points = new List<Vec3> { new(e, 0, 0), new(e, 100, 0) },
    };

    private GuidanceSnapshot Cycle(double e, double n)
    {
        var w = _plane.ConvertGeoCoordToWgs84(new GeoCoord(n, e));
        _gpsService.UpdateGpsData(new GpsData
        {
            CurrentPosition = new Position { Latitude = w.Latitude, Longitude = w.Longitude, Heading = 0, Speed = 8 / 3.6 },
            FixQuality = 4,
            IsValid = true,
        });
        return _results[^1].Guidance!;
    }

    [Test]
    public void A_track_pushed_while_a_cycle_runs_is_the_next_cycles_with_its_own_pass_and_nudge()
    {
        // The tractor at 24.2 m east: line A's pass 3 nudged 0.2 m, and line B's pass 7 nudged -0.4 m.
        var a = North("A", 0);
        var b = North("B", -31.4);
        _pipeline.SetActiveTrack(a, passNumber: 3, nudgeOffset: 0.2);
        var first = Cycle(24.2, 40);
        Assert.That(first.ActiveTrack?.Name, Is.EqualTo("A"));

        // B chosen just after a cycle took the host's changes: that cycle finishes on A, and says so.
        _intents.OnDrain = () => _pipeline.SetActiveTrack(b, passNumber: 7, nudgeOffset: -0.4);
        var during = Cycle(24.2, 41);
        var next = Cycle(24.2, 42);

        Assert.Multiple(() =>
        {
            Assert.That(during.ActiveTrack?.Name, Is.EqualTo("A"), "the cycle under way names the track whose pass and nudge it carries");
            Assert.That(during.NudgeOffset, Is.EqualTo(0.2).Within(1e-9));
            Assert.That(next.ActiveTrack?.Name, Is.EqualTo("B"));
            Assert.That(next.HowManyPathsAway, Is.EqualTo(7));
            Assert.That(next.NudgeOffset, Is.EqualTo(-0.4).Within(1e-9));
        });
    }
}
