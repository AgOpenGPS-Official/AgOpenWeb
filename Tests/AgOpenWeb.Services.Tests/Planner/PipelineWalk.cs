// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.Guidance;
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
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>A turn the app drove in a walk: the pass left and the pass landed on, and the judge's verdict.</summary>
public sealed record PipelineTurn(int From, Along Way, int To, Along LandWay, StretchId? Onto, bool OntoWorked, Verdict Verdict)
{
    /// <summary>The path and where the tractor was when it was planned; kept only when asked for (to draw a turn).</summary>
    public IReadOnlyList<Vec3>? Path { get; init; }
    public Vec3 PlannedAt { get; init; }
    /// <summary>How the turn was driven. Metres driven on AutoSteer since the turn before completed (NaN: the
    /// operator drove in between); how far off the turn's first leg and how many degrees off its heading the tractor
    /// was where the turn began; the furthest it came off the path; the nearest it came to the fence (negative: outside).</summary>
    public double SinceLanding { get; init; } = double.NaN;
    public double OffAtStart { get; init; }
    public double DegreesOffAtStart { get; init; }
    public double OffPathMost { get; init; }
    public double FenceLeast { get; init; }
}

/// <summary>What a walk of the app through its pipeline found.</summary>
public sealed class PipelineWalkResult
{
    public List<PipelineTurn> Turns { get; } = new();
    /// <summary>Where the walk went on by hand: from which stretch (null off every stretch) to which, and why.</summary>
    public List<(StretchId? From, StretchId To, string Why)> HandMoves { get; } = new();
    /// <summary>The turns and the moves by hand, in the order they came (as <see cref="WalkResult.Steps"/>).</summary>
    public List<WalkStep> Steps { get; } = new();
    /// <summary>Metres of the planner's stretches driven on AutoSteer, outside a turn: before the first move by hand, and in all.</summary>
    public double MetresBeforeHand, Metres;
    /// <summary>Metres driven on AutoSteer over a stretch already driven its whole length (not in <see cref="Metres"/>).</summary>
    public double Redriven;
    /// <summary>Stretches never driven, though the walk went to each by hand.</summary>
    public List<StretchId> Unworked { get; } = new();
    /// <summary>The metres driven of each stretch.</summary>
    public Dictionary<StretchId, double> Driven { get; } = new();
    /// <summary>Moves by hand the app had said nothing about (no notice since the last turn or move by hand).</summary>
    public int Silent;
    /// <summary>What happened, in order, each with its cycle: a turn started and done, a notice and the stretch it was
    /// taken for, a stretch worked, a move by hand. To see why a walk went as it did.</summary>
    public List<string> Events { get; } = new();
    /// <summary>Where the app first asked its planner for a turn before each step (keyed by the step's index), as the
    /// tractor was then: where a step parted from the plain walk's, the plain walk's turn is asked again from here.</summary>
    public Dictionary<int, Vec3> AskedFrom { get; } = new();
    /// <summary>The turns the app's planner refused before each step (keyed by the step's index): the stretch asked for
    /// (as the app names it), where the tractor was, and why. The app asks one stretch a fix, the later ones from
    /// further on.</summary>
    public Dictionary<int, List<(string Onto, Vec3 At, string Why)>> Refused { get; } = new();
    /// <summary>How the app's own notices read, with how often each came.</summary>
    public Dictionary<string, int> Notices { get; } = new();
    /// <summary>Turns abandoned by hand while driven (left the field by 30 m, or not done in a kilometre).</summary>
    public int Abandoned;
    /// <summary>The GPS cycle's own time, in milliseconds: every cycle of the walk.</summary>
    public double CycleMeanMs, CycleMaxMs; public int Cycles, CyclesOver10Ms, CyclesOver50Ms;
    public string End = "";
}

