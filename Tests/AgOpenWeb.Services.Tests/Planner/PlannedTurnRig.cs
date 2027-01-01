// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Sections;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>A planner turn driven to its end: the passes, the path's last heading, and the tractor a few fixes later.</summary>
public sealed record DrivenTurn(int From, int To, double PathEndHeading)
{
    /// <summary>The way the guidance drives the new pass, read a few fixes after the turn completed.</summary>
    public bool? SameWayAfter { get; set; }
    /// <summary>The pass's own heading the way the guidance drives it, at the tractor, then.</summary>
    public double? PassHeadingAfter { get; set; }
    /// <summary>Whether the operator was told anything in the fix the turn completed.</summary>
    public string? NoticeAtCompletion { get; init; }
    /// <summary>Whether, in the fix the turn completed, the end it led to had its answer: a turn planned, or none and why.</summary>
    public bool EndAnsweredAtCompletion { get; init; }
    /// <summary>Whether, in the fix the turn completed, the planner had answered that the end it led to has no turn.</summary>
    public bool NoTurnAheadAtCompletion { get; init; }
}

/// <summary>
/// The app's GPS pipeline with the search planner switched on (Plans/UTURN_PLANNER_BUILD_PLAN.md, 2.3b), on a field
/// of the corpus, the tractor steered by the app at 9 km/h and 10 Hz (a bicycle model, as the spike's walker). The
/// planner answers on the cycle's own thread, so a run is the same every time. Put the tractor on a stretch as an
/// operator would (<see cref="PutOn"/>), drive (<see cref="Fix"/>), and read the turns and the notices.
/// </summary>
public sealed class PlannedTurnRig : IDisposable
{
    private const double Wheelbase = 2.9, SpeedKmh = 9, Dt = 0.1, Hitch = 1.0, Headland = 16;
    private static readonly double Step = SpeedKmh / 3.6 * Dt;
    /// <summary>How far ahead of the tractor a turn asked at the rig's speed leaves its pass: what it drives in the answer time allowed.</summary>
    public static double Ahead => SearchOptions.DrivenInAnswerTime(SpeedKmh / 3.6);

    private readonly GpsService _gps;
    private readonly GpsPipelineService _pipeline;
    private readonly PipelineIntents _intents = new();
    private readonly ToolPositionService _tool;
    private readonly LocalPlane _plane;
    private readonly TrackModel _track;
    private readonly TurnPlannerService _service;
    private readonly TurnJudge _judge;
    private readonly SectionControlService _sections;
    private readonly CoverageMapService _coverage;
    private readonly bool _paint;
    private double _e, _n, _h;
    private bool _executing, _reversing;
    private IReadOnlyList<Vec3>? _drivenPath;
    private int _fromPass, _sinceCompleted = -1;

    public CorpusCase Case { get; }
    /// <summary>The planner the app made for the field, once made (the first fix).</summary>
    public ITurnPlanner? Planner => _service.Planner;

    /// <summary>The stretches the cycle counts as worked.</summary>
    public IReadOnlySet<StretchId> Worked => _pipeline.PlannerLink!.Worked;
    public GpsCycleResult? Last { get; private set; }
    public List<DrivenTurn> Turns { get; } = new();
    /// <summary>Every notice the operator was given, in English, with the pass the guidance was on.</summary>
    public List<(int Pass, string Text)> Notices { get; } = new();
    /// <summary>Every notice as the toast carries it to the page (<see cref="OperatorText.Wire"/>).</summary>
    public List<string> RawNotices { get; } = new();
    /// <summary>The notices but the one of the rig's own set-up: its 16 m headland is narrower than most of these
    /// turns are deep, and the operator is told so once (#1344). What a test means by "nothing was told".</summary>
    public IEnumerable<(int Pass, string Text)> NoticesOfTheTurns => Notices.Where(n => !n.Text.StartsWith("Headland too narrow for the U-turns"));

    /// <summary>Every cycle that failed (the pipeline logs the exception and goes on).</summary>
    public IReadOnlyList<Exception> CycleErrors => _errors.Errors;
    private readonly ErrorLog _errors = new();

