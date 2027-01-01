// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>Whole fields worked from the planner's answers alone (the plain walk of step 1.1, on the planner of
/// steps 1.2 to 1.7): the order, the turns and the judge together.</summary>
[TestFixture]
public class PlannerWalkTests
{
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    private sealed record Walked(string Id, WalkResult Result, double Ground, double Ms, int Pockets, int ToPockets);

    /// <summary>One case in <paramref name="every"/> of the corpus (field, track, rig, fence, mode), walked from the
    /// first stretch of its lowest pass, on by hand where there is no turn.</summary>
    private static List<Walked> Walk(int every, int offset = 0)
    {
        var cases = PlannerCorpus.Cases().Where((_, i) => i % every == offset).ToList();
        var all = new System.Collections.Concurrent.ConcurrentBag<Walked>();
        Parallel.ForEach(cases, c =>
        {
            var planner = TurnPlanner.Make(c.Inputs);
            if (planner.PassRange is not { } range) return;
            double ground = 0;
            for (int k = range.Lowest; k <= range.Highest; k++) ground += planner.Stretches(k).Where(s => s.Low.Cause != EndCause.NoEnd).Sum(s => s.Length);
            var start = planner.Stretches(range.Lowest)[0];
            if (start.Low.Cause == EndCause.NoEnd) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = PlainWalk.Run(planner, start.Id, Along.WithTrack, c.Mode, byHand: true);
            bool Pocket(StretchId id) => planner.Stretches(id.Pass)[id.Index] is { Low.CanLand: false, High.CanLand: false };
            int pockets = 0;
            for (int k = range.Lowest; k <= range.Highest; k++) pockets += planner.Stretches(k).Count(s => Pocket(s.Id));
            all.Add(new Walked(c.Id, result, ground, sw.Elapsed.TotalMilliseconds, pockets, result.HandMoves.Count(h => Pocket(h.To))));
        });
        return all.OrderBy(w => w.Id, StringComparer.Ordinal).ToList();
    }

    [Test]
    public void A_bay_is_worked_in_one_visit_once_the_work_has_turned_back()
    {
        // The maintainer's drive of 2026-12-11 (8 m, radius 6): from pass -1 down to the edge at pass -19, back to
        // pass 0 and up. With the work still held to the lower side, pass 3 was followed by a 108 m turn into the
        // bay (pass 2's second stretch) with pass 4 unworked 10 m away; the bay was worked down to pass -2 and up
        // to pass 5, left for pass 4, and come back to from pass 7 for pass 6. The work goes on to the side of the
        // last turn, and the bay in one visit. (Since a far turn is found in the time allowed, pass -19 is followed
        // by the turn into the bay at pass -2 and not by pass 0: the bay is worked up to pass 6, the field up from
        // pass 7 and then down from pass 6. The bay's last stretch, on pass -3, is left to the end: the order of
        // the passes is a rule of its own, and not this test's.)
        var inputs = TurnSearchTests.Harness("G04 sidebay", 0);
        inputs = inputs with { Settings = inputs.Settings with { Radius = 6 } };
        var planner = TurnPlanner.Make(inputs);
        var walk = PlainWalk.Run(planner, new StretchId(-1, 0), Along.WithTrack, new TurnMode(TurnOrder.Normal, 0), across: -1, byHand: true);
        var order = walk.Steps.Where(s => s.To != null).Select(s => s.To!.Value).ToList();
        Assert.That(Math.Abs(order.IndexOf(new StretchId(3, 0)) - order.IndexOf(new StretchId(4, 0))), Is.EqualTo(1), "pass 3 and the pass beside it are worked one after the other");
        var bay = order.Select((id, at) => (id, at)).Where(x => x.id.Index == 1 && x.id.Pass >= -2).Select(x => x.at).ToList();
        Assert.That(bay.Count, Is.GreaterThanOrEqualTo(9), "the bay's stretches of passes -2 to 6");
        Assert.That(bay[^1] - bay[0], Is.EqualTo(bay.Count - 1), "one after another, with no pass outside the bay between them");
    }