/// <summary>
/// The pipeline walk (Plans/UTURN_PLANNER_BUILD_PLAN.md, 2.6): the app walked over a field of the corpus, with the
/// present U-turn method or the search planner switched on, for the comparison with the planner's plain walk
/// (<see cref="PlainWalk"/>). The app's own GPS pipeline, with the state machine and the turn builder, is driven
/// offline by a bicycle model at 9 km/h and 10 Hz, steered by the app's guidance, as the spike's walker did
/// (Plans/UTURN_PLANNER_PLAN.md, S1). What is measured is the plain walk's measure: the planner's stretches, each
/// turn judged by <see cref="TurnJudge"/>, and where the app has no turn the walk goes on by hand, as an operator
/// does, to the nearest end of the nearest stretch not worked, with the same rule as the plain walk.
/// <para>With the planner the operator does as the plain walk: told there is no turn, they take over as the tractor
/// leaves the stretch it was told of (at once off every stretch), and the nearest stretch is measured from that
/// stretch's end; the stretches a turn leaves and lands on are worked. So the two walks go the same way unless the
/// app does something else than its planner: the wiring, the following, or where a real tractor can ask from
/// (<see cref="WalkComparison"/>).</para>
/// <para>The walk goes on by hand also when AutoSteer goes off, when the tractor leaves the field or drives onto an
/// obstacle outside a turn, when a turn takes it 30 m out of the field or is not done in a kilometre, and when it has
/// driven 10 km with no turn. Everything is made new for each walk: walks may run side by side.</para>
/// </summary>
public sealed class PipelineWalk
{
    private const double Wheelbase = 2.9, Dt = 0.1, Hitch = 1.0, Headland = 16;
    private const int MaxCycles = 3_000_000, NoTurnCycles = 40_000, TurnCycles = 4_000;
    /// <summary>The walk's speed, km/h, and how far the tractor goes in a fix (10 Hz).</summary>
    private readonly double _kmh, Step;

    /// <summary>A planner search's time on the Pi 4B, per pose: the 99th centile of the bench (~/planner-cost, 5 Dec
    /// 2026: median 41 µs, 90th 73 µs); Quinta Torta's obstacles with the 21 m rig ran to 400 µs.</summary>
    public const double PiMicrosecondsPerPose = 125;

    private readonly CorpusCase _case;
    private readonly ITurnPlanner _table;
    private readonly TurnJudge _judge;
    private readonly GpsService _gps;
    private readonly GpsPipelineService _pipeline;
    private readonly PipelineIntents _intents = new();
    private readonly ToolPositionService _tool;
    private readonly CoverageMapService _coverage;
    private readonly LocalPlane _plane;
    private readonly TrackModel _track;
    private bool _painting, _keepPaths;
    private GpsCycleResult? _last;

    private readonly TurnPlannerService? _planner;
    private readonly StateMachineLog _said = new();

