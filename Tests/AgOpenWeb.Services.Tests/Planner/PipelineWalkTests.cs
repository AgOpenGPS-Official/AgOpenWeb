// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// The app walked through its pipeline over the planner's corpus (<see cref="PipelineWalk"/>), measured as the planner's
/// plain walk is: the same cases, the same start, the same rule for going on by hand, the same judge. The present
/// U-turn method, for the comparison of Plans/UTURN_PLANNER_BUILD_PLAN.md's Phase 1 (nothing here holds it to
/// anything); and the search planner switched on, held against the plain walk field by field (2.6,
/// <see cref="WalkComparison"/>). All explicit: minutes for a sample, hours for the corpus (a spot instance).
/// </summary>
[TestFixture]
public class PipelineWalkTests
{
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    private sealed record Walked(string Id, PipelineWalkResult Result, double Ground, double Ms, WalkResult? Plain = null, WalkDivergence? Divergence = null)
    {
        /// <summary>For an open difference: whether the same difference came again when the field was walked a second
        /// time, alone (null when not walked again).</summary>
        public bool? Repeats { get; set; }
    }

    /// <summary>WALK_KMH: the walks' speed (9 km/h unless set). WALK_PI=1: each planner answer comes the fixes its search
    /// takes on the Pi 4B (<see cref="PipelineWalk.PiMicrosecondsPerPose"/>).</summary>
    private static double Kmh => double.TryParse(Environment.GetEnvironmentVariable("WALK_KMH"), NumberStyles.Float, CultureInfo.InvariantCulture, out double k) ? k : 9;
    private static bool PiTime => Environment.GetEnvironmentVariable("WALK_PI") == "1";

    /// <summary>About how much pass a case has: the fence's area over the tool's width. Only to start the big walks first.</summary>
    private static double Size(CorpusCase c)
    {
        var f = c.Field.Fence;
        double a = 0;
        for (int i = 0; i < f.Count; i++) { var p = f[i]; var q = f[(i + 1) % f.Count]; a += p.Easting * q.Northing - q.Easting * p.Northing; }
        return Math.Abs(a) / 2 / c.Rig.Width;
    }