    [Test, Category("Corpus")] // the whole corpus: nightly, not in PR CI (Docs/CI.md)
    public void Fields_of_the_corpus_are_worked_and_every_turn_keeps_every_rule() => Report(Walk(every: 119), atLeast: 40);

    [Test, Explicit("some ten minutes of processor time: one case in thirteen, for the figures")]
    public void The_corpus_one_case_in_thirteen() => Report(Walk(every: 13, offset: 5), atLeast: 400);

    [Test, Explicit("every case of the corpus: some seven hours of processor time, for a spot instance; WALK_OUT names a folder for the walks and the moves by hand")]
    public void The_whole_corpus() => Report(Walk(every: 1), atLeast: 2500);

    /// <summary>Found in the whole corpus (5,536 walks): a turn whose last metres ran along the pass it lands on, before
    /// that pass's stretch begins. The tractor is on the pass from where it joins it, so it landed where the stretch is
    /// not, without the room ahead; the answer said it landed at the end of the path.</summary>
    [TestCase("Baetas|1 Principal AB 8 deg|3m-r6|soft|normal")]
    [TestCase("G18 slant|Curve wave|21m-r8|soft|normal")]
    [TestCase("G18 slant|Curve wave|21m-r8|soft|skip1")]
    [Category("Corpus")] // a whole field of the corpus: nightly, not in PR CI (Docs/CI.md)
    public void A_turn_does_not_run_along_the_pass_it_lands_on_before_the_stretch(string id)
    {
        var c = PlannerCorpus.Cases().First(x => x.Id == id);
        var planner = TurnPlanner.Make(c.Inputs);
        var range = planner.PassRange!.Value;
        var r = PlainWalk.Run(planner, planner.Stretches(range.Lowest)[0].Id, Along.WithTrack, c.Mode, byHand: true);
        Assert.That(r.Turns.Where(t => !t.Verdict.Clean).Select(t => F($"{t.From} -> {t.To}: {t.Verdict}")), Is.Empty);
        Assert.That(r.Faults, Is.Empty);
        Assert.That(r.Unworked, Is.Empty);
    }

    [Test, Explicit("one walk, told in full")]
    public void Tell()
    {
        var c = PlannerCorpus.Cases().Where((_, i) => i % 119 == 0).Where(x => x.ModeName == (Environment.GetEnvironmentVariable("WALK_MODE") ?? "skip1")).Skip(int.Parse(Environment.GetEnvironmentVariable("WALK_N") ?? "0")).First();
        var planner = TurnPlanner.Make(c.Inputs);
        var range = planner.PassRange!.Value;
        Console.WriteLine(F($"{c.Id}: passes {range.Lowest} to {range.Highest}; pieces {string.Join(" ", Enumerable.Range(range.Lowest, range.Highest - range.Lowest + 1).Select(k => $"{k}:[{string.Join(",", planner.Stretches(k).Select(s => F($"{s.From:F0}..{s.To:F0}{(s.Low.CanLand ? "" : "x")}{(s.High.CanLand ? "" : "X")}")))}]"))}"));
        var r = PlainWalk.Run(planner, planner.Stretches(range.Lowest)[0].Id, Along.WithTrack, c.Mode, byHand: true);
        Console.WriteLine("worked: " + string.Join(" ", r.Worked.Select(w => F($"{w.Stretch.Pass}.{w.Stretch.Index}({w.Metres:F0})"))));
        foreach (var h in r.HandMoves) Console.WriteLine(F($"HAND {h.From} -> {h.To}: {h.Why}"));
    }

