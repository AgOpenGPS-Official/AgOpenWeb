// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;
using Microsoft.Extensions.Logging.Abstractions;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>Step 2.1 of Plans/UTURN_PLANNER_BUILD_PLAN.md: the planner's inputs from the app's own
/// field, track and settings (one builder for every rig), and the service that makes the planner and
/// searches on a worker of its own.</summary>
[TestFixture]
public class TurnPlannerServiceTests
{
    // ── The app's field, track and settings, as the app holds them ──────────────────────────────

    private const double Hitch = 1.0;

    private static ConfigurationStore Config(CorpusRig rig, double overlap = 0, double toolOffset = 0)
    {
        var cfg = new ConfigurationStore();
        cfg.Vehicle.Wheelbase = 2.9; cfg.Vehicle.TrackWidth = 1.9;
        cfg.Vehicle.ThreePointHitchLength = cfg.Vehicle.FrontHitchLength = Hitch;
        cfg.Tool.Width = rig.Width; cfg.NumSections = 1; cfg.Tool.SetSectionWidth(0, (int)Math.Round(rig.Width * 100));
        cfg.Tool.Overlap = overlap; cfg.Tool.Offset = toolOffset;
        cfg.Tool.IsToolFrontFixed = false; cfg.Tool.IsToolRearFixed = true; cfg.Tool.IsToolTrailing = false; cfg.Tool.IsToolTBT = false;
        cfg.Tool.WorkingPointFromHitch = 0;
        // The corpus's rigs are fixed tools with nothing trailed (the config's defaults are a trailed tool's).
        cfg.Tool.TrailingHitchLength = 0; cfg.Tool.TankTrailingHitchLength = 0; cfg.Tool.TrailingToolToPivotLength = 0;
        cfg.Guidance.UTurnRadius = rig.Radius; cfg.Guidance.UTurnDistanceFromBoundary = rig.FromBoundary;
        return cfg;
    }

    private static BoundaryPolygon Polygon(IEnumerable<Vec2> points, bool hard = false, bool driveThrough = false) => new()
    {
        Points = points.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(),
        IsHard = hard,
        IsDriveThrough = driveThrough,
    };

    private static Boundary BoundaryOf(CorpusCase c) => new()
    {
        OuterBoundary = Polygon(c.Field.Fence, c.Hard),
        InnerBoundaries = c.Field.Obstacles.Select(o => Polygon(o)).ToList(),
    };

    private static TrackModel TrackOf(CorpusCase c)
    {
        var pts = c.Field.Tracks[c.Track].Points;
        if (pts.Count != 2) return TrackModel.FromCurve("Curve", CurveProcessing.CalculateHeadings(pts.ToList()));
        double h = Math.Atan2(pts[1].Easting - pts[0].Easting, pts[1].Northing - pts[0].Northing);
        return TrackModel.FromABLine("AB", new Vec3(pts[0].Easting, pts[0].Northing, h), new Vec3(pts[1].Easting, pts[1].Northing, h));
    }

    private static PlannerInputs FromApp(CorpusCase c) =>
        PlannerInputsFromApp.Build(BoundaryOf(c), TrackOf(c), 0, Config(c.Rig), null)!;

    // ── The builder ─────────────────────────────────────────────────────────────────────────────

    [Test]
    public void The_app_gives_the_planner_the_same_passes_as_the_corpus_has()
    {
        // One case in forty of the corpus: every family of field, AB lines and curves, every rig, hard and soft.
        var cases = PlannerCorpus.Cases().Where((_, i) => i % 40 == 0).ToList();
        Assert.That(cases.Select(c => c.Rig.Name).Distinct().Count(), Is.EqualTo(PlannerCorpus.Rigs.Count));
        foreach (var c in cases)
        {
            var app = FromApp(c);
            var corpus = c.Inputs;
            Assert.That(app.Rig, Is.EqualTo(corpus.Rig), c.Id);
            Assert.That(app.Settings, Is.EqualTo(corpus.Settings), c.Id);
            Assert.That(app.Field.FenceIsHard, Is.EqualTo(corpus.Field.FenceIsHard), c.Id);
            Assert.That(app.Field.Fence, Is.EqualTo(corpus.Field.Fence), c.Id);
            Assert.That(app.Field.Obstacles, Is.EqualTo(corpus.Field.Obstacles), c.Id);

            var a = TurnPlanner.Make(app);
            var b = TurnPlanner.Make(corpus);
            Assert.That(a.PassRange, Is.EqualTo(b.PassRange), c.Id);
            if (b.PassRange is not { } range) continue;
            for (int p = range.Lowest; p <= range.Highest; p++)
                Assert.That(a.Stretches(p), Is.EqualTo(b.Stretches(p)), $"{c.Id}, pass {p}");
        }
    }

