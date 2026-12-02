// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Timing;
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
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// #694 (Graeme): a Bnd. Curve made the long way round, from A along the fence to B, leaves out
/// the 47 m of fence between them, and every pass has that opening. A and B are the line's ends:
/// it is not extended there, and the opening is a virtual boundary the U-turn turns at as at a
/// headland (<see cref="CurveEndOpening"/>): at B onto the next pass back towards A, at A onto the
/// one after. Where no turn is made there (auto U-turn off), AutoSteer goes off at the end, as
/// AgOpenGPS's "past end of curve", instead of looping back to the line. Driven in closed loop:
/// the app's simulator, the real <see cref="GpsPipelineService"/>, the steer angle fed back, on the
/// reporter's field (fence, headland and curve from the dump), his tool (6 m, offset 1.5 m), turn
/// radius (6 m) and the pass he drove (10R, pass 9).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class OpenCurveEndTurnTests
{
    private const double ToolWidth = 6;
    private const double SpeedKmh = 10;
    private static readonly Wgs84 Origin = new(55.27030725780243, -7.1667352803176785);

    private static readonly Lazy<(List<Vec2> Fence, List<Vec3> Headland, TrackModel Curve)> Field = new(() => LoadField("issue694_open_curve_field.json"));

    // His second try (2026-11-09): A on the south-west side, B on the south-east, the south corner
    // left out between them.
    private static readonly Lazy<(List<Vec2> Fence, List<Vec3> Headland, TrackModel Curve)> CornerField = new(() => LoadField("issue694_corner_curve_field.json"));

    // His third try (2026-11-11, 26.7.5): A on the south-east side, B on the south-west, the south
    // corner left out; from pass -12 in, each pass's two ends meet in a V where the corner was.
    private static readonly Lazy<(List<Vec2> Fence, List<Vec3> Headland, TrackModel Curve)> InnerField = new(() => LoadField("issue694_inner_passes_field.json"));

    // A tester's field (2026-11-30, f45e9429): a boundary curve made the long way round with A on
    // the west side and B on the south, the south-west corner left out; a boundary-follow track
    // (pass k is k implement widths in), driven with a 16 m implement.
    private static readonly Lazy<(List<Vec2> Fence, List<Vec3> Headland, TrackModel Curve)> WideToolCornerField =
        new(() => LoadField("uturn_corner_opening_wide_tool_field.json", noPassOffset: true));

    private static (List<Vec2> Fence, List<Vec3> Headland, TrackModel Curve) LoadField(string file, bool noPassOffset = false)
    {
        var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Pipeline", "Fixtures", file);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        List<(double E, double N)> Read(string name) => doc.RootElement.GetProperty(name).EnumerateArray()
            .Select(p => (p[0].GetDouble(), p[1].GetDouble())).ToList();
        var fence = Read("fence").Select(p => new Vec2(p.E, p.N)).ToList();
        var headland = Read("headland").Select(p => new Vec3(p.E, p.N, 0)).ToList();
        var curve = TrackModel.FromCurve("Boundary Curve",
            CurveProcessing.CalculateHeadings(Read("curve").Select(p => new Vec3(p.E, p.N, 0)).ToList()));
        curve.NoPassOffset = noPassOffset;
        return (fence, headland, curve);
    }

    /// <summary>The machine a drive is made with: Graeme's (#694) unless a test says otherwise.</summary>
    public sealed record Rig(double ToolWidth, double ToolOffset, double TurnRadius, double DistanceFromBoundary)
    {
        public static readonly Rig Graeme = new(OpenCurveEndTurnTests.ToolWidth, 1.5, 6, 4);
    }

    /// <summary>One fix of a drive.</summary>
    public readonly record struct Sample(int Tick, double E, double N, double HeadingDeg, int Pass, bool InTurn, bool Engaged, string? Reason);

    private sealed class Drive : IDisposable
    {
        private const double TickSeconds = 1.0 / 30.0;
        private readonly GpsService _gps;
        private readonly GpsPipelineService _pipeline;
        private readonly GpsSimulationService _sim = new();
        private readonly LocalPlane _plane;
        private SimulatedGpsData? _last;
        private double _steer;
        public Models.State.GpsCycleResult? Last { get; private set; }
        public readonly List<Sample> Samples = new();
        public string? DisengageReason;

        public Drive(TrackModel track, int pass, bool youTurn, Boundary boundary, List<Vec3> headland, int skipRows = 0,
            Rig? rig = null)
        {
            var g = rig ?? Rig.Graeme;
            ConfigurationStore.SetInstance(new ConfigurationStore());
            var c = ConfigurationStore.Instance;
            c.Vehicle.Wheelbase = 2.5;
            c.Vehicle.MaxSteerAngle = 35;
            c.Vehicle.AntennaPivot = 0;
            c.Vehicle.AntennaOffset = 0;
            c.Vehicle.AntennaHeight = 0;
            c.Guidance.GoalPointLookAheadHold = 4;
            c.Guidance.UTurnRadius = g.TurnRadius;
            c.Guidance.UTurnExtension = 20;
            c.Guidance.UTurnDistanceFromBoundary = g.DistanceFromBoundary;
            c.Guidance.UTurnStyle = 0;
            c.Guidance.UTurnSmoothing = 14;
            c.Tool.Width = g.ToolWidth;
            c.NumSections = 2;
            c.Tool.SetSectionWidth(0, g.ToolWidth * 50);
            c.Tool.SetSectionWidth(1, g.ToolWidth * 50);
            c.Tool.Overlap = 0;
            c.Tool.Offset = g.ToolOffset;
            c.Connections.IsDualGps = true;
            c.Connections.AutoDualFix = false;

            _gps = new GpsService();
            _gps.Start();
            var tool = new ToolPositionService(c);
            var coverage = new CoverageMapService(c);
            var sections = new SectionControlService(tool, coverage, c);
            var autoSteer = new AutoSteerService(new TrackGuidanceService(),
                Substitute.For<IUdpCommunicationService>(), _gps, c);
            var offset = new PolygonOffsetService();
            _pipeline = new GpsPipelineService(
                _gps, tool, new TrackGuidanceService(), sections, coverage, autoSteer,
                new YouTurnGuidanceService(),
                new YouTurnStateMachine(
                    new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance, offset, c),
                    new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, c),
                    NullLogger<YouTurnStateMachine>.Instance, c),
                Substitute.For<IAudioService>(),
                new PipelineIntents(),
                new GpsHeadingFusionService(c),
                NullLogger<GpsPipelineService>.Instance,
                c,
                new PositionEstimator());

            _plane = new LocalPlane(Origin, new SharedFieldProperties());
            _pipeline.SetLocalPlane(_plane);
            _pipeline.SynchronousMode = true;
            _pipeline.CycleCompleted += r =>
            {
                Last = r;
                if (r.AutoSteerDisengagedThisCycle) DisengageReason = r.DisengageReason;
            };
            _pipeline.Start();
            _pipeline.SetHasActiveField(true);
            _pipeline.SetSimulatorEnabled(true);
            _pipeline.SetBoundary(boundary);
            _pipeline.SetHeadlandLine(headland.Count == 0 ? null : headland); // none: no headland built
            _pipeline.SetHeadlandOn(true);
            _pipeline.SetYouTurnConfig(skipRows, false, 12, 12, false);
            _pipeline.SetActiveTrack(track, pass, 0);
            _pipeline.SetYouTurnEnabled(youTurn);
            _pipeline.SetAutoSteerEngaged(true);
            _sim.GpsDataUpdated += (_, e) => _last = e.Data;
        }

        public void Start(double e, double n, double headingRad)
        {
            _sim.Initialize(_plane.ConvertGeoCoordToWgs84(new GeoCoord(n, e)));
            _sim.SetHeading(headingRad);
            _sim.StepDistance = SpeedKmh / 40.0;
        }

        /// <summary>Drive until AutoSteer goes off or <paramref name="ticks"/> pass.</summary>
        public void Run(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                _sim.Tick(_steer, TickSeconds);
                var d = _last!;
                var local = _plane.ConvertWgs84ToGeoCoord(d.Position);
                _gps.UpdateGpsData(new GpsData
                {
                    CurrentPosition = new Position
                    {
                        Latitude = d.Position.Latitude, Longitude = d.Position.Longitude, Altitude = d.Altitude,
                        Easting = local.Easting, Northing = local.Northing,
                        Heading = d.HeadingDegrees, Speed = d.SpeedKmh / 3.6,
                    },
                    FixQuality = 4, SatellitesInUse = d.SatellitesTracked, Hdop = d.Hdop, DifferentialAge = 0,
                    HasDualHeading = true, ImuHeading = d.HeadingDegrees, ImuValid = true,
                    SentenceType = GpsSentenceType.Simulator, Timestamp = Clock.Current.Now, IsValid = true,
                });
                var r = Last!;
                Samples.Add(new Sample(i, local.Easting, local.Northing, d.HeadingDegrees,
                    r.Guidance?.HowManyPathsAway ?? int.MinValue, r.YouTurn?.IsExecuting ?? false, _pipeline.IsAutoSteerEngaged,
                    r.StatusMessage));
                if (!_pipeline.IsAutoSteerEngaged) break;
                _steer = _pipeline.SimulatorSteerAngle;
            }
        }

        public void Dispose()
        {
            _pipeline.Stop();
            _gps.Stop();
        }
    }

    private static Boundary FieldBoundary() => BoundaryOf(Field.Value.Fence);

    private static Boundary BoundaryOf(List<Vec2> fence) => new()
    {
        OuterBoundary = new BoundaryPolygon
        {
            Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(),
        },
    };

    // Where the reporter engaged: on pass 10R (9), heading north-west (his log's first fix).
    private const double StartE = -27.215, StartN = 51.600, StartHeadingDeg = 318.70;

    // The reporter's pass and its two ends, as the reference offset gives them.
    private static (Vec3 A, Vec3 B) PassEnds(int pass) => PassEnds(Field.Value.Curve, pass);

    private static (Vec3 A, Vec3 B) PassEnds(TrackModel curve, int pass)
    {
        var made = CurveProcessing.CurvePass(curve.Points, Models.Track.PassGeometry.Offset(curve, pass, ToolWidth), false, 6);
        return (made.Points[0], made.Points[^1]);
    }

    private static double Dist(double e, double n, Vec3 p) => Math.Sqrt((e - p.Easting) * (e - p.Easting) + (n - p.Northing) * (n - p.Northing));

    // Each U-turn of a drive: the pass it left, the pass it landed on, where it began.
    private static List<(int From, int To, Sample Start)> Turns(List<Sample> samples)
    {
        var turns = new List<(int, int, Sample)>();
        Sample? start = null;
        for (int i = 1; i < samples.Count; i++)
        {
            if (samples[i].InTurn && !samples[i - 1].InTurn) start = samples[i];
            if (samples[i].Pass != samples[i - 1].Pass && start is { } s)
            {
                turns.Add((samples[i - 1].Pass, samples[i].Pass, s));
                start = null;
            }
        }
        return turns;
    }

    [Test]
    public void The_curve_has_facing_ends_and_its_pass_ends_there()
    {
        var curve = Field.Value.Curve;
        Assert.That(CurveProcessing.EndsFacingEachOther(curve.Points), Is.EqualTo((true, true)), "A and B face each other across the opening");
        var made = CurveProcessing.CurvePass(curve.Points, Models.Track.PassGeometry.Offset(curve, 9, ToolWidth));
        var line = CurveProcessing.ExtendPass(made);
        Assert.Multiple(() =>
        {
            Assert.That(line[0], Is.EqualTo(made.Points[0]), "no extension at A: the line ends there");
            Assert.That(line[^1], Is.EqualTo(made.Points[^1]), "nor at B");
            Assert.That(CurveEndOpening.Build(curve.Points, FieldBoundary(), Field.Value.Headland, 12), Is.Not.Null,
                "the opening is a virtual boundary for the U-turn");
        });
    }

    [Test]
    public void With_auto_U_turn_the_opening_is_turned_at_like_a_headland_at_both_ends()
    {
        // Pass 9 the way he drove it, round to its end at A; the turn there lands on the next
        // pass, which is driven all the way round to its end at B and turns there, and so on.
        using var drive = new Drive(Field.Value.Curve, 9, youTurn: true, FieldBoundary(), Field.Value.Headland);
        drive.Start(StartE, StartN, StartHeadingDeg * Math.PI / 180);
        drive.Run(30 * 400);

        var turns = Turns(drive.Samples);
        Assert.That(drive.Samples.All(s => s.Engaged), Is.True, $"AutoSteer stayed on ({drive.DisengageReason})");
        Assert.That(turns.Count, Is.GreaterThanOrEqualTo(3), "three turns: at A, at B, at A");
        Assert.Multiple(() =>
        {
            for (int k = 0; k < 3; k++)
            {
                var (from, to, start) = turns[k];
                Assert.That(Math.Abs(to - from), Is.EqualTo(1), $"turn {k + 1}: onto the next pass");
                var (a, b) = PassEnds(from);
                // He drives pass 9 from B round to A: the first and third turns are at A, the second at B.
                var end = k % 2 == 0 ? a : b;
                var other = k % 2 == 0 ? b : a;
                double toEnd = Dist(start.E, start.N, end);
                Assert.That(toEnd, Is.LessThan(40), $"turn {k + 1} starts {toEnd:F0} m from the pass's end there");
                Assert.That(toEnd, Is.LessThan(Dist(start.E, start.N, other)), $"turn {k + 1}: at that end, not across the opening");
            }
            // Between turns the tractor drives the whole pass round the field.
            Assert.That(turns[1].Start.Tick - turns[0].Start.Tick, Is.GreaterThan(30 * 100), "a whole pass between the turns at A and at B");
        });
    }

    [Test]
    public void Without_a_U_turn_AutoSteer_goes_off_at_the_end_instead_of_looping_back()
    {
        using var drive = new Drive(Field.Value.Curve, 9, youTurn: false, FieldBoundary(), Field.Value.Headland);
        drive.Start(StartE, StartN, StartHeadingDeg * Math.PI / 180);
        drive.Run(30 * 200);

        var last = drive.Samples[^1];
        var (a, _) = PassEnds(9);
        var run = drive.Samples.Where(s => Dist(s.E, s.N, a) < 25).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(last.Engaged, Is.False, "AutoSteer went off");
            Assert.That(drive.DisengageReason, Is.EqualTo(GpsPipelineService.PastEndOfCurveReason));
            Assert.That(Dist(last.E, last.N, a), Is.LessThan(12), "at the end, about a look-ahead short of it");
            // The last 25 m (past the corner before it) straight on to the end: no turn back towards the line.
            double h0 = run[0].HeadingDeg;
            Assert.That(run.Max(s => Math.Abs(((s.HeadingDeg - h0 + 540) % 360) - 180)), Is.LessThan(15), "no turn back");
        });
    }

    [Test]
    public void A_and_B_on_two_sides_of_a_corner_are_the_lines_ends()
    {
        var (fence, headland, curve) = CornerField.Value;
        var made = CurveProcessing.CurvePass(curve.Points, Models.Track.PassGeometry.Offset(curve, 4, ToolWidth));
        var line = CurveProcessing.ExtendPass(made);
        Assert.Multiple(() =>
        {
            Assert.That(CurveProcessing.EndsFacingEachOther(curve.Points), Is.EqualTo((true, true)), "run on, A and B meet at the corner");
            Assert.That(line[0], Is.EqualTo(made.Points[0]), "no extension at A");
            Assert.That(line[^1], Is.EqualTo(made.Points[^1]), "nor at B");
            Assert.That(CurveEndOpening.Build(curve.Points, BoundaryOf(fence), headland, 12), Is.Not.Null,
                "the corner left out is a virtual boundary for the U-turn");
        });
    }

    [Test]
    public void With_A_and_B_on_two_sides_of_a_corner_the_tractor_keeps_its_pass_and_turns_at_B()
    {
        // His pass 5R (4) on the south-east side, heading south-west towards B. Run on, the pass
        // went past B across the corner left out, where the other side's passes crossed it, and
        // the turn was made at the field's corner. Now it stays on its pass to B and turns there
        // onto the next one.
        var (fence, headland, curve) = CornerField.Value;
        const int pass = 4;
        var made = CurveProcessing.CurvePass(curve.Points, Models.Track.PassGeometry.Offset(curve, pass, ToolWidth), false, 6);
        // Start 80 m back from B along the pass, heading for B.
        int i = made.Points.Count - 1;
        double back = 0;
        while (i > 0 && back < 80)
        {
            back += Dist(made.Points[i].Easting, made.Points[i].Northing, made.Points[i - 1]);
            i--;
        }
        var from = made.Points[i];
        var to = made.Points[Math.Min(i + 5, made.Points.Count - 1)];
        double heading = Math.Atan2(to.Easting - from.Easting, to.Northing - from.Northing);

        using var drive = new Drive(curve, pass, youTurn: true, BoundaryOf(fence), headland);
        drive.Start(from.Easting, from.Northing, heading);
        drive.Run(30 * 120);

        var turns = Turns(drive.Samples);
        var (_, b) = PassEnds(curve, pass);
        var beforeTurn = drive.Samples.TakeWhile(s => !s.InTurn).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(beforeTurn.All(s => s.Pass == pass), Is.True,
                "on its pass until the turn: " + string.Join(",", beforeTurn.Select(s => s.Pass).Distinct()));
            Assert.That(drive.Samples.All(s => s.Engaged), Is.True, $"AutoSteer stayed on ({drive.DisengageReason})");
            Assert.That(turns, Is.Not.Empty, "a U-turn at B");
            if (turns.Count > 0)
            {
                Assert.That(Math.Abs(turns[0].To - turns[0].From), Is.EqualTo(1), "onto the next pass");
                // The turn starts before B, the way the pass runs there: not past it, as when the
                // pass ran on across the opening and turned at the field's corner 30 m on.
                var nearB = made.Points[^6];
                double dE = b.Easting - nearB.Easting, dN = b.Northing - nearB.Northing, len = Math.Sqrt(dE * dE + dN * dN);
                double pastB = ((turns[0].Start.E - b.Easting) * dE + (turns[0].Start.N - b.Northing) * dN) / len;
                Assert.That(pastB, Is.LessThan(0), $"the turn starts before B ({pastB:F1} m past it)");
                Assert.That(Dist(turns[0].Start.E, turns[0].Start.N, b), Is.LessThan(40), "at B");
            }
        });
    }

    [Test]
    public void On_the_inner_passes_whose_ends_meet_a_turn_lands_on_the_next_pass()
    {
        // His drive: pass -11 on the south-east side, heading south-west for the corner left out.
        // Further in than -11 a pass's two ends meet in a V where the corner was. With no skip the
        // turn lands on -12 and the tractor stays on it.
        var (fence, headland, curve) = InnerField.Value;
        using var drive = new Drive(curve, -11, youTurn: true, BoundaryOf(fence), headland);
        drive.Start(-44.011, 67.238, 141.83 * Math.PI / 180);
        drive.Run(30 * 120);

        var turns = Turns(drive.Samples);
        Assert.That(turns, Is.Not.Empty, "a U-turn at the corner");
        var t = turns[0];
        int after = drive.Samples.FindIndex(x => x.Tick > t.Start.Tick && !x.InTurn && x.Pass == t.To);
        // Two to six seconds after the turn, before the pass's next corner; the tool is 1.5 m to
        // the side, so the tractor steers that far from the pass.
        var settled = drive.Samples.Skip(after + 30 * 2).Take(30 * 4).ToList();
        var landing = PassLine(curve, -12);
        Assert.Multiple(() =>
        {
            Assert.That(t.To, Is.EqualTo(-12), "onto the next pass");
            Assert.That(drive.DisengageReason, Is.Null, "AutoSteer stayed on");
            Assert.That(settled.Max(x => Math.Abs(Off(landing, x) - 1.5)), Is.LessThan(1.0), "on pass -12 after the turn");
        });
    }

    [Test]
    public void On_the_inner_passes_a_turn_onto_a_pass_that_ends_before_this_end_is_not_made()
    {
        // His setting: two rows skipped, so the turn from -11 is for -14, whose two ends meet 18 m
        // further in than -11's. Built at -11's end, the turn came out past the end of -14's line:
        // the tractor then made for the nearest pass, across -12 and -13 (26.7.5), or AutoSteer went
        // off at once. No turn is made: the operator is told and takes over at the end of the pass.
        var (fence, headland, curve) = InnerField.Value;
        using var drive = new Drive(curve, -11, youTurn: true, BoundaryOf(fence), headland, skipRows: 2);
        drive.Start(-44.011, 67.238, 141.83 * Math.PI / 180);
        drive.Run(30 * 120);

        Assert.Multiple(() =>
        {
            Assert.That(drive.Samples.Any(s => s.InTurn), Is.False, "no turn");
            Assert.That(drive.Samples.All(s => s.Pass == -11), Is.True,
                "stays on its pass: " + string.Join(",", drive.Samples.Select(s => s.Pass).Distinct()));
            Assert.That(drive.Samples.Any(s => s.Reason?.Contains("the next pass ends before this end", StringComparison.Ordinal) == true), Is.True,
                "the operator is told: " + string.Join(" | ", drive.Samples.Select(s => s.Reason).Where(r => r != null).Distinct().Take(6)));
        });
    }

    [Test]
    public void At_the_corner_left_out_a_turn_whose_next_pass_starts_ahead_of_it_is_made()
    {
        // The tester's drive: pass 1 down the west side towards A, a 16 m implement, turn radius 8 m,
        // 2 m from the boundary. The corner left out is the headland there: the turn is built in the
        // strip past A, and it hands over to pass 2 before pass 2's line begins (its line, like every
        // pass's, ends at the curve's end). That start is ahead of the tractor, the way it then
        // drives: nothing to refuse. On f45e9429 the turn was built and refused every half second
        // ("the next pass ends before this end"), and AutoSteer went off past the end of pass 1.
        var (fence, headland, curve) = WideToolCornerField.Value;
        using var drive = new Drive(curve, 1, youTurn: true, BoundaryOf(fence), headland,
            rig: new Rig(ToolWidth: 16, ToolOffset: 0, TurnRadius: 8, DistanceFromBoundary: 2));
        drive.Start(-300.069, 178.129, 187.64 * Math.PI / 180);
        drive.Run(30 * 150);

        var turns = Turns(drive.Samples);
        Assert.That(turns, Is.Not.Empty, "a U-turn at the corner: " +
            string.Join(" | ", drive.Samples.Select(s => s.Reason).Where(r => r != null).Distinct().Take(6)) +
            "; AutoSteer off: " + drive.DisengageReason);
        var t = turns[0];
        int after = drive.Samples.FindIndex(x => x.Tick > t.Start.Tick && !x.InTurn && x.Pass == t.To);
        // Handed over short of where pass 2's line begins, the tractor drives on to it: 10 to 14 s
        // later (28 to 39 m on at 10 km/h) it is on the line.
        var settled = drive.Samples.Skip(after + 30 * 10).Take(30 * 4).ToList();
        var landing = PassLine(curve, 2, 16, 8);
        Assert.Multiple(() =>
        {
            Assert.That(t.To, Is.EqualTo(2), "onto the next pass");
            Assert.That(after, Is.GreaterThan(0), "the turn handed over");
            Assert.That(drive.DisengageReason, Is.Null, "AutoSteer stayed on");
            Assert.That(settled, Is.Not.Empty, "driven on after the turn");
            Assert.That(settled.Max(x => Off(landing, x)), Is.LessThan(0.5), "on pass 2's line after the turn: " +
                string.Join(", ", settled.Where((_, i) => i % 30 == 0).Select(x => $"({x.E:F1},{x.N:F1}) {Off(landing, x):F2} m")));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public void An_outer_pass_in_the_headland_band_turns_at_the_turn_line(bool withHeadland)
    {
        // Graeme (#694, 26.7.5): "If I delete the headland, I can make U-turns on the outer passes."
        // His boundary curve's pass -2 runs 9 m in from the fence (the curve is the fence, passes half
        // a width either side), inside the 12 m headland band for its whole length: it never crossed
        // the headland line, so it never turned. (Pass -1, 3 m in, is outside the turn line with a
        // 4 m U-turn distance: no turn there, as in AgOpenGPS.) AgOpenGPS turns
        // at the turn line only (the fence moved in by the U-turn distance, CTurn.BuildTurnLines),
        // whatever the headland: the pass turns at the opening like the passes further in.
        var (fence, headland, curve) = InnerField.Value;
        const int pass = -2;
        var made = CurveProcessing.CurvePass(curve.Points, Models.Track.PassGeometry.Offset(curve, pass, ToolWidth), false, 6);
        // 80 m back from the pass's end, heading for it.
        int i = made.Points.Count - 1;
        double back = 0;
        while (i > 0 && back < 80)
        {
            back += Dist(made.Points[i].Easting, made.Points[i].Northing, made.Points[i - 1]);
            i--;
        }
        var from = made.Points[i];
        var to = made.Points[Math.Min(i + 5, made.Points.Count - 1)];
        // With the headland or without it, the same turn: the headland is for the sections.
        using var drive = new Drive(curve, pass, youTurn: true, BoundaryOf(fence), withHeadland ? headland : new List<Vec3>());
        drive.Start(from.Easting, from.Northing, Math.Atan2(to.Easting - from.Easting, to.Northing - from.Northing));
        drive.Run(30 * 90);

        var turns = Turns(drive.Samples);
        Assert.Multiple(() =>
        {
            Assert.That(drive.Samples.Any(s => s.InTurn), Is.True,
                "a U-turn at the end of the outer pass: " + string.Join(" | ", drive.Samples.Select(s => s.Reason).Where(r => r != null).Distinct().Take(5)));
            Assert.That(turns.Select(t => Math.Abs(t.To - t.From)), Is.All.EqualTo(1), "onto the next pass");
            Assert.That(drive.DisengageReason, Is.Null, "AutoSteer stayed on");
        });
    }

    private static List<Vec3> PassLine(TrackModel curve, int pass, double toolWidth = ToolWidth, double turnRadius = 6)
        => CurveProcessing.CurvePass(curve.Points, Models.Track.PassGeometry.Offset(curve, pass, toolWidth), false, turnRadius).Points;

    private static double Off(List<Vec3> line, Sample s) => line.Min(p => Dist(s.E, s.N, p));
}