    [Test, Explicit("one case's turns that the judge faults, with the stretches")]
    public void Faulted()
    {
        string id = Environment.GetEnvironmentVariable("WALK_ID") ?? "I05 endbay|Curve bow|12m-r8|soft|snake";
        var c = PlannerCorpus.Cases().First(x => x.Id == id);
        var planner = TurnPlanner.Make(c.Inputs);
        var range = planner.PassRange!.Value;
        var r = PlainWalk.Run(planner, planner.Stretches(range.Lowest)[0].Id, Along.WithTrack, c.Mode, byHand: true);
        foreach (var t in r.Turns.Where(t => !t.Verdict.Clean))
        {
            Stretch S(StretchId i) => planner.Stretches(i.Pass)[i.Index];
            string D(Stretch st) => F($"{st.Id} {st.From:F1}..{st.To:F1} low {st.Low.Cause} {st.Low.CanLand} {st.Low.WhyNot?.Have:F1} high {st.High.Cause} {st.High.CanLand} {st.High.WhyNot?.Have:F1}");
            Console.WriteLine(F($"TURN {t.Way} from {D(S(t.From))} | {t.LandWay} to {D(S(t.To))} | leaves {t.Answer.LeavesAt:F1} len {t.Answer.Length:F0} ends ({t.Answer.Path![^1].Easting:F1},{t.Answer.Path[^1].Northing:F1}) s {planner.Locate(new Vec2(t.Answer.Path[^1].Easting, t.Answer.Path[^1].Northing), t.To.Pass, t.LandWay).S:F1} | {t.Verdict}"));
        }
    }