    [Test]
    public void A_pass_is_where_the_guidance_puts_it_with_the_overlap_the_nudge_and_a_tool_to_one_side()
    {
        var c = PlannerCorpus.Cases().First(k => k.Field.Tracks[k.Track].Points.Count == 2 && k.Rig.Width == 6);
        var cfg = Config(c.Rig, overlap: 0.3, toolOffset: 1.2);
        var track = TrackOf(c);
        var inputs = PlannerInputsFromApp.Build(BoundaryOf(c), track, 0.7, cfg, null)!;

        double widthMinusOverlap = cfg.ActualToolWidth - cfg.Tool.Overlap; // as GuidanceStep
        Assert.That(inputs.Rig.PassSpacing, Is.EqualTo(widthMinusOverlap));
        for (int pass = -3; pass <= 3; pass++)
        {
            Assert.That(inputs.PassOffset(pass), Is.EqualTo(PassGeometry.Offset(track, pass, widthMinusOverlap, 0.7)).Within(1e-9));
            foreach (bool sameWay in new[] { true, false })
                Assert.That(inputs.SteerOffset(pass, sameWay ? Along.WithTrack : Along.AgainstTrack),
                    Is.EqualTo(PassGeometry.Offset(track, pass, widthMinusOverlap, 0.7, PassGeometry.ToolShift(cfg.Tool.Offset, sameWay))).Within(1e-9));
        }
    }

    [Test]
    public void The_landing_room_is_the_operators_Extension()
    {
        // A small rig needs less of a pass ahead of a landing than a wide sprayer: the operator sets it with the tool.
        var c = PlannerCorpus.Cases().First(k => k.Field.Tracks[k.Track].Points.Count == 2 && k.Rig.Width == 6 && k.Field.Name.StartsWith("G19"));
        int Landable(double extension)
        {
            var cfg = Config(c.Rig);
            cfg.Guidance.UTurnExtension = extension;
            var inputs = PlannerInputsFromApp.Build(BoundaryOf(c), TrackOf(c), 0, cfg, null)!;
            Assert.That(inputs.Settings.LandingRoom, Is.EqualTo(extension));
            var planner = TurnPlanner.Make(inputs);
            var range = planner.PassRange!.Value;
            return Enumerable.Range(range.Lowest, range.Highest - range.Lowest + 1)
                .SelectMany(k => planner.Stretches(k)).Sum(st => (st.Low.CanLand ? 1 : 0) + (st.High.CanLand ? 1 : 0));
        }
        Assert.That(Landable(8), Is.GreaterThan(Landable(20)), "ends of passes a turn may land at, in a field that comes to a tip");
        Assert.That(Landable(20), Is.GreaterThan(Landable(40)));
    }

    [Test]
    public void A_drive_through_obstacle_is_not_one_and_the_headland_is_the_work_area()
    {
        var c = PlannerCorpus.Cases().First(k => k.Field.Obstacles.Count >= 2);
        var boundary = BoundaryOf(c);
        boundary.InnerBoundaries[0].IsDriveThrough = true;
        var headland = new PolygonOffsetService().CreateInwardOffset(c.Field.Fence.ToList(), 16)!
            .Select(p => new Vec3(p.Easting, p.Northing, 0)).ToList();

        var inputs = PlannerInputsFromApp.Build(boundary, TrackOf(c), 0, Config(c.Rig), headland)!;

        Assert.That(inputs.Field.Obstacles, Has.Count.EqualTo(c.Field.Obstacles.Count - 1));
        Assert.That(inputs.Field.WorkArea, Has.Count.EqualTo(headland.Count));
    }

    [Test]
    public void Nothing_to_plan_in_without_a_fence_or_a_track()
    {
        var c = PlannerCorpus.Cases().First();
        var cfg = Config(c.Rig);
        Assert.That(PlannerInputsFromApp.Build(null, TrackOf(c), 0, cfg, null), Is.Null);
        Assert.That(PlannerInputsFromApp.Build(new Boundary(), TrackOf(c), 0, cfg, null), Is.Null);
        Assert.That(PlannerInputsFromApp.Build(BoundaryOf(c), null, 0, cfg, null), Is.Null);
    }