    /// <param name="planner">The planner switched on, each walk held against the plain walk of the field.</param>
    private static List<Walked> Walk(int every, int offset = 0, bool planner = false)
    {
        // With WALK_OUT each walk is written as it ends, and a walk already in the folder's walks.tsv is not walked again:
        // a run cut short is carried on by running it again.
        string? dir = Environment.GetEnvironmentVariable("WALK_OUT") is { Length: > 0 } d ? d : null;
        var done = new HashSet<string>(StringComparer.Ordinal);
        if (dir != null && File.Exists(Path.Combine(dir, "walks.tsv")))
            foreach (var line in File.ReadLines(Path.Combine(dir, "walks.tsv")).Skip(1)) done.Add(line.Split('\t')[0]);
        // The biggest first, so the longest walks do not finish alone at the end. WALK_IDS (cases separated by ';') walks
        // only those.
        var cases = PlannerCorpus.AllCases().Where((_, i) => i % every == offset).Where(c => !done.Contains(c.Id))
            .Where(c => Environment.GetEnvironmentVariable("WALK_IDS") is not { Length: > 0 } ids || ids.Split(';').Contains(c.Id)).OrderByDescending(Size).ToList();
        Console.WriteLine($"{cases.Count} walks to go ({done.Count} already in {dir})");
        var all = new System.Collections.Concurrent.ConcurrentBag<Walked>();
        var gate = new object();
        int ended = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // A walk drives the app's whole pipeline and holds some hundreds of megabytes while it runs: WALK_THREADS caps how
        // many run at once (64 at once filled 128 GB).
        var options = new ParallelOptions { MaxDegreeOfParallelism = int.TryParse(Environment.GetEnvironmentVariable("WALK_THREADS"), out int n) ? n : Environment.ProcessorCount };
        // One case at a time to each thread, in the order given (a list's own partitioning hands out chunks).
        var source = System.Collections.Concurrent.Partitioner.Create(cases, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering);
        Parallel.ForEach(source, options, c =>
        {
            var table = TurnPlanner.Make(c.Inputs);
            if (table.PassRange is not { } range) return;
            double ground = 0;
            for (int k = range.Lowest; k <= range.Highest; k++) ground += table.Stretches(k).Where(s => s.Low.Cause != EndCause.NoEnd).Sum(s => s.Length);
            if (WalkStart(table) is not { } start) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            PipelineWalkResult r;
            try { r = PipelineWalk.Run(c, table, start.Id, Along.WithTrack, across: +1, planner: planner, kmh: Kmh, piTime: PiTime); }
            catch (Exception ex) { r = new PipelineWalkResult { End = "threw " + ex.GetType().Name + ": " + ex.Message }; }
            double ms = sw.Elapsed.TotalMilliseconds;
            var plain = planner ? PlainWalk.Run(table, start.Id, Along.WithTrack, c.Mode, across: +1, byHand: true) : null;
            var w = new Walked(c.Id, r, ground, ms, plain, plain != null ? WalkComparison.First(table, plain, r) : null);
            all.Add(w);
            lock (gate)
            {
                string line = F($"{++ended}/{cases.Count} at {clock.Elapsed.TotalMinutes:F1} min: {c.Id} {w.Ms / 1000:F0} s");
                if (dir != null) { Append(w, dir); File.AppendAllLines(Path.Combine(dir, "progress.txt"), new[] { line }); }
                Console.WriteLine(line);
            }
        });
        // An open difference is walked again, alone: one that does not come back depended on how loaded the machine
        // was (seen once on the sample, G08, not found), and is told apart from one that does. The first WALK_AGAIN
        // (20) only: on the corpus the first 28 all came back, and the 415 would take hours on one thread.
        int again = int.TryParse(Environment.GetEnvironmentVariable("WALK_AGAIN"), out int k) ? k : 20;
        foreach (var w in all.Where(w => w.Divergence is { Explained: null }).OrderBy(w => w.Id, StringComparer.Ordinal).Take(again))
        {
            var c = PlannerCorpus.AllCases().First(x => x.Id == w.Id);
            var table = TurnPlanner.Make(c.Inputs);
            var start = WalkStart(table)!;
            var second = WalkComparison.First(table, w.Plain!, PipelineWalk.Run(c, table, start.Id, Along.WithTrack, across: +1, planner: true, kmh: Kmh, piTime: PiTime));
            w.Repeats = second is { } a && a.Same == w.Divergence!.Same && a.Piped == w.Divergence.Piped;
            if (dir != null) File.AppendAllLines(Path.Combine(dir, "again.tsv"), new[] { $"{w.Id}\t{w.Repeats}\t{second?.ToString() ?? "the same steps"}" });
        }
        return all.OrderBy(w => w.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>Where the walks of a case start: the first stretch, from the lowest pass up, with the landing room to drive
    /// on, the way the track runs, the work going up. Put on a sliver at a field's tip (G25: 0.3 m), the tractor is off it
    /// at once and the app's guidance, looking ahead, takes another pass: the walks parted over their start.</summary>
    internal static Stretch? WalkStart(ITurnPlanner table)
    {
        if (table.PassRange is not { } range) return null;
        for (int k = range.Lowest; k <= range.Highest; k++)
            foreach (var st in table.Stretches(k))
                if (st.Low.Cause != EndCause.NoEnd && st.Allows(Along.WithTrack) && st.Length >= table.Inputs.Settings.LandingRoom) return st;
        return null;
    }

    [Test, Explicit("the present method over one case in 119 of the corpus: some minutes")]
    public void The_present_method_on_a_sample_of_the_corpus() => Report(Walk(every: 119));

    [Test, Explicit("the present method over every case of the corpus, for a spot instance; WALK_OUT names a folder for the walks")]
    public void The_present_method_on_the_whole_corpus() => Report(Quietly(() => Walk(every: 1)));

    [Test, Explicit("the planner through the pipeline over one case in 119 of the corpus, against the plain walk: some minutes")]
    public void The_planner_through_the_pipeline_on_a_sample_of_the_corpus() => Report(Walk(every: 119, planner: true));

    [Test, Explicit("the planner through the pipeline over every case of the corpus, against the plain walk, for a spot instance; WALK_OUT names a folder")]
    public void The_planner_through_the_pipeline_on_the_whole_corpus() => Report(Quietly(() => Walk(every: 1, planner: true)));

    /// <summary>The app's own log lines (some twelve million over the corpus) would all pass through the console's one
    /// lock: silenced while the walks run; WALK_OUT's progress.txt says how far they are.</summary>
    private static List<Walked> Quietly(Func<List<Walked>> walk)
    {
        var console = Console.Out;
        Console.SetOut(TextWriter.Null);
        try { return walk(); }
        finally { Console.SetOut(console); }
    }

    [Test, Explicit("one walk, told in full: WALK_ID names the case, WALK_PLANNER=1 switches the planner on")]
    public void Tell()
    {
        var c = PlannerCorpus.AllCases().First(x => x.Id == (Environment.GetEnvironmentVariable("WALK_ID") ?? "Baetas|1 Principal AB 8 deg|3m-r6|soft|normal"));
        var table = TurnPlanner.Make(c.Inputs);
        var range = table.PassRange!.Value;
        bool planner = Environment.GetEnvironmentVariable("WALK_PLANNER") == "1";
        var start = WalkStart(table)!;
        var r = PipelineWalk.Run(c, table, start.Id, Along.WithTrack, +1, keepPaths: true, planner: planner, kmh: Kmh, piTime: PiTime);
        if (planner)
            Console.WriteLine("against the plain walk: " + (WalkComparison.First(table, PlainWalk.Run(table, start.Id, Along.WithTrack, c.Mode, across: +1, byHand: true), r)?.ToString() ?? "the same steps"));
        foreach (var e in r.Events) Console.WriteLine("EVENT " + e);
        if (Environment.GetEnvironmentVariable("WALK_DRAW") is { Length: > 0 } draw) Draw(c, r.Turns[int.Parse(draw)], draw + ".svg");
        foreach (var t in r.Turns) Console.WriteLine(F($"TURN {t.From} {t.Way} -> {t.To} {t.LandWay} onto {t.Onto}{(t.OntoWorked ? " (worked)" : "")}: {t.Verdict.Length:F0} m, {t.Verdict}"));
        foreach (var h in r.HandMoves) Console.WriteLine(F($"HAND {h.From} -> {h.To}: {h.Why}"));
        foreach (var n in r.Notices) Console.WriteLine(F($"NOTICE {n.Value}x {n.Key}"));
        if (r.Unworked.Count > 0) Console.WriteLine("never driven: " + string.Join("; ", r.Unworked));
        Console.WriteLine(F($"{r.Cycles} cycles, mean {r.CycleMeanMs:F2} ms, most {r.CycleMaxMs:F1} ms; driven {r.Metres:F0} m; unworked {r.Unworked.Count}; end {r.End}"));
    }

    /// <summary>The three fields driven in AgOpenGPS, from the start the spike used for them (the middle pass, its
    /// longest stretch, the way the track runs, turning left), each method until it would first go on by hand; then
    /// each the whole field, on by hand.</summary>
    [Test, Explicit("a whole field walked through the pipeline: a minute or two")]
    public void A_tractor_put_on_the_next_pass_is_not_read_as_driving_across_its_heading()
    {
        // Baetas: put on pass after pass 6 m apart where no turn fits, the walk moved the tractor 6 m sideways in a fix.
        // The app's dual heading check reads a move under 10 m as travel: twice in a row it was 63° off the antenna's
        // heading and AutoSteer went off. A tractor does not move sideways; put on a pass, it stands while engaged.
        var c = PlannerCorpus.AllCases().Single(x => x.Id == "Baetas|1 Principal AB 8 deg|6m-r6|hard|normal");
        var table = TurnPlanner.Make(c.Inputs);
        var r = PipelineWalk.Run(c, table, WalkStart(table)!.Id, Along.WithTrack, +1, planner: true);
        Assert.That(r.HandMoves.Where(h => h.Why.Contains("antenna")), Is.Empty);
    }

    [Test]
    public void A_turn_refused_for_want_of_poses_is_waited_for_and_driven()
    {
        // #1174's dump, and an obstacle turn of 2026-12-24 (the planner made again, its table empty): a turn the
        // tractor asked ran out of poses and was refused, and the drive took the next candidate, leaving the stretch
        // the order put first. With the deep round's poses each had its turn, found in seconds on the Pi, long before
        // the tractor was at the end. Two parts joined by a neck 10 m wide: from pass 2 into the north part the
        // order's first is pass 1 beyond the neck, a turn the time allowed does not find.
        var field = new CorpusField("neck",
            new List<Vec2> { new(-23, -20), new(23, -20), new(23, 80), new(22, 80), new(22, 100), new(23, 100), new(23, 200), new(-23, 200), new(-23, 100), new(12, 100), new(12, 80), new(-23, 80) },
            Array.Empty<IReadOnlyList<Vec2>>(),
            new List<(string, IReadOnlyList<Vec3>)> { ("AB north", new List<Vec3> { new(0, 0, 0), new(0, 100, 0) }) });
        var c = new CorpusCase(field, 0, new CorpusRig("6m-r8", new ToolGeometry(ToolMount.RearFixed, 6, 0, -1.8, 0, 0, 0), 8, 2),
            true, new TurnMode(TurnOrder.Normal), "normal");
        var r = PipelineWalk.Run(c, TurnPlanner.Make(c.Inputs), new StretchId(-3, 0), Along.AgainstTrack, +1, byHand: false,
            planner: true, kmh: 10, piTime: true);
        var into = r.Turns.FirstOrDefault(t => t.From == 2);
        Assert.That(into, Is.Not.Null, "a turn from pass 2 into the north part");
        Assert.That(into!.Onto, Is.EqualTo(new StretchId(1, 1)), "the order's first: pass 1 beyond the neck");
        Assert.That(into.Verdict.Clean, Is.True, into.Verdict.ToString());
    }

    [Test, Explicit("the three fields driven in AgOpenGPS, both methods: some minutes")]
    public void The_fields_driven_in_AgOpenGPS()
    {
        foreach (var d in PlannerCorpus.AgOpenGpsDrives)
        {
            var c = PlannerCorpus.AllCases().First(x => x.Field.Name == d.Field && x.Field.Tracks[x.Track].Name == d.Track && x.Rig.Name == d.Rig && !x.Hard && x.ModeName == d.Mode);
            // The farm fields went to AgOpenGPS as the spike had them: the fence only, without their obstacles.
            if (PlannerCorpus.Farm.Any(f => f.Name == c.Field.Name)) c = c with { Field = c.Field with { Obstacles = Array.Empty<IReadOnlyList<Models.Base.Vec2>>() } };
            var table = TurnPlanner.Make(c.Inputs);
            var range = table.PassRange!.Value;
            int mid = (range.Lowest + range.Highest) / 2;
            var start = table.Stretches(mid).OrderByDescending(s => s.Length).First();
            int Side(int k) => k < mid ? -1 : k > mid ? 1 : 0;
            int lower = Enumerable.Range(range.Lowest, mid - range.Lowest).Count(k => table.Stretches(k).Count > 0);
            int lowerLandable = Enumerable.Range(range.Lowest, mid - range.Lowest).Count(k => table.Stretches(k).Any(s => s.Low.CanLand || s.High.CanLand));

            var plain = PlainWalk.Run(table, start.Id, Along.WithTrack, c.Mode, across: -1);
            var plainPasses = plain.Worked.Select(w => w.Stretch.Pass).Distinct().ToList();
            var present = PipelineWalk.Run(c, table, start.Id, Along.WithTrack, -1, byHand: false);
            var presentPasses = present.Driven.Where(x => x.Value >= 5).Select(x => x.Key.Pass).Distinct().ToList();

            Console.WriteLine($"{c.Id}: start pass {mid}, {lower} passes with ground on the left ({lowerLandable} with room to land on). AgOpenGPS: {d.What}");
            Console.WriteLine(F($"  planner, to the first stop:  {plainPasses.Count} passes ({plainPasses.Count(k => Side(k) < 0)} on the left), {plain.Turns.Count} turns; {plain.End}"));
            Console.WriteLine(F($"  present, to the first stop:  {presentPasses.Count} passes ({presentPasses.Count(k => Side(k) < 0)} on the left), {present.Turns.Count} turns ({present.Turns.Count(t => !t.Verdict.Clean)} break a rule); {present.End}"));
            foreach (var t in present.Turns.Where(t => !t.Verdict.Clean)) Console.WriteLine(F($"    {t.From} -> {t.To}: {t.Verdict.Length:F0} m, {t.Verdict}"));

            var plainAll = PlainWalk.Run(table, start.Id, Along.WithTrack, c.Mode, across: -1, byHand: true);
            var presentAll = PipelineWalk.Run(c, table, start.Id, Along.WithTrack, -1, byHand: true);
            Console.WriteLine(F($"  planner, the whole field:    {plainAll.Turns.Count} turns, {plainAll.HandMoves.Count} moves by hand, {plainAll.Turns.Count(t => !t.Verdict.Clean)} turns break a rule"));
            Console.WriteLine(F($"  present, the whole field:    {presentAll.Turns.Count} turns, {presentAll.HandMoves.Count} moves by hand ({presentAll.Silent} with nothing said), {presentAll.Turns.Count(t => !t.Verdict.Clean)} turns break a rule, {presentAll.Unworked.Count} stretches never driven"));
        }
    }

    /// <summary>A turn drawn, for looking at: the fence and obstacles near it, the two passes, the path, where it was planned.</summary>
    private static void Draw(CorpusCase c, PipelineTurn t, string file)
    {
        var judge = new TurnJudge(c.Inputs);
        var p = t.Path!;
        double e0 = p.Min(q => q.Easting) - 40, e1 = p.Max(q => q.Easting) + 40, n0 = p.Min(q => q.Northing) - 40, n1 = p.Max(q => q.Northing) + 40;
        string Pt(double e, double n) => F($"{e - e0:F2},{n1 - n:F2}");
        string Line(IEnumerable<(double E, double N)> pts, string colour, double width) => $"<polyline fill='none' stroke='{colour}' stroke-width='{width}' points='{string.Join(" ", pts.Select(q => Pt(q.E, q.N)))}'/>";
        var sb = new System.Text.StringBuilder(F($"<svg xmlns='http://www.w3.org/2000/svg' width='{(e1 - e0) * 8:F0}' height='{(n1 - n0) * 8:F0}' viewBox='0 0 {e1 - e0:F1} {n1 - n0:F1}'><rect width='100%' height='100%' fill='white'/>"));
        sb.Append(Line(c.Field.Fence.Append(c.Field.Fence[0]).Select(q => (q.Easting, q.Northing)), "black", 0.4));
        foreach (var o in c.Field.Obstacles) sb.Append(Line(o.Append(o[0]).Select(q => (q.Easting, q.Northing)), "brown", 0.4));
        foreach (var (k, w, col) in new[] { (t.From, t.Way, "green"), (t.To, t.LandWay, "blue") })
        {
            var l = judge.Line(k, w);
            var pts = new List<(double, double)>();
            for (double s = 0; s <= l.Length; s += 2) { var q = l.PointAt(s); if (q.Easting > e0 && q.Easting < e1 && q.Northing > n0 && q.Northing < n1) pts.Add((q.Easting, q.Northing)); }
            sb.Append(Line(pts, col, 0.25));
        }
        sb.Append(Line(p.Select(q => (q.Easting, q.Northing)), "red", 0.3));
        sb.Append(F($"<circle cx='{t.PlannedAt.Easting - e0:F2}' cy='{n1 - t.PlannedAt.Northing:F2}' r='1' fill='orange'/>"));
        sb.Append(F($"<circle cx='{p[0].Easting - e0:F2}' cy='{n1 - p[0].Northing:F2}' r='0.7' fill='red'/></svg>"));
        File.WriteAllText(file, sb.ToString());
        Console.WriteLine("drawn " + Path.GetFullPath(file) + ": " + t.Verdict);
    }

    /// <summary>One walk's rows added to the folder's four files (each begun with its header).</summary>
    private static void Append(Walked w, string dir)
    {
        Directory.CreateDirectory(dir);
        void Add(string file, string header, IEnumerable<string> rows)
        {
            string path = Path.Combine(dir, file);
            bool fresh = !File.Exists(path);
            File.AppendAllLines(path, fresh ? rows.Prepend(header) : rows);
        }
        // walks.tsv last: a walk in it is a walk whose other rows are written.
        Add("hand.tsv", "case\tfrom\tto\twhy", w.Result.HandMoves.Select(h => $"{w.Id}\t{h.From}\t{h.To}\t{h.Why}"));
        Add("turns.tsv", "case\tfrom\tto\tjudged length m\ttimes the plain turn\tonto worked ground\tkeeps every rule\tverdict\tsince landing m\toff at start m\tdegrees off at start\toff path most m\tfence least m",
            w.Result.Turns.Select(t => F($"{w.Id}\t{t.From}\t{t.To}\t{t.Verdict.Length:F1}\t{t.Verdict.TimesPlain:F2}\t{t.OntoWorked}\t{t.Verdict.Clean}\t{t.Verdict}\t{t.SinceLanding:F1}\t{t.OffAtStart:F2}\t{t.DegreesOffAtStart:F1}\t{t.OffPathMost:F2}\t{t.FenceLeast:F2}")));
        Add("notices.tsv", "case\ttimes\tnotice", w.Result.Notices.Select(n => $"{w.Id}\t{n.Value}\t{n.Key}"));
        if (w.Plain != null)
        {
            var d = w.Divergence;
            Add("compare.tsv", "case\tplain steps\tpipeline steps\tsame steps\tplain\tpipeline\texplained",
                new[] { $"{w.Id}\t{w.Plain.Steps.Count}\t{w.Result.Steps.Count}\t{d?.Same ?? w.Plain.Steps.Count}\t{d?.Plain}\t{d?.Piped}\t{(d == null ? "the same" : d.Explained ?? "OPEN")}" });
            // An open difference with what the app did around it, to look into.
            if (d is { Explained: null })
                Add("open.txt", "Differences from the plain walk not explained, with the pipeline walk's events up to them", new[] { $"{w.Id}: {d}" }
                    .Concat(EventsUpTo(w.Result, d.Same).Select(e => "    " + e)).Append(""));
        }
        Add("walks.tsv", "case\tturns\tby hand\tby hand with nothing said\tground m\tdriven m\tdriven before a hand move m\tstretches never driven\tturns abandoned\tturns onto worked ground\tredriven m\tcycles\tcycle mean ms\tcycle most ms\tcycles over 10 ms\tcycles over 50 ms\tms\tend",
            new[] { F($"{w.Id}\t{w.Result.Turns.Count}\t{w.Result.HandMoves.Count}\t{w.Result.Silent}\t{w.Ground:F1}\t{w.Result.Metres:F1}\t{w.Result.MetresBeforeHand:F1}\t{w.Result.Unworked.Count}\t{w.Result.Abandoned}\t{w.Result.Turns.Count(t => t.OntoWorked)}\t{w.Result.Redriven:F0}\t{w.Result.Cycles}\t{w.Result.CycleMeanMs:F3}\t{w.Result.CycleMaxMs:F1}\t{w.Result.CyclesOver10Ms}\t{w.Result.CyclesOver50Ms}\t{w.Ms:F0}\t{w.Result.End}") });
    }

    /// <summary>The pipeline walk's events about the step where it parted from the plain walk: from the step before it.</summary>
    private static IEnumerable<string> EventsUpTo(PipelineWalkResult r, int step)
    {
        int seen = 0, at = 0;
        for (; at < r.Events.Count && seen < step; at++)
            if (r.Events[at].Contains(" TURN done") || r.Events[at].Contains(" HAND ")) seen++;
        return r.Events.Skip(Math.Max(0, at - 6)).Take(14);
    }

    /// <summary>The figures of the walks of this run (a run carried on reports only its own; the folder holds them all).</summary>
    private static void Report(List<Walked> all)
    {
        if (all.Count == 0) return;
        int turns = all.Sum(w => w.Result.Turns.Count), hand = all.Sum(w => w.Result.HandMoves.Count);
        if (all.Any(w => w.Plain != null))
        {
            var compared = all.Where(w => w.Plain != null).ToList();
            var open = compared.Where(w => w.Divergence is { Explained: null }).ToList();
            Console.WriteLine(F($"Against the plain walk: {compared.Count} fields, {compared.Count(w => w.Divergence == null)} the same steps, {compared.Count(w => w.Divergence is { Explained: not null })} explained, {open.Count} open ({open.Count(w => w.Repeats == true)} walked again alone and the same, {open.Count(w => w.Repeats == false)} not)"));
            Console.WriteLine(F($"  plain walk: {compared.Sum(w => w.Plain!.Turns.Count)} turns, {compared.Sum(w => w.Plain!.HandMoves.Count)} moves by hand"));
            foreach (var g in compared.Where(w => w.Divergence is { Explained: not null })
                         .GroupBy(w => System.Text.RegularExpressions.Regex.Replace(w.Divergence!.Explained!, @"-?\d+(\.\d+)?", "#")).OrderByDescending(g => g.Count()))
                Console.WriteLine(F($"  explained {g.Count(),4}: {g.Key}"));
            foreach (var w in open) Console.WriteLine($"  OPEN{(w.Repeats == false ? " (once: not again alone)" : "")} {w.Id}: {w.Divergence}");
        }
        double ground = all.Sum(w => w.Ground), driven = all.Sum(w => w.Result.Metres), before = all.Sum(w => w.Result.MetresBeforeHand);
        Console.WriteLine(F($"{all.Count} fields walked by the {(all.Any(w => w.Plain != null) ? "planner" : "present method")} through the pipeline: {turns} turns, {hand} moves by hand ({all.Sum(w => w.Result.Silent)} with nothing said; {all.Count(w => w.Result.HandMoves.Count == 0)} fields with none)"));
        Console.WriteLine(F($"  pass driven: {100 * driven / ground:F1} % of what the tables hold; before the first move by hand {100 * before / ground:F1} %; stretches never driven {all.Sum(w => w.Result.Unworked.Count)}; driven again over worked ground {all.Sum(w => w.Result.Redriven) / 1000:F0} km"));
        var bad = all.SelectMany(w => w.Result.Turns).Where(t => !t.Verdict.Clean).ToList();
        Console.WriteLine(F($"  turns that break a rule: {bad.Count}; onto worked ground {all.Sum(w => w.Result.Turns.Count(t => t.OntoWorked))}; abandoned {all.Sum(w => w.Result.Abandoned)}"));
        foreach (var g in bad.SelectMany(t => t.Verdict.Breaches.Select(b => b.Rule)).GroupBy(x => x).OrderByDescending(g => g.Count()))
            Console.WriteLine(F($"    {g.Count(),6} {g.Key}"));
        foreach (var g in all.SelectMany(w => w.Result.HandMoves.Select(h => System.Text.RegularExpressions.Regex.Replace(h.Why, @"-?\d+(\.\d+)?", "#"))).GroupBy(h => h).OrderByDescending(g => g.Count()).Take(14))
            Console.WriteLine(F($"  by hand {g.Count(),6}: {g.Key}"));
        var lengths = all.SelectMany(w => w.Result.Turns).Select(t => t.Verdict.Length).OrderBy(x => x).ToList();
        if (lengths.Count > 0) Console.WriteLine(F($"  turns: half under {lengths[lengths.Count / 2]:F0} m, 99 % under {lengths[lengths.Count * 99 / 100]:F0} m, the longest {lengths[^1]:F0} m"));
        Console.WriteLine(F($"  GPS cycle: mean {all.Where(w => w.Result.Cycles > 0).Average(w => w.Result.CycleMeanMs):F2} ms, most {all.Max(w => w.Result.CycleMaxMs):F1} ms; cycles over 10 ms {all.Sum(w => w.Result.CyclesOver10Ms)}, over 50 ms {all.Sum(w => w.Result.CyclesOver50Ms)} of {all.Sum(w => (long)w.Result.Cycles)}"));
        foreach (var g in all.GroupBy(w => System.Text.RegularExpressions.Regex.Replace(w.Result.End, @"-?\d+(\.\d+)?", "#")).OrderByDescending(g => g.Count()))
            Console.WriteLine(F($"  ended {g.Count(),4}: {g.Key}"));
    }
}