    /// <param name="planner">With the search planner switched on (Plans/UTURN_PLANNER_BUILD_PLAN.md, Phase 2): the
    /// pipeline plans its turns with it, answering on the cycle's own thread so a walk is the same every run.</param>
    private PipelineWalk(CorpusCase c, ITurnPlanner table, bool planner = false, double kmh = 9, bool piTime = false)
    {
        _kmh = kmh; Step = kmh / 3.6 * Dt;
        _planner = planner ? new TurnPlannerService(NullLogger<TurnPlannerService>.Instance, inline: true) : null;
        // As on the Pi: an answer comes the fixes its search takes there, and never on the fix it was asked (the app
        // reads the worker's answer on its next fix at the earliest).
        if (_planner != null && piTime)
            _planner.FixesToAnswer = a => a is TurnAnswer t
                ? (int)Math.Ceiling(t.Report.Poses * PiMicrosecondsPerPose / 1000.0 / (Dt * 1000))
                : 1;
        // And the worker with nothing asked of it fills the table of turns at the Pi's speed.
        if (_planner != null && piTime) _planner.FillPosesPerFix = Dt * 1e6 / PiMicrosecondsPerPose;
        _case = c; _table = table; _judge = new TurnJudge(c.Inputs);
        var rig = c.Rig;
        var cfg = new ConfigurationStore();
        cfg.Vehicle.Wheelbase = Wheelbase; cfg.Vehicle.MaxSteerAngle = 40; cfg.Vehicle.TrackWidth = 1.9;
        cfg.Vehicle.AntennaPivot = 0; cfg.Vehicle.AntennaOffset = 0; cfg.Vehicle.AntennaHeight = 0;
        cfg.Vehicle.ThreePointHitchLength = cfg.Vehicle.FrontHitchLength = Hitch;
        cfg.Tool.Width = rig.Width; cfg.NumSections = 1; cfg.Tool.SetSectionWidth(0, (int)(rig.Width * 100));
        cfg.Tool.Overlap = 0; cfg.Tool.IsToolFrontFixed = false; cfg.Tool.IsToolRearFixed = true;
        cfg.Tool.IsToolTrailing = false; cfg.Tool.IsToolTBT = false; cfg.Tool.WorkingPointFromHitch = 0;
        cfg.Guidance.UTurnRadius = rig.Radius; cfg.Guidance.UTurnDistanceFromBoundary = rig.FromBoundary;
        // The landing room is the Extension: the app's planner has the room the case (and the walk's judge) has.
        cfg.Guidance.UTurnExtension = c.Inputs.Settings.LandingRoom;
        cfg.Guidance.UTurnStyle = 0;
        cfg.Connections.IsDualGps = true; cfg.Connections.AutoDualFix = false;

        var fence = c.Field.Fence.ToList();
        // The corpus is in metres about an origin; the pipeline wants a plane to put the fixes on.
        _plane = new LocalPlane(new Wgs84(39.5, -8.0), new SharedFieldProperties());
        _gps = new GpsService(); _gps.Start();
        _tool = new ToolPositionService(cfg);
        _coverage = new CoverageMapService(cfg);
        _coverage.SetFieldBounds(fence.Min(p => p.Easting) - 20, fence.Max(p => p.Easting) + 20, fence.Min(p => p.Northing) - 20, fence.Max(p => p.Northing) + 20);
        var sections = new SectionControlService(_tool, _coverage, cfg);
        var autoSteer = new AutoSteerService(new TrackGuidanceService(), Substitute.For<IUdpCommunicationService>(), _gps, cfg);
        var offset = new PolygonOffsetService();
        _pipeline = new GpsPipelineService(_gps, _tool, new TrackGuidanceService(), sections, _coverage, autoSteer,
            new YouTurnGuidanceService(),
            new YouTurnStateMachine(new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance, offset, cfg),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, cfg),
                NullLogger<YouTurnStateMachine>.Instance, cfg),
            Substitute.For<IAudioService>(), _intents, new GpsHeadingFusionService(cfg),
            _said, cfg, new PositionEstimator(), _planner);
        _pipeline.SetLocalPlane(_plane);
        _pipeline.SynchronousMode = true;
        _pipeline.CycleCompleted += r => _last = r;
        _pipeline.Start();
        _pipeline.SetHasActiveField(true);
        _pipeline.SetSimulatorEnabled(true);
        _pipeline.SetBoundary(new Boundary
        {
            OuterBoundary = new BoundaryPolygon { Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(), IsHard = c.Hard },
            InnerBoundaries = c.Field.Obstacles.Select(o => new BoundaryPolygon { Points = o.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList() }).ToList(),
        });
        // The job harness's headland: 16 m in from the whole boundary (the sections and the lift; the turns use the turn line).
        var head = offset.CreateInwardOffset(fence, Headland);
        _pipeline.SetHeadlandLine(head is { Count: > 2 } ? offset.CalculatePointHeadings(head) : null);
        _pipeline.SetHeadlandOn(true);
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
    }

    /// <summary>Walks a case from a stretch, the work going <paramref name="across"/> (+1 / -1: to higher or lower passes).
    /// With <paramref name="byHand"/> false the walk ends where it would first go on by hand.</summary>
    /// <param name="planner">The app with the search planner switched on, in place of the present method.</param>
    /// <param name="kmh">The walk's speed.</param>
    /// <param name="piTime">Each planner answer comes as many fixes after it was asked as its search would take on the Pi 4B.</param>
    public static PipelineWalkResult Run(CorpusCase c, ITurnPlanner table, StretchId start, Along way, int across, bool byHand = true,
        bool keepPaths = false, bool planner = false, double kmh = 9, bool piTime = false)
    {
        var walk = new PipelineWalk(c, table, planner, kmh, piTime) { _keepPaths = keepPaths };
        try { return walk.Walk(start, way, across, byHand); }
        finally { walk._pipeline.Stop(); walk._gps.Stop(); walk._planner?.Dispose(); }
    }

    /// <param name="standing">The tractor standing (speed 0): put on a pass, it is lined up and AutoSteer engaged.</param>
    private GpsCycleResult Cycle(double e, double n, double h, bool standing = false)
    {
        _planner?.NextFix();
        _tool.Update(new Vec3(e, n, h), h);
        var w = _plane.ConvertGeoCoordToWgs84(new GeoCoord(n, e));
        double deg = h * 180 / Math.PI; if (deg < 0) deg += 360;
        _gps.UpdateGpsData(new GpsData
        {
            CurrentPosition = new Position { Latitude = w.Latitude, Longitude = w.Longitude, Easting = e, Northing = n, Heading = deg, Speed = standing ? 0 : _kmh / 3.6 },
            FixQuality = 4, HasDualHeading = true, ImuHeading = deg, ImuValid = true,
            SentenceType = GpsSentenceType.Simulator, IsValid = true,
        });
        return _last!;
    }

    /// <summary>The way a tractor heading <paramref name="h"/> drives a pass.</summary>
    private Along WayOn(int pass, double e, double n, double h)
    {
        var line = _judge.Line(pass, Along.WithTrack);
        if (line.Count < 2) return Along.WithTrack;
        return Math.Cos(line.Project(e, n).Heading - h) >= 0 ? Along.WithTrack : Along.AgainstTrack;
    }

    /// <summary>The app's log line for a turn its planner refused: the stretch asked for, and why.</summary>
    private static readonly System.Text.RegularExpressions.Regex RefusedLine =
        new(@"^\[YouTurn\] Planner: no turn from .+? onto (pass -?\d+(?: stretch \d+)?): (.*)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    private Stretch? StretchAt(int pass, Along way, double e, double n, bool onIt = false) => StretchAt(_table, pass, way, e, n, onIt);

    /// <summary>The stretch of <paramref name="pass"/> at (<paramref name="e"/>, <paramref name="n"/>): with
    /// <paramref name="onIt"/>, only the one the tractor is on; else also the one ahead of it in a gap (a turn's landing
    /// may be a little short of its stretch).</summary>
    internal static Stretch? StretchAt(ITurnPlanner table, int pass, Along way, double e, double n, bool onIt)
    {
        if (table.PassRange is not { } r || pass < r.Lowest || pass > r.Highest) return null;
        var place = table.Locate(new Vec2(e, n), pass, way);
        if (onIt && place.Kind != PlaceKind.OnStretch) return null;
        return place.Stretch is { } id ? table.Stretches(id.Pass).FirstOrDefault(q => q.Id == id) : null;
    }

    private PipelineWalkResult Walk(StretchId startId, Along startWay, int across, bool byHand)
    {
        var res = new PipelineWalkResult();
        var metres = res.Driven;
        var done = new HashSet<StretchId>();       // driven (5 m, or the whole of a shorter one), or gone to by hand
        var start = _table.Stretches(startId.Pass).First(q => q.Id == startId);
        var cycleMs = new List<float>(200_000);

        double e = 0, n = 0, h = 0, steer = 0;
        int pass = startId.Pass;
        Along way = startWay;
        StretchId? on = startId;

        // The tractor put on a stretch's first metre, AutoSteer off for three fixes (the guidance takes the nearest pass),
        // then on, the U-turn arrow to the side the work goes.
        TurnTable? Turns() => (_planner?.Planner as TurnPlanner)?.Turns;

        void PutOn(Stretch s, Along w)
        {
            _pipeline.SetAutoSteerEngaged(false);
            _intents.RequestClearYouTurn();
            // A metre in (half a stretch shorter than two): the plain walk starts at the entry itself.
            var p = _table.PointOn(s.Id.Pass, s.Entry(w) + (int)w * Math.Min(1.0, s.Length / 2), w);
            e = p.Easting; n = p.Northing; h = p.Heading; steer = 0;
            pass = s.Id.Pass; way = w; on = s.Id;
            _pipeline.SetActiveTrack(_track, s.Id.Pass, 0);
            // Standing: a tractor does not move sideways onto the next pass in a fix. Moved there at speed, the app's dual
            // heading check read the jump (under 10 m) as travel across the antenna's heading, and on Baetas, put on pass
            // after pass 6 m apart, AutoSteer went off.
            for (int i = 0; i < 3; i++) Cycle(e, n, h, standing: true);
            // Work to the side with a stretch still to do, the walk's side first.
            int side = across;
            bool Open(int a)
            {
                if (_table.PassRange is not { } r) return false;
                for (int k = pass + a; k >= r.Lowest && k <= r.Highest; k += a)
                    if (_table.Stretches(k).Any(q => !done.Contains(q.Id))) return true;
                return false;
            }
            if (!Open(side) && Open(-side)) side = -side;
            bool rightIsUp = w == Along.WithTrack;
            _pipeline.SetNextUTurnDirectionLeftOverride(side > 0 ? !rightIsUp : rightIsUp);
            _pipeline.SetAutoSteerEngaged(true);
        }

        PutOn(start, startWay);
        done.Add(startId);

        bool executing = false, told = false;
        string? lastNote = null; int c = 0;
        int sinceEvent = 0, turnCycles = 0;
        IReadOnlyList<Vec3>? turnPath = null; int turnFrom = pass; Along turnWay = way; Vec3 turnPose = default;
        // How each turn is driven (PipelineTurn): since the landing before, off the line where it began, off its path, the fence.
        double sinceLanding = double.NaN, drivenSince = double.NaN, offAtStart = 0, degreesOffAtStart = 0, offPathMost = 0, fenceLeast = 0; int turnProgress = 0;
        // Where the tractor was when the turn now planned was first planned: the judge's "behind the tractor" is from there.
        Vec3? plannedAt = null;

        // The stretch the app said had no turn at its end (and the way): the operator takes over as the tractor leaves it.
        StretchId? toldOn = null; Along toldWay = way; string? toldNote = null;

        // No turn from here: to the nearest end of the nearest stretch not yet done, as the plain walk does, measured
        // from where the plain walk measures (the end of the stretch left, when it is known), else from the tractor.
        bool GoByHand(string why, StretchId? leftStretch = null, Along leftWay = Along.WithTrack)
        {
            if (!told) { res.Silent++; why += " (nothing said)"; }
            if (!byHand) { res.End = why; return false; }
            if (_table.PassRange is not { } range) { res.End = why; return false; }
            Stretch? best = null; Along bestWay = way; double bestD = double.MaxValue;
            double fromE = e, fromN = n;
            if (leftStretch is { } ls && _table.Stretches(ls.Pass).FirstOrDefault(q => q.Id == ls) is { } left)
            {
                var exit = _table.PointOn(ls.Pass, left.Exit(leftWay), leftWay);
                fromE = exit.Easting; fromN = exit.Northing;
            }
            for (int k = range.Lowest; k <= range.Highest; k++)
                foreach (var q in _table.Stretches(k))
                {
                    if (done.Contains(q.Id)) continue;
                    foreach (var w in new[] { Along.WithTrack, Along.AgainstTrack })
                    {
                        var at = _table.PointOn(k, q.Entry(w), w);
                        double d = Math.Sqrt(Math.Pow(at.Easting - fromE, 2) + Math.Pow(at.Northing - fromN, 2));
                        if (d < bestD) { bestD = d; best = q; bestWay = w; }
                    }
                }
            if (best == null) { res.End = "the field is done"; return false; }
            if (res.HandMoves.Count == 0) res.MetresBeforeHand = metres.Values.Sum();
            var from = leftStretch ?? on;
            var fromWay = leftStretch != null ? leftWay : way;
            res.HandMoves.Add((from, best.Id, why));
            res.Steps.Add(new WalkStep(from, fromWay, best.Id, bestWay, true, why));
            toldOn = null;
            res.Events.Add(FormattableString.Invariant($"{c} HAND from {on} at {e:F1},{n:F1} to {best.Id} {bestWay}: {why}"));
            if (Turns() is { } tt) res.Events.Add(FormattableString.Invariant($"{c} TABLE {tt.Count} ends, {tt.Hits} answered from it, searched: {tt.Missed.NotThere} not there, {tt.Missed.QuickFoundNone} quick found none, {tt.Missed.Later} later; filled {tt.Filled}"));
            done.Add(best.Id);
            PutOn(best, bestWay);
            executing = false; told = false; sinceEvent = 0; turnCycles = 0; plannedAt = null; sinceLanding = double.NaN;
            return true;
        }

        for (c = 0; c < MaxCycles; c++)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var r = Cycle(e, n, h);
            cycleMs.Add((float)System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            sinceEvent++;
            foreach (var said in _said.Lines)
            {
                res.Events.Add(FormattableString.Invariant($"{c} APP at {e:F1},{n:F1}: {said}"));
                if (RefusedLine.Match(said) is { Success: true } no)
                {
                    if (!res.Refused.TryGetValue(res.Steps.Count, out var list)) res.Refused[res.Steps.Count] = list = new();
                    list.Add((no.Groups[1].Value, new Vec3(e, n, h), no.Groups[2].Value));
                }
            }
            if (_said.Lines.Count > 0) res.AskedFrom.TryAdd(res.Steps.Count, new Vec3(e, n, h));
            _said.Lines.Clear();
            if (r.YouTurnNotice is { Length: > 0 } note)
            {
                told = true; lastNote = AgOpenWeb.Models.OperatorText.English(note);
                res.Events.Add(FormattableString.Invariant($"{c} TOLD on pass {pass} {way} at {e:F1},{n:F1}: {lastNote}"));
                string key = System.Text.RegularExpressions.Regex.Replace(note, @"-?\d+(\.\d+)?", "#");
                res.Notices[key] = res.Notices.GetValueOrDefault(key) + 1;
            }
            var yt = r.YouTurn;
            bool nowExecuting = yt?.IsExecuting == true;
            // Just landed (the planner's drive): the turn says the stretch and the way until the tractor is on its new
            // pass and aligned with it. The turn completes where it lands, the tractor still coming round, so neither
            // is read from its position and heading.
            var landed = _pipeline.PlannerDrive?.Landed;
            double fd = _judge.FenceDistance(e, n), od = _judge.ObstacleDistance(e, n);

            if (!nowExecuting && yt?.TurnPath is { Count: > 2 }) plannedAt ??= new Vec3(e, n, h);
            else if (!nowExecuting) plannedAt = null;
            if (nowExecuting && !executing && yt!.TurnPath is { Count: > 2 } path)
            {
                // The present path begins with a leg along the pass that may reach back behind the tractor; the
                // follower takes it up from the nearest point, so what lies behind the tractor where the turn is
                // taken up is never driven, and is not judged.
                int first = 0;
                while (first < path.Count - 3 && (path[first].Easting - e) * Math.Sin(h) + (path[first].Northing - n) * Math.Cos(h) < 0) first++;
                turnPath = first == 0 ? path : path.Skip(first).ToList();
                turnFrom = pass; turnWay = WayOn(pass, e, n, h); turnPose = new Vec3(e, n, h); turnCycles = 0;
                var leg = turnPath[0];
                offAtStart = Math.Abs((e - leg.Easting) * Math.Cos(leg.Heading) - (n - leg.Northing) * Math.Sin(leg.Heading));
                degreesOffAtStart = Math.Abs(Math.IEEERemainder(h - leg.Heading, 2 * Math.PI)) * 180 / Math.PI;
                drivenSince = sinceLanding; offPathMost = 0; fenceLeast = fd; turnProgress = 0;
                res.Events.Add(FormattableString.Invariant($"{c} TURN starts pass {pass} {turnWay} at {e:F1},{n:F1}"));
                plannedAt = null;
            }
            if (executing && !nowExecuting && turnPath != null && _pipeline.IsAutoSteerEngaged)
            {
                int to = r.Guidance?.HowManyPathsAway ?? pass;
                var landWay = landed is { } l1 && l1.Stretch.Pass == to ? l1.Way : WayOn(to, e, n, h);
                var onto = landed is { } l2 && l2.Stretch.Pass == to
                    ? _table.Stretches(to).FirstOrDefault(s => s.Id == l2.Stretch)
                    : StretchAt(to, landWay, e, n);
                // The planner turns between two short stretches on purpose (each too short to land with room): the
                // plain walk's judge excuses those, and so does this one with the planner on.
                var fromStretch = StretchAt(turnFrom, turnWay, turnPose.Easting, turnPose.Northing);
                res.Steps.Add(new WalkStep(fromStretch?.Id, turnWay, onto?.Id, landWay, false));
                // As the plain walk: the stretch a turn leaves and the one it lands on are worked, however little of them.
                bool ontoWorked = onto != null && done.Contains(onto.Id);
                if (fromStretch != null) done.Add(fromStretch.Id);
                if (onto != null) done.Add(onto.Id);
                var runs = _planner != null && fromStretch != null && onto != null ? JudgedTurn.ShortRuns(fromStretch, turnWay, onto, landWay) : null;
                var verdict = _judge.Judge(new JudgedTurn(turnPath, turnFrom, turnWay, to, landWay, turnPose, runs));
                res.Turns.Add(new PipelineTurn(turnFrom, turnWay, to, landWay, onto?.Id, ontoWorked, verdict)
                    { Path = _keepPaths ? turnPath : null, PlannedAt = turnPose, SinceLanding = drivenSince, OffAtStart = offAtStart,
                      DegreesOffAtStart = degreesOffAtStart, OffPathMost = offPathMost, FenceLeast = fenceLeast });
                sinceLanding = 0;
                // As the view model does when a turn completes: the pass it landed on is the track's pass.
                _pipeline.SetActiveTrack(_track, to, 0);
                // What is told on this fix is of the end the turn leads to.
                turnPath = null; told = r.YouTurnNotice is { Length: > 0 }; sinceEvent = 0;
                res.Events.Add(FormattableString.Invariant($"{c} TURN done onto pass {to} {landWay} at {e:F1},{n:F1}"));
            }
            executing = nowExecuting;
            if (executing && turnPath != null)
            {
                // The tractor's place on the path, looked for a little ahead of the last (a path may cross itself).
                int last = Math.Min(turnPath.Count - 1, turnProgress + 40); double best = double.MaxValue;
                for (int i = turnProgress; i <= last; i++)
                {
                    double d = (turnPath[i].Easting - e) * (turnPath[i].Easting - e) + (turnPath[i].Northing - n) * (turnPath[i].Northing - n);
                    if (d < best) { best = d; turnProgress = i; }
                }
                // Off the path is to its side at that place: the way along it (before its first point, between two
                // points) is not off it.
                var near = turnPath[turnProgress];
                double side = Math.Abs((e - near.Easting) * Math.Cos(near.Heading) - (n - near.Northing) * Math.Sin(near.Heading));
                offPathMost = Math.Max(offPathMost, side); fenceLeast = Math.Min(fenceLeast, fd);
            }
            else if (_pipeline.IsAutoSteerEngaged) sinceLanding += Step;
            if (!executing && r.Guidance is { } g)
            {
                pass = g.HowManyPathsAway; way = landed is { } l3 && l3.Stretch.Pass == pass ? l3.Way : WayOn(pass, e, n, h);
            }
            // The stretch the tractor is on: the one just landed on, or where it is.
            StretchId? onNow = landed is { } l4 && l4.Stretch.Pass == pass ? l4.Stretch : StretchAt(pass, way, e, n, onIt: true)?.Id;

            // Told there is no turn (with the planner): the operator takes over at the end of the stretch the tractor is
            // on, or at once on none, as the plain walk goes on by hand from the end of a stretch with no turn. Leaving
            // the stretch told of is looked at first: the app may tell of the next stretch's end on that same fix.
            if (executing) toldOn = null;
            if (toldOn is { } left && onNow != left)
            {
                if (GoByHand("told: " + toldNote, left, toldWay)) continue;
                break;
            }
            if (_planner != null && r.YouTurnNotice is { Length: > 0 } && !executing)
            {
                toldOn = onNow; toldWay = way; toldNote = lastNote;
                res.Events.Add(FormattableString.Invariant($"{c} TOLD taken for {(toldOn?.ToString() ?? "no stretch")} {toldWay}"));
                if (toldOn == null) { if (GoByHand("told: " + toldNote)) continue; break; }
            }
            // Work: on AutoSteer, outside a turn, inside the field. The app marks the pass worked while a section is on,
            // and paints the coverage the snake order reads.
            bool work = _pipeline.IsAutoSteerEngaged && !executing && fd > 0;
            if (work)
            {
                _track.MarkPathWorked(pass);
                if (StretchAt(pass, way, e, n, onIt: true) is { } st)
                {
                    on = st.Id;
                    double had = metres.GetValueOrDefault(st.Id), got = metres[st.Id] = Math.Min(st.Length, had + Step);
                    res.Redriven += Step - (got - had);
                    if (got >= Math.Min(5, st.Length - 1) && done.Add(st.Id)) res.Events.Add(FormattableString.Invariant($"{c} WORKED {st.Id} {way} at {e:F1},{n:F1}"));
                }
            }
            {
                double be = e - Math.Sin(h) * Hitch, bn = n - Math.Cos(h) * Hitch, hw = _case.Rig.Width / 2;
                var lft = new Vec2(be - Math.Cos(h) * hw, bn + Math.Sin(h) * hw);
                var rgt = new Vec2(be + Math.Cos(h) * hw, bn - Math.Sin(h) * hw);
                if (work && !_painting) { _coverage.StartMapping(0, lft, rgt); _painting = true; }
                else if (work) _coverage.AddCoveragePoint(0, lft, rgt);
                else if (_painting) { _coverage.StopMapping(0); _painting = false; }
            }

            string? why = null;
            if (executing && ++turnCycles > TurnCycles) { why = "a turn not done in a kilometre"; res.Abandoned++; }
            else if (executing && fd < -30) { why = "a turn 30 m out of the field"; res.Abandoned++; }
            else if (!_pipeline.IsAutoSteerEngaged) why = "AutoSteer went off: " + (r.DisengageReason ?? "no reason");
            else if (!executing && fd < 0) why = "drove out of the field on AutoSteer";
            else if (!executing && od < 0) why = "drove onto an obstacle on AutoSteer";
            else if (sinceEvent > NoTurnCycles) why = "10 km with no turn";
            if (why != null)
            {
                if (GoByHand(why)) continue;
                break;
            }

            steer = _pipeline.SimulatorSteerAngle;
            h += Step / Wheelbase * Math.Tan(steer * Math.PI / 180.0);
            e += Math.Sin(h) * Step; n += Math.Cos(h) * Step;
        }
        if (c >= MaxCycles) res.End = "cycle cap";

        res.Metres = metres.Values.Sum();
        if (res.HandMoves.Count == 0) res.MetresBeforeHand = res.Metres;
        if (_table.PassRange is { } pr)
            for (int k = pr.Lowest; k <= pr.Highest; k++)
                foreach (var q in _table.Stretches(k))
                    if (metres.GetValueOrDefault(q.Id) < Math.Min(5, q.Length - 1)) res.Unworked.Add(q.Id);
        if (Turns() is { } table) res.Events.Add(FormattableString.Invariant($"{c} TABLE {table.Count} ends, {table.Hits} answered from it, searched: {table.Missed.NotThere} not there, {table.Missed.QuickFoundNone} quick found none, {table.Missed.Later} later; filled {table.Filled}"));
        res.Cycles = cycleMs.Count;
        if (cycleMs.Count > 0)
        {
            res.CycleMeanMs = cycleMs.Average(); res.CycleMaxMs = cycleMs.Max();
            res.CyclesOver10Ms = cycleMs.Count(q => q > 10); res.CyclesOver50Ms = cycleMs.Count(q => q > 50);
        }
        return res;
    }
}

/// <summary>What the planner's drive logs about its turns (each candidate asked and its answer; the cycle's log), kept
/// for the walk's events: where a turn was asked from is where the two walks may part.</summary>
internal sealed class StateMachineLog : Microsoft.Extensions.Logging.ILogger<GpsPipelineService>
{
    public List<string> Lines { get; } = new();
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => true;
    public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
    {
        // The cycle logs much else: only the drive's lines are put into words.
        if (state is IReadOnlyList<KeyValuePair<string, object?>> { Count: > 0 } values
            && values[^1].Value is string template && !template.StartsWith("[YouTurn] ", StringComparison.Ordinal)) return;
        string line = format(state, ex);
        if (line.StartsWith("[YouTurn] Planner", StringComparison.Ordinal)) Lines.Add(line);
    }
}