    private sealed class ErrorLog : ILogger<GpsPipelineService>
    {
        public readonly List<Exception> Errors = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error && exception != null) Errors.Add(exception);
        }
    }
    internal GpsPipelineService Pipeline => _pipeline;
    /// <summary>The planner's service: on its own worker when the rig was made with <c>inline: false</c>.</summary>
    internal TurnPlannerService Service => _service;

    private readonly List<Vec3>? _headland;
    private Boundary _boundary;

    /// <summary>The host loop gives the cycle the field's headland line again, unchanged, as the app does with every
    /// sync of the guidance state (a turn completed, AutoSteer switched).</summary>
    public void HostSendsTheHeadlandAgain() => _pipeline.SetHeadlandLine(_headland);

    /// <param name="inline">The planner answers on the cycle's thread, as asked (the default: a run is the same every
    /// time); false, on its own worker, as in the app, and its answers come on a later fix.</param>
    /// <param name="stanley">Steer with Stanley in place of pure pursuit.</param>
    /// <param name="configure">Settings of the operator's, set before the planner is made.</param>
    /// <param name="fixesToAnswer">With <paramref name="inline"/>: every answer comes this many fixes after its search
    /// began, one search at a time, as from the planner's worker on slow hardware.</param>
    /// <param name="paint">The sections in Auto and one control tick a fix (as <c>ControlTick</c>): the coverage is
    /// painted where the tool works, and section control is off in the headland.</param>
    /// <param name="fillPosesPerFix">With <paramref name="fixesToAnswer"/>: the poses of the table's filling the worker
    /// has time for in a fix with nothing asked; 0, the table is not filled ahead.</param>
    public PlannedTurnRig(CorpusCase c, bool inline = true, bool stanley = false, Action<ConfigurationStore>? configure = null, int fixesToAnswer = 0, double fillPosesPerFix = 0, bool paint = false)
    {
        Case = c;
        _paint = paint;
        _service = inline
            ? new TurnPlannerService(NullLogger<TurnPlannerService>.Instance, inline: true)
            : new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        if (inline && fixesToAnswer > 0) { _service.FixesToAnswer = _ => fixesToAnswer; _service.FillPosesPerFix = fillPosesPerFix; }
        _judge = new TurnJudge(c.Inputs);
        var rig = c.Rig;
        var cfg = new ConfigurationStore();
        cfg.Vehicle.Wheelbase = Wheelbase; cfg.Vehicle.MaxSteerAngle = 40; cfg.Vehicle.TrackWidth = 1.9;
        cfg.Vehicle.AntennaPivot = 0; cfg.Vehicle.AntennaOffset = 0; cfg.Vehicle.AntennaHeight = 0;
        cfg.Vehicle.ThreePointHitchLength = cfg.Vehicle.FrontHitchLength = Hitch;
        cfg.Tool.Width = rig.Width; cfg.NumSections = 1; cfg.Tool.SetSectionWidth(0, (int)(rig.Width * 100));
        cfg.Tool.Overlap = 0; cfg.Tool.IsToolFrontFixed = false; cfg.Tool.IsToolRearFixed = true;
        cfg.Tool.IsToolTrailing = false; cfg.Tool.IsToolTBT = false; cfg.Tool.WorkingPointFromHitch = 0;
        cfg.Guidance.UTurnRadius = rig.Radius; cfg.Guidance.UTurnDistanceFromBoundary = rig.FromBoundary;
        cfg.Guidance.UTurnStyle = 0;
        cfg.Guidance.IsPurePursuit = !stanley;
        cfg.Connections.IsDualGps = true; cfg.Connections.AutoDualFix = false;
        configure?.Invoke(cfg);

        var fence = c.Field.Fence.ToList();
        _plane = new LocalPlane(new Wgs84(39.5, -8.0), new SharedFieldProperties());
        _gps = new GpsService(); _gps.Start();
        _tool = new ToolPositionService(cfg);
        var coverage = _coverage = new CoverageMapService(cfg);
        coverage.SetFieldBounds(fence.Min(p => p.Easting) - 20, fence.Max(p => p.Easting) + 20, fence.Min(p => p.Northing) - 20, fence.Max(p => p.Northing) + 20);
        var sections = _sections = new SectionControlService(_tool, coverage, cfg);
        var autoSteer = new AutoSteerService(new TrackGuidanceService(), Substitute.For<IUdpCommunicationService>(), _gps, cfg);
        var offset = new PolygonOffsetService();
        _pipeline = new GpsPipelineService(_gps, _tool, new TrackGuidanceService(), sections, coverage, autoSteer,
            new YouTurnGuidanceService(),
            new YouTurnStateMachine(new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance, offset, cfg),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, cfg),
                NullLogger<YouTurnStateMachine>.Instance, cfg),
            Substitute.For<IAudioService>(), _intents, new GpsHeadingFusionService(cfg),
            _errors, cfg, new PositionEstimator(), _service);
        _pipeline.SetLocalPlane(_plane);
        _pipeline.SynchronousMode = true;
        _pipeline.CycleCompleted += r => Last = r;
        _pipeline.Start();
        _pipeline.SetHasActiveField(true);
        _pipeline.SetSimulatorEnabled(true);
        var boundary = _boundary = new Boundary
        {
            OuterBoundary = new BoundaryPolygon { Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(), IsHard = c.Hard },
            InnerBoundaries = c.Field.Obstacles.Select(o => new BoundaryPolygon { Points = o.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList() }).ToList(),
        };
        _pipeline.SetBoundary(boundary);
        var head = offset.CreateInwardOffset(fence, Headland);
        _headland = head is { Count: > 2 } ? offset.CalculatePointHeadings(head) : null;
        _pipeline.SetHeadlandLine(_headland);
        _pipeline.SetHeadlandOn(true);
        if (paint)
        {
            sections.SetFieldContext(new SectionFieldContext(boundary, _headland, true, true));
            sections.SetAllAuto();
        }
        var m = c.Mode;
        _pipeline.SetYouTurnConfig(m.Order == TurnOrder.Normal ? m.SkipRows : Math.Max(1, m.SkipRows), m.Order == TurnOrder.Snake, Headland, Headland,
            isAlternateSkipMode: m.Order == TurnOrder.Alternate);
        var pts = c.Field.Tracks[c.Track].Points;
        if (pts.Count == 2)
        {
            double h = Math.Atan2(pts[1].Easting - pts[0].Easting, pts[1].Northing - pts[0].Northing);
            _track = TrackModel.FromABLine("AB", new Vec3(pts[0].Easting, pts[0].Northing, h), new Vec3(pts[1].Easting, pts[1].Northing, h));
        }
        else _track = TrackModel.FromCurve("Curve", CurveProcessing.CalculateHeadings(pts.ToList()));
        _pipeline.SetActiveTrack(_track, 0, 0);
        _pipeline.SetYouTurnEnabled(true);
        // The app makes its planner from the first fixes with a field and a track (here, on the track's first point).
        _e = pts[0].Easting; _n = pts[0].Northing;
        _h = Math.Atan2(pts[1].Easting - pts[0].Easting, pts[1].Northing - pts[0].Northing);
        for (int i = 0; i < 3 && Planner == null; i++) Cycle();
        for (int i = 0; i < 1000 && Planner == null; i++) { Thread.Sleep(10); Cycle(); }
    }

    /// <summary>The operator marks a round obstacle on the map; the cycle has it from the next fix.</summary>
    public void MarkObstacle(Vec2 middle, double radius)
    {
        var ring = Enumerable.Range(0, 16).Select(i => i * Math.PI / 8)
            .Select(a => new BoundaryPoint(middle.Easting + radius * Math.Sin(a), middle.Northing + radius * Math.Cos(a), 0));
        _boundary = new Boundary
        {
            OuterBoundary = _boundary.OuterBoundary,
            InnerBoundaries = [.. _boundary.InnerBoundaries, new BoundaryPolygon { Points = ring.ToList() }],
        };
        _pipeline.SetBoundary(_boundary);
    }

    /// <summary>The operator presses the manual U-turn button, left or right; it is taken on the next fix.</summary>
    public void Manual(bool left) => _intents.RequestManualYouTurn(left);

    /// <summary>The tractor put on a pass at <paramref name="s"/> metres along it (the way the track runs), heading
    /// <paramref name="way"/>, AutoSteer off for three fixes and then on, as an operator starts a pass. The planner is
    /// made on the first fix. <paramref name="arrowLeft"/> is the operator's U-turn arrow, if pressed.</summary>
    public void PutOn(int pass, double s, Along way, bool? arrowLeft = null)
    {
        _pipeline.SetAutoSteerEngaged(false);
        _intents.RequestClearYouTurn();
        _pipeline.SetActiveTrack(_track, pass, 0);
        var p = PointOn(pass, s, way);
        _e = p.Easting; _n = p.Northing; _h = p.Heading;
        for (int i = 0; i < 3; i++) Cycle();
        if (arrowLeft is { } left) _pipeline.SetNextUTurnDirectionLeftOverride(left);
        _pipeline.SetAutoSteerEngaged(true);
        _executing = false; _drivenPath = null; _sinceCompleted = -1;
    }

    /// <summary>The tractor put at <paramref name="pose"/> with the guidance on <paramref name="pass"/>, AutoSteer off
    /// for three fixes and then on: a pass the planner need not have (the operator's lateral move takes the line there).</summary>
    public void PutAt(int pass, Vec3 pose)
    {
        _pipeline.SetAutoSteerEngaged(false);
        _intents.RequestClearYouTurn();
        _pipeline.SetActiveTrack(_track, pass, 0);
        _e = pose.Easting; _n = pose.Northing; _h = pose.Heading;
        for (int i = 0; i < 3; i++) Cycle();
        _pipeline.SetAutoSteerEngaged(true);
        _executing = false; _drivenPath = null; _sinceCompleted = -1;
    }

    private Vec3 PointOn(int pass, double s, Along way) =>
        (Planner ?? throw new InvalidOperationException("the app made no planner for this field")).PointOn(pass, s, way);

    /// <summary>One fix, the tractor steered by the app.</summary>
    public GpsCycleResult Fix()
    {
        var r = Cycle();
        Note(r);
        var yt = r.YouTurn;
        bool nowExecuting = yt?.IsExecuting == true;
        if (nowExecuting && !_executing && yt!.TurnPath is { Count: > 2 } path) { _drivenPath = path.ToList(); _fromPass = r.Guidance?.HowManyPathsAway ?? 0; }
        if (_executing && !nowExecuting && _drivenPath != null && _pipeline.IsAutoSteerEngaged)
        {
            var a = _drivenPath[^2]; var b = _drivenPath[^1];
            Turns.Add(new DrivenTurn(_fromPass, r.Guidance?.HowManyPathsAway ?? _fromPass, Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing))
                { NoticeAtCompletion = r.YouTurnNotice, EndAnsweredAtCompletion = _pipeline.PlannerDrive?.End is { } end && end != EndOutcome.Asking, NoTurnAheadAtCompletion = _pipeline.PlannerDrive?.End == EndOutcome.NoTurn });
            _drivenPath = null;
            _sinceCompleted = 0;
        }
        _executing = nowExecuting;
        // Read the way the new pass is driven a few fixes after the turn completed.
        if (_sinceCompleted >= 0 && ++_sinceCompleted == 5 && r.Guidance is { } g && Turns.Count > 0)
        {
            var line = _judge.Line(g.HowManyPathsAway, Along.WithTrack);
            if (line.Count >= 2)
            {
                double h = line.Project(_e, _n).Heading + (g.IsHeadingSameWay ? 0 : Math.PI);
                Turns[^1].SameWayAfter = g.IsHeadingSameWay;
                Turns[^1].PassHeadingAfter = h;
            }
            _sinceCompleted = -1;
        }
        double steer = _pipeline.SimulatorSteerAngle;
        _h += Step / Wheelbase * Math.Tan(steer * Math.PI / 180.0);
        _e += Math.Sin(_h) * Step; _n += Math.Cos(_h) * Step;
        return r;
    }

    /// <summary>The tractor backed up straight for <paramref name="metres"/>, at the rig's speed, AutoSteer left on:
    /// the operator reverses (the heading is the dual antenna's, the way the tractor faces).</summary>
    public void Reverse(double metres)
    {
        _reversing = true;
        try
        {
            for (double d = 0; d < metres; d += Step)
            {
                var r = Cycle();
                Note(r);
                _e -= Math.Sin(_h) * Step; _n -= Math.Cos(_h) * Step;
            }
        }
        finally { _reversing = false; }
    }

    /// <summary>The tractor put down on the turn planned ahead, <paramref name="metres"/> along its path, heading along
    /// it: a turn joined part-way (an offset rig reaches its turn late, J8).</summary>
    public void JoinPlannedTurn(double metres)
    {
        var path = Last?.YouTurn?.TurnPath ?? throw new InvalidOperationException("no turn planned");
        double along = 0;
        int i = 1;
        for (; i < path.Count; i++)
        {
            along += Math.Sqrt((path[i].Easting - path[i - 1].Easting) * (path[i].Easting - path[i - 1].Easting)
                + (path[i].Northing - path[i - 1].Northing) * (path[i].Northing - path[i - 1].Northing));
            if (along >= metres) break;
        }
        var p = path[Math.Min(i, path.Count - 1)];
        _e = p.Easting; _n = p.Northing; _h = p.Heading;
    }

    private void Note(GpsCycleResult r)
    {
        if (r.YouTurnNotice is not { Length: > 0 } note) return;
        RawNotices.Add(note);
        Notices.Add((r.Guidance?.HowManyPathsAway ?? int.MinValue, OperatorText.English(note)));
    }

    /// <summary>Fixes until <paramref name="until"/> holds or <paramref name="max"/> fixes have gone; whether it held.</summary>
    public bool DriveUntil(Func<GpsCycleResult, bool> until, int max)
    {
        for (int i = 0; i < max; i++)
            if (until(Fix())) return true;
        return false;
    }

    public bool AutoSteerOn => _pipeline.IsAutoSteerEngaged;
    /// <summary>Whether the job's coverage has the point (with <c>paint</c>).</summary>
    public bool Covered(double e, double n) => _coverage.IsPointCovered(e, n);
    public double FenceDistance => _judge.FenceDistance(_e, _n);
    public double ObstacleDistance => _judge.ObstacleDistance(_e, _n);
    public Vec2 Position => new(_e, _n);
    /// <summary>The tractor's heading, radians clockwise from north.</summary>
    public double Heading => _h;

    private GpsCycleResult Cycle()
    {
        if (_service.FixesToAnswer != null) _service.NextFix();
        _tool.Update(new Vec3(_e, _n, _h), _h);
        if (_paint) _sections.Update(_tool.ToolPosition, _tool.ToolHeading, _h, SpeedKmh / 3.6);
        var w = _plane.ConvertGeoCoordToWgs84(new GeoCoord(_n, _e));
        double deg = _h * 180 / Math.PI % 360; if (deg < 0) deg += 360;
        _gps.UpdateGpsData(new GpsData
        {
            CurrentPosition = new Position { Latitude = w.Latitude, Longitude = w.Longitude, Easting = _e, Northing = _n, Heading = deg, Speed = SpeedKmh / 3.6 * (_reversing ? -1 : 1) },
            FixQuality = 4, HasDualHeading = true, ImuHeading = deg, ImuValid = true,
            SentenceType = GpsSentenceType.Simulator, IsValid = true,
        });
        return Last!;
    }

    /// <summary>The smallest angle between two headings, radians.</summary>
    public static double AngleBetween(double a, double b) => Math.Abs(Math.IEEERemainder(a - b, 2 * Math.PI));

    public void Dispose()
    {
        _pipeline.Stop();
        _gps.Stop();
        _service.Dispose();
    }
}
