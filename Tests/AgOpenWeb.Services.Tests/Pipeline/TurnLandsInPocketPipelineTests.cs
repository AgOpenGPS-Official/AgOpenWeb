// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// A U-turn that lands on a pass which ends again just after it. Beside a hard fence a
/// pass ends where the rig does not fit (<see cref="PassEnds.RigFits"/>); the landing test measures
/// the next pass's crop from the end at this end only, so a turn could land in a pocket of the next
/// pass, a few metres before a bump of the fence the implement does not fit past. The next turn
/// there was refused (it would start behind the tractor) and AutoSteer went off a moment after the
/// hand-back (a tester's field, the farm job harness, 1 Dec 2026: an 8 m front boom, the job
/// stopped at 4.6 %). A turn whose landing leaves less than the landing length
/// (<see cref="YouTurnPathingService.MinLandingLength"/>) before that pass ends again is not made,
/// and the operator is told why at the end of the pass they are on.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class TurnLandsInPocketPipelineTests
{
    private const double Wheelbase = 2.9;
    private const double SpeedKmh = 8;
    private const double Hitch = 1.0;        // the implement's working line behind the pivot
    private const double Reach = 1.5;        // half the 3 m implement
    private const double FromBoundary = 2.8; // the U-turn distance from boundary
    private const double PassEasting = Reach; // pass 0 runs half the implement east of the AB line
    private const double TipClear = 0.7;     // the tip of the bay, from the pass

    private readonly Wgs84 _origin = new(43.7128, -74.006);
    private LocalPlane _plane = null!;
    private GpsService _gpsService = null!;
    private ToolPositionService _toolPosition = null!;
    private GpsPipelineService _pipeline = null!;
    private List<GpsCycleResult> _results = null!;
    private TurnLog _turnLog = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.Vehicle.AntennaPivot = 0;
        config.Vehicle.AntennaOffset = 0;
        config.Vehicle.AntennaHeight = 0;
        config.Vehicle.Wheelbase = Wheelbase;
        config.Tool.Width = 2 * Reach;
        config.NumSections = 1;
        config.Tool.SetSectionWidth(0, (int)(2 * Reach * 100));
        config.Tool.Overlap = 0;
        config.Tool.IsToolFrontFixed = false;
        config.Tool.IsToolRearFixed = true;
        config.Tool.IsToolTrailing = false;
        config.Tool.IsToolTBT = false;
        config.Vehicle.ThreePointHitchLength = config.Vehicle.FrontHitchLength = Hitch;
        config.Vehicle.TrackWidth = 1.9;
        config.Tool.WorkingPointFromHitch = 0;
        config.Guidance.UTurnRadius = 6;
        config.Guidance.UTurnDistanceFromBoundary = FromBoundary;

        _gpsService = new GpsService();
        _gpsService.Start();
        var toolPosition = _toolPosition = new ToolPositionService(config);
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
                    new Geometry.PolygonOffsetService(), config),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, config),
                _turnLog = new TurnLog(), config),
            Substitute.For<IAudioService>(),
            new PipelineIntents(),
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


    // A field from x -60 to 40 and y -150 to 150, with a bay from the west side whose tip is
    // tipClear m west of pass -1's line at y tipNorthing; U-turns on, turning west onto pass -1,
    // AutoSteer on pass 0 going north.
    private void Open(double tipNorthing, bool hard = true, double tipClear = TipClear)
    {
        double tipEasting = PassEasting - 2 * Reach - tipClear;
        var fence = new List<Vec3>
        {
            new(-60, -150, 0), new(40, -150, 0), new(40, 150, 0), new(-60, 150, 0),
            new(-60, tipNorthing + 30, 0), new(tipEasting, tipNorthing, 0), new(-60, tipNorthing - 30, 0),
        };
        _pipeline.SetHasActiveField(true);
        _pipeline.SetBoundary(new Boundary
        {
            OuterBoundary = new BoundaryPolygon
            {
                Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(),
                IsHard = hard,
            },
        });
        _pipeline.SetActiveTrack(Models.Track.Track.FromABLine("AB", new Vec3(0, -150, 0), new Vec3(0, 150, 0)), 0, 0);
        _pipeline.SetYouTurnConfig(uTurnSkipRows: 0, isSkipWorkedMode: false,
            headlandCalculatedWidth: 10, headlandDistance: 10, isAlternateSkipMode: false);
        _pipeline.SetYouTurnEnabled(true);
        _pipeline.SetNextUTurnDirectionLeftOverride(true);
        _pipeline.SetAutoSteerEngaged(true);
    }

    private GpsCycleResult Cycle(double e, double n, double headingRad)
    {
        _toolPosition.Update(new Vec3(e, n, headingRad), headingRad);
        var w = _plane.ConvertGeoCoordToWgs84(new GeoCoord(n, e));
        _gpsService.UpdateGpsData(new GpsData
        {
            CurrentPosition = new Position
            {
                Latitude = w.Latitude, Longitude = w.Longitude,
                Heading = headingRad * 180.0 / Math.PI, Speed = SpeedKmh / 3.6,
            },
            FixQuality = 4,
            IsValid = true,
        });
        return _results[^1];
    }

    // Drives pass 0 north from y 0 to y 145 (the turn line is at 147.2). Returns what the operator
    // was told, whether a turn started and whether AutoSteer went off.
    private (List<string> Notices, bool TurnStarted, GpsCycleResult? Off) DrivePass()
    {
        double e = PassEasting, n = 0, h = 0, step = SpeedKmh / 3.6 * 0.1;
        var notices = new List<string>();
        while (n < 145)
        {
            var r = Cycle(e, n, h);
            if (r.YouTurnNotice is { } s && !notices.Contains(s)) notices.Add(s);
            if (r.AutoSteerDisengagedThisCycle) return (notices, false, r);
            if (r.YouTurn?.IsExecuting == true) return (notices, true, null);
            double steer = (r.Guidance?.SteerAngle ?? 0) * Math.PI / 180.0;
            h += step / Wheelbase * Math.Tan(steer);
            e += Math.Sin(h) * step;
            n += Math.Cos(h) * step;
        }
        return (notices, false, null);
    }

    // The turn lands on pass -1 at y 122 going south; the implement does not fit past the tip at y 100,
    // so pass -1 ends again 19 m after the landing. Without the rule the turn was made.
    [Test]
    public void No_turn_lands_on_a_pass_that_ends_again_just_after_it()
    {
        Open(tipNorthing: 100);
        var (notices, started, off) = DrivePass();

        Assert.That(off, Is.Null, $"AutoSteer stayed on: {off?.DisengageReason}");
        Assert.That(started, Is.False, "no U-turn into the pocket");
        Assert.That(notices, Has.Some.Contains("it ends again"), string.Join(" | ", notices));
    }

    // With the tip 10 m further south the landing has 31 m of the pass before it ends again: the
    // turn is made.
    [Test]
    public void A_turn_with_room_on_the_next_pass_after_it_is_made()
    {
        Open(tipNorthing: 90);
        var (notices, started, off) = DrivePass();

        Assert.That(off, Is.Null, $"AutoSteer stayed on: {off?.DisengageReason}");
        Assert.That(started, Is.True, string.Join(" | ", notices));
        Assert.That(notices, Has.None.Contains("it ends again"));
    }

    // The test runs once per turn built, and an end where no turn was made is built again every
    // 1.5 s (15 GPS cycles, YouTurnStateMachine.TriedJustNow), not on every cycle: over the whole
    // pass, about 650 cycles from 145 m before the end, the turn is built and refused at most once
    // every 15 cycles.
    [Test]
    public void The_refused_turn_is_built_again_only_every_15_cycles()
    {
        Open(tipNorthing: 100);
        DrivePass();

        int refused = _turnLog.Lines.Count(l => l.Contains("before that pass ends again"));
        int cycles = _results.Count;
        TestContext.Out.WriteLine($"{refused} turns built and refused in {cycles} cycles");
        Assert.That(refused, Is.GreaterThanOrEqualTo(1));
        Assert.That(refused, Is.LessThanOrEqualTo(cycles / 15 + 1), $"{refused} refusals in {cycles} cycles");
    }

    // A soft fence is not the implement's limit: the pass does not end at the tip, and the turn is made.
    [Test]
    public void Beside_a_soft_fence_the_turn_is_made()
    {
        Open(tipNorthing: 100, hard: false);
        var (notices, started, off) = DrivePass();

        Assert.That(off, Is.Null, $"AutoSteer stayed on: {off?.DisengageReason}");
        Assert.That(started, Is.True, string.Join(" | ", notices));
    }

    /// <summary>The state machine's log lines, to count the turns built and refused.</summary>
    private sealed class TurnLog : ILogger<YouTurnStateMachine>
    {
        public List<string> Lines { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }
}