    // ── The service ─────────────────────────────────────────────────────────────────────────────

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static T Until<T>(Func<T?> get) where T : class
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < Wait)
        {
            if (get() is { } v) return v;
            Thread.Sleep(5);
        }
        throw new TimeoutException();
    }

    private static void Until(Func<bool> done) => Until(() => done() ? "" : null);

    private static CorpusCase Open(string rig = "6m-r6") =>
        PlannerCorpus.Cases().First(k => k.Field.Obstacles.Count == 0 && k.Field.Tracks[k.Track].Points.Count == 2 && k.Rig.Name == rig);

    /// <summary>A turn from the middle of the longest pass onto its neighbour.</summary>
    private static TurnRequest Request(ITurnPlanner planner)
    {
        var (lo, hi) = planner.PassRange!.Value;
        int pass = (lo + hi) / 2;
        var from = planner.Stretches(pass).MaxBy(s => s.To - s.From)!;
        var to = planner.Stretches(pass + 1).MaxBy(s => s.To - s.From)!;
        return new TurnRequest(from.Id, Along.WithTrack, to.Id, Along.AgainstTrack, from.To - 58);
    }

    [Test]
    public void The_planner_is_made_on_the_worker_and_answers_as_one_made_here()
    {
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        var inputs = FromApp(Open());
        service.Use(inputs);
        Assert.That(service.Inputs, Is.SameAs(inputs));

        var planner = Until(() => service.Planner);
        var here = TurnPlanner.Make(inputs);
        Assert.That(planner.PassRange, Is.EqualTo(here.PassRange));

        var request = Request(here);
        var question = service.AskTurn(request);
        var answer = Until(() => question.Answer);
        Assert.That(answer.Path, Is.EqualTo(here.Turn(request).Path));
        Assert.That(question.IsDropped, Is.False);

        // The same inputs again: nothing made new.
        service.Use(inputs);
        Assert.That(service.Planner, Is.SameAs(planner));
    }

    [Test]
    public void A_question_asked_of_inputs_since_replaced_is_dropped_never_answered()
    {
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        var first = FromApp(Open("6m-r6"));
        service.Use(first);
        var planner = Until(() => service.Planner);

        service.HoldWorker();
        var asked = service.AskTurn(Request(planner));
        var manual = service.AskManualTurn(new ManualTurnRequest(planner.PointOn(Request(planner).From.Pass, Request(planner).NotBefore!.Value - 2, Along.WithTrack), Request(planner).From.Pass, Along.WithTrack, 1, 1, TurnAsk.Ahead));
        var second = FromApp(Open("12m-r8")); // another tool: another planner
        service.Use(second);
        Assert.That(service.Planner, Is.Null, "the planner for the old inputs is not the one for the new");
        service.ReleaseWorker();

        Until(() => asked.IsDone && manual.IsDone);
        Assert.That(asked.IsDropped && manual.IsDropped, Is.True);
        Assert.That(asked.Answer, Is.Null);

        var made = Until(() => service.Planner);
        Assert.That(made.Inputs, Is.SameAs(second));
        var again = service.AskTurn(Request(made));
        Assert.That(Until(() => again.Answer).Path, Is.Not.Null);
    }

    [Test]
    public void Inline_an_answer_comes_the_fixes_it_is_given_and_never_on_the_fix_it_was_asked()
    {
        // The pipeline walk, as on the Pi: the search done at once, its answer given the fixes it would take there.
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance, inline: true) { FixesToAnswer = _ => 3 };
        service.Use(FromApp(Open()));
        var planner = service.Planner!;
        var question = service.AskTurn(Request(planner));
        var calledOff = service.AskTurn(Request(planner));
        calledOff.CallOff();
        service.NextFix();
        service.NextFix();
        Assert.That(question.IsDone || calledOff.IsDone, Is.False, "two fixes on");
        service.NextFix();
        Assert.That(question.Answer?.Path, Is.EqualTo(planner.Turn(Request(planner)).Path));
        Assert.That(calledOff.IsDropped, Is.True);

        // Taking no fixes still waits for the next one.
        service.FixesToAnswer = _ => 0;
        var next = service.AskTurn(Request(planner));
        Assert.That(next.IsDone, Is.False);
        service.NextFix();
        Assert.That(next.Answer, Is.Not.Null);
    }

    [Test]
    public void A_question_called_off_is_dropped()
    {
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        service.Use(FromApp(Open()));
        var planner = Until(() => service.Planner);

        service.HoldWorker();
        var question = service.AskTurn(Request(planner));
        question.CallOff();
        service.ReleaseWorker();

        Until(() => question.IsDone);
        Assert.That(question.IsDropped, Is.True);
    }

    [Test]
    public void The_field_closed_lets_the_planner_go_and_a_question_then_has_no_answer()
    {
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        service.Use(FromApp(Open()));
        var planner = Until(() => service.Planner);

        service.Use(null);
        Assert.That(service.Planner, Is.Null);
        Assert.That(service.Inputs, Is.Null);
        var question = service.AskTurn(Request(planner));
        Assert.That(question.IsDropped, Is.True);
    }

    [Test]
    public void Inputs_no_planner_can_be_made_for_are_reported_and_answer_nothing()
    {
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        var good = FromApp(Open());
        // A fence with no area at all: bad input, reported as it is.
        var bad = good with { Field = good.Field with { Fence = new List<Vec2> { new(0, 0), new(double.NaN, 0), new(0, double.NaN) } } };
        service.Use(bad);

        var failure = Until(() => service.Failure ?? (service.Planner != null ? "MADE" : null));
        Assert.That(failure, Is.Not.EqualTo("MADE"), "a planner was made for a fence with no area");
        Assert.That(failure, Is.Not.Empty);
        Assert.That(service.Planner, Is.Null);
    }

    [Test]
    public void After_it_is_disposed_a_question_is_dropped_at_once()
    {
        var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        service.Use(FromApp(Open()));
        var planner = Until(() => service.Planner);
        service.Dispose();
        Assert.That(service.AskTurn(Request(planner)).IsDropped, Is.True);
    }
}