    /// <summary>Each walk, each move by hand and each turn, one a line, for the figures and for looking at the
    /// reasons field by field.</summary>
    private static void Write(List<Walked> all, string dir)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllLines(Path.Combine(dir, "walks.tsv"), all.Select(w => F($"{w.Id}\t{w.Result.Turns.Count}\t{w.Result.HandMoves.Count}\t{w.ToPockets}\t{w.Pockets}\t{w.Ground:F1}\t{w.Result.Metres:F1}\t{w.Result.MetresBeforeHand:F1}\t{w.Result.Unworked.Count}\t{w.Ms:F0}\t{w.Result.End}"))
            .Prepend("case\tturns\tby hand\tby hand onto a stretch no turn may land on\tsuch stretches\tground m\tdriven m\tdriven before a hand move m\tstretches left\tms\tend"));
        File.WriteAllLines(Path.Combine(dir, "hand.tsv"), all.SelectMany(w => w.Result.HandMoves.Select(h => $"{w.Id}\t{h.From}\t{h.To}\t{h.Why}")).Prepend("case\tfrom\tto\twhy"));
        File.WriteAllLines(Path.Combine(dir, "turns.tsv"), all.SelectMany(w => w.Result.Turns.Select(t => F($"{w.Id}\t{t.From}\t{t.To}\t{t.Answer.Length:F1}\t{t.Verdict.Clean}\t{t.Verdict.Length:F1}\t{t.Verdict.TimesPlain:F2}"))).Prepend("case\tfrom\tto\tlength m\tkeeps every rule\tjudged length m\ttimes the plain turn"));
        foreach (var w in all.Where(w => w.Result.Faults.Count > 0 || w.Result.Turns.Any(t => !t.Verdict.Clean)))
            File.AppendAllLines(Path.Combine(dir, "faults.txt"), w.Result.Faults.Select(f => w.Id + ": " + f).Concat(w.Result.Turns.Where(t => !t.Verdict.Clean).Select(t => F($"{w.Id}: {t.From} -> {t.To}: {t.Verdict}"))));
    }

    private static void Report(List<Walked> all, int atLeast)
    {
        int turns = all.Sum(w => w.Result.Turns.Count), hand = all.Sum(w => w.Result.HandMoves.Count);
        double ground = all.Sum(w => w.Ground), driven = all.Sum(w => w.Result.Metres), before = all.Sum(w => w.Result.MetresBeforeHand);
        Console.WriteLine(F($"{all.Count} fields walked: {turns} turns, {hand} moves by hand ({all.Count(w => w.Result.HandMoves.Count == 0)} fields with none)"));
        // A stretch with the landing room at neither end has no turn onto it by rule: the operator's, by hand.
        int pockets = all.Sum(w => w.Pockets), toPockets = all.Sum(w => w.ToPockets);
        Console.WriteLine(F($"  {toPockets} of the moves by hand are onto a stretch no turn may land on (under the landing room at both ends: {pockets} such stretches)"));
        foreach (var g in all.GroupBy(w => w.Id[0] == '#' ? "from issues" : w.Id[0] is 'G' or 'I' && char.IsDigit(w.Id[1]) ? (w.Id[0] == 'G' ? "generated" : "generated, obstacles") : "farm").OrderBy(g => g.Key))
            Console.WriteLine(F($"  {g.Key,-20} {g.Count(),3} fields: {g.Sum(w => w.Result.Turns.Count),5} turns, {g.Sum(w => w.Result.HandMoves.Count),4} by hand ({g.Sum(w => w.ToPockets)} onto such stretches), {g.Count(w => w.Result.HandMoves.Count == 0)} fields with none"));
        Console.WriteLine(F($"  pass driven: {100 * driven / ground:F1} % of what the tables hold; before the first move by hand {100 * before / ground:F1} %"));
        foreach (var g in all.GroupBy(w => w.Id.Split('|')[^1]).OrderBy(g => g.Key))
            Console.WriteLine(F($"  {g.Key,-7} {g.Count(),3} fields: {g.Sum(w => w.Result.Turns.Count),5} turns, {g.Sum(w => w.Result.HandMoves.Count),4} by hand, driven {100 * g.Sum(w => w.Result.Metres) / g.Sum(w => w.Ground):F1} %, before a hand move {100 * g.Sum(w => w.Result.MetresBeforeHand) / g.Sum(w => w.Ground):F1} %, stretches left {g.Sum(w => w.Result.Unworked.Count)}"));
        foreach (var g in all.SelectMany(w => w.Result.HandMoves.Select(h => (Mode: w.Id.Split('|')[^1], Why: System.Text.RegularExpressions.Regex.Replace(h.Why, @"( stretch)? ?-?\d+(\.\d+)?", " #")))).GroupBy(h => h).OrderByDescending(g => g.Count()).Take(14))
            Console.WriteLine(F($"  by hand {g.Count(),4} {g.Key.Mode,-7}: {g.Key.Why}"));
        var lengths = all.SelectMany(w => w.Result.Turns).Select(t => t.Answer.Length).OrderBy(x => x).ToList();
        if (lengths.Count > 0) Console.WriteLine(F($"  turns: half under {lengths[lengths.Count / 2]:F0} m, 99 % under {lengths[lengths.Count * 99 / 100]:F0} m, the longest {lengths[^1]:F0} m"));
        Console.WriteLine(F($"  a field takes {all.Average(w => w.Ms) / 1000:F1} s to walk at the mean, {all.Max(w => w.Ms) / 1000:F1} s at the most (all cores busy)"));
        foreach (var g in all.GroupBy(w => System.Text.RegularExpressions.Regex.Replace(w.Result.End, @"-?\d+(\.\d+)?", "#")).OrderByDescending(g => g.Count()))
            Console.WriteLine(F($"  ended {g.Count(),3}: {g.Key}; stretches left {g.Sum(w => w.Result.Unworked.Count)}"));
        if (Environment.GetEnvironmentVariable("WALK_OUT") is { Length: > 0 } dir) Write(all, dir);
        var faults = all.SelectMany(w => w.Result.Faults.Select(f => w.Id + ": " + f)).ToList();
        var breaches = all.SelectMany(w => w.Result.Turns.Where(t => !t.Verdict.Clean).Select(t => F($"{w.Id}: {t.From} -> {t.To}: {t.Verdict}"))).ToList();
        foreach (var f in faults.Take(10)) Console.WriteLine("  FAULT " + f);
        foreach (var b in breaches.Take(10)) Console.WriteLine("  BREAKS " + b);
        Assert.That(all.Count, Is.GreaterThanOrEqualTo(atLeast));
        Assert.That(breaches, Is.Empty);
        Assert.That(faults, Is.Empty);
    }
}
