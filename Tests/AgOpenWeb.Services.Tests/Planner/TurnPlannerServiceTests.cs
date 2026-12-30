// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Tool;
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
        // The corpus's rigs are fixed tools with nothing trailed (a fixed tool's trailing lengths are not read).
        cfg.Tool.TrailingToolToPivotLength = 0;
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
    [Category("Corpus")] // a whole field of the corpus: nightly, not in PR CI (Docs/CI.md)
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

    // A nudge and a nudge back (or the headland off and on) gives the planner the inputs it had, in new lists: the
    // planner made for them is kept, with its table of turns. Made again, its table was empty and a turn round an
    // obstacle it had (202 m, found with the deep round) was refused for want of poses, the tractor on its pass with two
    // minutes to spare (a bug report of 2026-12-24: the planner made twice in 1.3 s, the same passes).
    [Test]
    public void Inputs_the_same_as_a_planner_had_keep_that_planner_and_its_turns()
    {
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        var first = FromApp(Open());
        service.Use(first);
        var planner = Until(() => service.Planner);
        var asked = service.AskTurn(Request(planner));
        Assert.That(Until(() => asked.Answer).Path, Is.Not.Null);

        // The same inputs, built again: not a new planner.
        service.Use(FromApp(Open()));
        Assert.That(Until(() => service.Planner), Is.SameAs(planner));

        // Nudged, and back.
        var nudged = first with { Track = first.Track with { Nudge = 0.5 } };
        service.Use(nudged);
        var other = Until(() => service.Planner is { } p && !ReferenceEquals(p, planner) ? p : null);
        Assert.That(other.Inputs, Is.SameAs(nudged));
        service.Use(FromApp(Open()));
        Assert.That(Until(() => service.Planner), Is.SameAs(planner), "the planner for the inputs before the nudge");
        var again = service.AskTurn(Request(planner));
        Assert.That(again.IsDone, Is.True, "answered from the kept table, at once");
        Assert.That(again.Answer!.Path, Is.EqualTo(asked.Answer!.Path));
    }

    // The help question for a pass passed over (#1085: which setting would have given the turn refused) is advice
    // for the operator, asked the moment the turn to a pass further on is chosen. On the one worker, in the order
    // asked, it was searched before the questions for the end that turn leads to: three searches and three planners
    // made, about as long as that end's own questions. On a farm job walked at a hundred times real time the
    // tractor was past the end of its pass before the end was answered, and the job stopped at 8.5 % sown where
    // it had done 92 %.

    [Test]
    public void A_help_question_waits_for_the_turns_asked()
    {
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        service.Use(FromApp(Open()));
        var planner = Until(() => service.Planner);

        service.HoldWorker();
        PlannerQuestion? turn = null; bool? turnAnsweredFirst = null;
        var help = service.AskHelp((_, _) => { turnAnsweredFirst = turn!.IsDone; return new TurnHelpFound(TurnHelp.None); });
        turn = service.AskTurn(Request(planner));
        service.ReleaseWorker();

        Until(() => help.IsDone && turn.IsDone);
        Assert.That(turn.Answer, Is.Not.Null);
        Assert.That(help.Answer, Is.Not.Null);
        Assert.That(turnAnsweredFirst, Is.True, "the turn asked after the help question is answered before it is searched");
    }

    [Test]
    public void A_help_question_under_way_gives_way_to_a_turn_asked_and_is_searched_again_after_it()
    {
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        service.Use(FromApp(Open()));
        var planner = Until(() => service.Planner);

        using var begun = new ManualResetEventSlim();
        PlannerQuestion? turn = null; int searches = 0; bool stopped = false, turnAnsweredFirst = false;
        var help = service.AskHelp((_, cancel) =>
        {
            if (++searches == 1)
            {
                // Under way when the turn is asked: it is told to stop, and what it had by then is not the answer.
                begun.Set();
                stopped = cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(2));
                return new TurnHelpFound(TurnHelp.SoftBoundary);
            }
            turnAnsweredFirst = turn!.IsDone;
            return new TurnHelpFound(TurnHelp.HalfDistance);
        });
        Assert.That(begun.Wait(TimeSpan.FromSeconds(10)), Is.True, "the help question is searched while nothing else is asked");
        turn = service.AskTurn(Request(planner));

        Until(() => help.IsDone && turn.IsDone);
        Assert.That(stopped, Is.True, "the search under way was stopped for the turn");
        Assert.That(turn.Answer, Is.Not.Null);
        Assert.That(turnAnsweredFirst, Is.True);
        Assert.That(searches, Is.EqualTo(2));
        Assert.That(help.Answer?.Would, Is.EqualTo(TurnHelp.HalfDistance), "the whole search's answer, not the stopped one's");
    }

    /// <summary>A question stops the filling's search, or a help question's, under the service's gate. With that search
    /// ending between the question's look at it and the stop, its source was disposed already: the stop threw
    /// ObjectDisposedException in the GPS cycle that asked, and that cycle was lost (a robot's drive, twice in one night).</summary>
    [TestCase("_fillStop")]
    [TestCase("_laterStop")]
    public void A_search_that_ends_as_a_question_is_put_can_still_be_stopped(string field)
    {
        const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        var gate = typeof(TurnPlannerService).GetField("_gate", own)!.GetValue(service)!;
        var underWay = typeof(TurnPlannerService).GetField(field, own)!;
        CancellationTokenSource? Now() => (CancellationTokenSource?)underWay.GetValue(service);
        var c = Open();
        service.Use(FromApp(c));
        Until(() => service.Planner);

        using var end = new ManualResetEventSlim();
        if (field == "_laterStop") service.AskHelp((_, _) => { end.Wait(Wait); return new TurnHelpFound(TurnHelp.None); });
        else service.FillAround(c.Mode, 0);

        // As a question is put (Post): the search under way is looked at and stopped under the gate, and it ends in between.
        lock (gate)
        {
            var stop = Until(Now);
            end.Set();
            SpinWait.SpinUntil(() => !ReferenceEquals(Now(), stop), TimeSpan.FromSeconds(1));
            Thread.Sleep(50);
            Assert.That(stop.Cancel, Throws.Nothing);
        }
    }

    [Test]
    public void A_help_question_called_off_or_of_inputs_replaced_is_dropped()
    {
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        service.Use(FromApp(Open("6m-r6")));
        Until(() => service.Planner);

        service.HoldWorker();
        var calledOff = service.AskHelp((_, _) => new TurnHelpFound(TurnHelp.None));
        calledOff.CallOff();
        var replaced = service.AskHelp((_, _) => new TurnHelpFound(TurnHelp.None));
        service.Use(FromApp(Open("12m-r8")));
        service.ReleaseWorker();

        Until(() => calledOff.IsDone && replaced.IsDone);
        Assert.That(calledOff.IsDropped && replaced.IsDropped, Is.True);
        var made = Until(() => service.Planner);
        var asked = service.AskHelp((_, _) => new TurnHelpFound(TurnHelp.NoExtension));
        Assert.That(Until(() => asked.Answer).Would, Is.EqualTo(TurnHelp.NoExtension), "and the worker goes on");
        Assert.That(made, Is.Not.Null);
    }

    [Test]
    public void Inline_a_help_question_waits_for_the_turns_asked_and_gives_way_to_one_asked_while_it_is_searched()
    {
        // The pipeline walk's worker, as the real one: each answer three fixes.
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance, inline: true) { FixesToAnswer = _ => 3 };
        service.Use(FromApp(Open()));
        var planner = service.Planner!;
        var help = service.AskHelp((_, _) => new TurnHelpFound(TurnHelp.None));
        var turn = service.AskTurn(Request(planner));
        for (int i = 0; i < 3; i++) service.NextFix();
        Assert.That(turn.Answer, Is.Not.Null, "the turn first, three fixes on");
        Assert.That(help.IsDone, Is.False);
        // The help question is now searched; a turn asked a fix into it is answered three fixes from then.
        service.NextFix();
        var other = service.AskTurn(Request(planner) with { Way = Along.AgainstTrack, LandWay = Along.WithTrack, NotBefore = null });
        for (int i = 0; i < 3; i++) service.NextFix();
        Assert.That(other.Answer, Is.Not.Null, "the second turn three fixes after it was asked");
        Assert.That(help.IsDone, Is.False);
        for (int i = 0; i < 3; i++) service.NextFix();
        Assert.That(help.Answer, Is.Not.Null, "and the help question three fixes after that");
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

        // Taking no fixes still waits for the next one (another turn: the one answered is kept, below).
        service.FixesToAnswer = _ => 0;
        var other = Request(planner);
        var next = service.AskTurn(other with { Way = Along.AgainstTrack, LandWay = Along.WithTrack, NotBefore = null });
        Assert.That(next.IsDone, Is.False);
        service.NextFix();
        Assert.That(next.Answer, Is.Not.Null);
    }

    // ── The table of turns ──────────────────────────────────────────────────────────────────────

    [Test]
    public void A_turn_searched_is_kept_and_answered_at_once_when_asked_again()
    {
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        service.Use(FromApp(Open()));
        service.WaitIdle();
        var planner = service.Planner!;
        var first = service.AskTurn(Request(planner));
        service.WaitIdle();
        Assert.That(first.Answer?.Path, Is.Not.Null);

        // The worker held: nothing can be searched, and the answer is there on the asker's thread.
        service.HoldWorker();
        try
        {
            var again = service.AskTurn(Request(planner));
            Assert.That(again.IsDone, Is.True, "answered as it is asked");
            Assert.That(again.Answer!.Path, Is.EqualTo(first.Answer!.Path));
            // From further along the pass, while the turn still leaves ahead of that: the same turn.
            var later = service.AskTurn(Request(planner) with { NotBefore = first.Answer.LeavesAt - 1 });
            Assert.That(later.Answer?.Path, Is.EqualTo(first.Answer.Path));
            // Past where that turn leaves, another must be searched.
            var past = service.AskTurn(Request(planner) with { NotBefore = first.Answer.LeavesAt + 3 });
            Assert.That(past.IsDone, Is.False, "a later turn is searched");
        }
        finally { service.ReleaseWorker(); }
    }

    [Test]
    [Category("Corpus")] // a whole field of the corpus: nightly, not in PR CI (Docs/CI.md)
    public void The_table_is_filled_ahead_and_answers_as_the_search_does()
    {
        // As the pipeline walk has it: the worker with nothing asked fills the table, some poses a fix.
        var c = PlannerCorpus.AllCases().First(x => x.Id == "Olival|AB 159 deg|6m-r6|soft|normal");
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance, inline: true) { FixesToAnswer = _ => 5, FillPosesPerFix = 800 };
        service.Use(FromApp(c));
        var planner = (TurnPlanner)service.Planner!;
        var table = planner.Turns;
        service.FillAround(c.Mode, 0);

        // The quick round: within a few seconds of fixes every end has been looked at once.
        for (int fix = 0; fix < 100; fix++) service.NextFix();
        int quick = table.Count;
        Assert.That(quick, Is.GreaterThan(50), "ends looked at in ten seconds");
        for (int fix = 0; fix < 20_000 && !table.Filled; fix++) service.NextFix();
        Assert.That(table.Filled, Is.True, "the whole table filled");

        // Every turn the normal order asks on a field with nothing worked is answered as it is asked, and is the search's own.
        var fresh = TurnPlanner.Make(planner.Inputs);
        int asked = 0;
        var (lo, hi) = planner.PassRange!.Value;
        for (int pass = lo; pass <= hi; pass++)
            foreach (var stretch in planner.Stretches(pass))
                foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                    foreach (int across in new[] { 1, -1 })
                    {
                        if (!stretch.Allows(way)) continue;
                        var next = planner.Next(stretch.Id, way, c.Mode, new DriveState(new HashSet<StretchId> { stretch.Id }, across, 1));
                        if (next.Candidates.Count == 0) continue;
                        var request = new TurnRequest(stretch.Id, way, next.Candidates[0].Stretch, next.Candidates[0].Way);
                        var question = service.AskTurn(request);
                        Assert.That(question.IsDone, Is.True, $"{request}: answered as it is asked");
                        var own = fresh.Turn(request);
                        // What the search had no time for, the filling searched deeper.
                        if (own.Refusal?.Reason == RefusalReason.BudgetSpent) own = fresh.Turn(request with { MaxPoses = TurnTable.DeepPoses });
                        Assert.That(question.Answer!.Path == null, Is.EqualTo(own.Path == null), $"{request}");
                        Assert.That(question.Answer.Length, Is.EqualTo(own.Length).Within(1e-9), $"{request}");
                        asked++;
                    }
        Assert.That(asked, Is.GreaterThan(50));
    }

    [Test]
    public void A_quick_turn_fits_and_the_searchs_own_takes_its_place()
    {
        // G25's 36 m rig: the quick search's turn is often not the search's own.
        var c = PlannerCorpus.AllCases().First(x => x.Id == "G25 tip|AB 24 deg|36m-r10|soft|snake");
        var planner = TurnPlanner.Make(c.Inputs);
        var judge = new TurnJudge(c.Inputs);
        var hint = new FillHint(c.Mode, 0);
        var requests = new List<TurnRequest>();
        var (lo, hi) = planner.PassRange!.Value;
        for (int pass = lo; pass <= hi; pass++)
            foreach (var stretch in planner.Stretches(pass))
                foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                    foreach (int across in new[] { 1, -1 })
                        foreach (var candidate in planner.Next(stretch.Id, way, c.Mode, new DriveState(new HashSet<StretchId> { stretch.Id }, across, 1)).Candidates.Take(1))
                            requests.Add(new TurnRequest(stretch.Id, way, candidate.Stretch, candidate.Way));

        // The quick round alone: every search within its poses.
        var quick = new Dictionary<TurnRequest, TurnAnswer>();
        while (planner.Turns.FillStep(hint, default, out int poses) && poses <= TurnTable.QuickPoses * 2)
            foreach (var request in requests)
                if (!quick.ContainsKey(request) && planner.Turns.Lookup(request) is { Path: not null } found) quick[request] = found;
        Assert.That(quick, Is.Not.Empty, "turns the quick round found");
        foreach (var (request, turn) in quick)
        {
            var verdict = judge.Judge(new JudgedTurn(turn.Path!, request.From.Pass, request.Way, request.To.Pass, request.LandWay, turn.Path![0], null));
            Assert.That(verdict.Clean, Is.True, $"{request}: {verdict}");
        }

        while (planner.Turns.FillStep(hint, default, out _)) { }
        Assert.That(planner.Turns.Filled, Is.True);
        var own = TurnPlanner.Make(c.Inputs);
        int bettered = 0;
        foreach (var (request, turn) in quick)
        {
            var now = planner.Turns.Lookup(request)!;
            Assert.That(now.Length, Is.EqualTo(own.Turn(request).Length).Within(1e-9), $"{request}: the search's own turn");
            if (now.Length < turn.Length - 0.05) bettered++;
        }
        Console.WriteLine($"{quick.Count} quick turns, {bettered} bettered by the whole search");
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

    /// <summary>The working day harness (2026-12-12): with no field open the heap still held the last field's
    /// distances to its fence (`AllowedArea`). The service kept the planner it made last, to make the next one of the
    /// same field from, after the field was closed.</summary>
    [Test]
    public void The_field_closed_nothing_of_its_planner_is_kept()
    {
        using var service = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        service.Use(FromApp(Open()));
        Until(() => service.Planner);
        Assert.That(service.KeptForTheNext, Is.Not.Null, "kept while the field is open: the next planner is made from it");

        service.Use(null);
        service.WaitIdle();
        Assert.That(service.KeptForTheNext, Is.Null);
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

    [Test]
    public void A_turn_refused_for_want_of_poses_asked_with_the_deep_rounds_is_found_and_kept()
    {
        // #1174's dump: two parts joined by a neck 10 m wide, the south part worked. The turns from pass 2 into the
        // north part are not among the ends the filling lists (with nothing worked an end's candidates are the passes
        // of the south part, which have turns): asked by the tractor, each ran out of poses and was refused, and the
        // drive took the next candidate. Asked again with the deep round's poses (as the drive does), it has its turn,
        // and the table has it from then on.
        var planner = TurnPlanner.Make(new PlannerInputs(
            new PlannerField(new List<Vec2> { new(-23, -20), new(23, -20), new(23, 80), new(22, 80), new(22, 100), new(23, 100), new(23, 200), new(-23, 200), new(-23, 100), new(12, 100), new(12, 80), new(-23, 80) },
                true, Array.Empty<IReadOnlyList<Vec2>>()),
            new PlannerTrack(new List<Vec3> { new(0, 0, 0), new(0, 100, 0) }),
            new PlannerRig(new ToolGeometry(ToolMount.RearFixed, 6, 0, -1.8, 0, 0, 0), 6),
            new TurnSettings(8, 2, 70, 20)));
        var hint = new FillHint(new TurnMode(TurnOrder.Normal), 2);
        while (planner.Turns.FillStep(hint, default, out _)) { }

        var request = new TurnRequest(new StretchId(2, 0), Along.WithTrack, new StretchId(1, 1), Along.WithTrack);
        Assert.That(planner.Turns.Lookup(request), Is.Null, "not an end the filling lists");
        Assert.That(planner.Turns.Search(request).Refusal?.Reason, Is.EqualTo(RefusalReason.BudgetSpent), "asked: the time allowed runs out");

        var deeper = planner.Turns.Search(request with { MaxPoses = TurnTable.DeepPoses });
        Assert.That(deeper.Path, Is.Not.Null, deeper.Refusal?.Sentence());
        Assert.That(deeper.Length, Is.LessThanOrEqualTo(70));
        Assert.That(planner.Turns.Lookup(request)?.Path, Is.Not.Null, "kept: asked again, the table has it");
    }

    [Test]
    [Category("Corpus")] // a whole field of the corpus: nightly, not in PR CI (Docs/CI.md)
    public void An_end_refused_for_want_of_poses_is_searched_deeper_by_the_filling()
    {
        // The answer time allowed is for a tractor waiting on its answer; nothing waits on the filling. Asked, the
        // big sprayer's turn from pass 0 onto pass -2 was not found in the time allowed, and the operator was handed
        // the end though a turn fits there. (With a bend beyond the plain turn's counted three times that turn is
        // found in the time allowed; the same is shown here with half the time.)
        // The searches are what this is about: with the wide turn along the edge (#1273) these ends have a turn
        // with no search, so it is off here.
        var c = PlannerCorpus.AllCases().First(x => x.Id == "G02 endbay|Curve wave|36m-r10|hard|snake");
        var inputs = c.Inputs with { Search = c.Inputs.Search with { MaxPoses = SearchOptions.DefaultMaxPoses / 2, AlongTheEdge = false } };
        var planner = TurnPlanner.Make(inputs);
        var hint = new FillHint(c.Mode, 0);
        while (planner.Turns.FillStep(hint, default, out _)) { }
        Assert.That(planner.Turns.Filled, Is.True);

        var asked = TurnPlanner.Make(inputs);
        int deeper = 0;
        var (lo, hi) = planner.PassRange!.Value;
        for (int pass = lo; pass <= hi; pass++)
            foreach (var stretch in planner.Stretches(pass))
                foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                    foreach (int across in new[] { 1, -1 })
                        foreach (var candidate in planner.Next(stretch.Id, way, c.Mode, new DriveState(new HashSet<StretchId> { stretch.Id }, across, 1)).Candidates.Take(1))
                        {
                            var request = new TurnRequest(stretch.Id, way, candidate.Stretch, candidate.Way);
                            if (asked.Turn(request).Refusal?.Reason != RefusalReason.BudgetSpent) continue;
                            if (planner.Turns.Lookup(request) is { Path: not null }) deeper++;
                        }
        Assert.That(deeper, Is.GreaterThan(0), "ends with a turn the asked search had no time to find");
    }

    [Test]
    [Category("Corpus")] // a whole field of the corpus: nightly, not in PR CI (Docs/CI.md)
    public void An_end_with_no_turn_is_asked_again_with_each_of_the_operators_settings_changed()
    {
        // The operator is told what would give the end a turn (the maintainer, 2026-12-09). The big sprayer at a hard
        // fence: the implement must stay inside it, and many ends have a turn only with the fence soft.
        var c = PlannerCorpus.AllCases().First(x => x.Id == "G02 endbay|Curve wave|36m-r10|hard|snake");
        var planner = TurnPlanner.Make(c.Inputs);
        var soft = TurnPlanner.Make(c.Inputs with { Field = c.Inputs.Field with { FenceIsHard = false } });
        var hint = new FillHint(c.Mode, 0);
        while (planner.Turns.FillStep(hint, default, out _)) { }

        int none = 0, withSoft = 0;
        var (lo, hi) = planner.PassRange!.Value;
        for (int pass = lo; pass <= hi; pass++)
            foreach (var stretch in planner.Stretches(pass))
                foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                    foreach (int across in new[] { 1, -1 })
                    {
                        var candidates = planner.Next(stretch.Id, way, c.Mode, new DriveState(new HashSet<StretchId> { stretch.Id }, across, 1)).Candidates;
                        if (candidates.Count == 0) continue;
                        if (candidates.Any(x => planner.Turns.Lookup(new TurnRequest(stretch.Id, way, x.Stretch, x.Way))?.Path != null)) continue;
                        none++;
                        var help = planner.Turns.HelpFor(stretch.Id, way, candidates[0].Stretch, candidates[0].Way);
                        Assert.That(help, Is.Not.Null, $"{stretch.Id} {way}: worked out");
                        if ((help & TurnHelp.SoftBoundary) == 0) continue;
                        withSoft++;
                        var there = soft.Stretches(pass).First(q => q.From < stretch.To && q.To > stretch.From);
                        var onSoft = soft.Next(there.Id, way, c.Mode, new DriveState(new HashSet<StretchId> { there.Id }, across, 1)).Candidates;
                        Assert.That(onSoft.Any(x => soft.Turn(new TurnRequest(there.Id, way, x.Stretch, x.Way)).Path != null), Is.True, $"{stretch.Id} {way}: a turn with the fence soft");
                    }
        Console.WriteLine($"{none} ends with no turn, {withSoft} with one at a soft fence");
        Assert.That(withSoft, Is.GreaterThan(0));
        // The working day harness (2026-12-12): parked with a field open the heap grew 6.7 MB. The planners with one
        // setting changed each worked out the field's distances to its fence again, three more copies of the largest
        // thing a planner has. The field is the same: they share the planner's.
        Assert.That(planner.Turns.ChangedPlanners, Is.Not.Empty);
        Assert.That(planner.Turns.ChangedPlanners.All(p => p.Area.FenceKept && p.Area.ObstaclesKept), Is.True,
            "the planners with a setting changed keep the field's distances");
    }
}
