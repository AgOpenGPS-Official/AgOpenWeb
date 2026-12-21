// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>One turn of a plain walk: what was asked, what came back, and the judge's verdict.</summary>
public sealed record WalkedTurn(StretchId From, Along Way, StretchId To, Along LandWay, TurnAnswer Answer, Verdict Verdict);

/// <summary>A turn the planner refused during a walk.</summary>
public sealed record WalkedRefusal(StretchId From, StretchId To, TurnRefusal Why);

/// <summary>One step of a walk from a stretch: a turn, or a move by hand (<paramref name="Why"/> says why). A walk's
/// steps in order are what is compared between two walks of a field (the plain walk and the pipeline walk, 2.6).</summary>
public sealed record WalkStep(StretchId? From, Along Way, StretchId? To, Along LandWay, bool ByHand, string Why = "")
{
    /// <summary>The same step as <paramref name="other"/>: from the same stretch the same way, to the same one, turned or by hand.</summary>
    public bool SameAs(WalkStep other) => From == other.From && Way == other.Way && To == other.To && LandWay == other.LandWay && ByHand == other.ByHand;
    public override string ToString() => $"{(ByHand ? "by hand" : "turn")} {From} {Way} -> {To} {LandWay}{(ByHand ? ": " + Why : "")}";
}

/// <summary>What a plain walk found.</summary>
public sealed class WalkResult
{
    public List<WalkedTurn> Turns { get; } = new();
    public List<WalkedRefusal> Refusals { get; } = new();
    /// <summary>The stretches driven, in order, with the metres of each that were driven.</summary>
    public List<(StretchId Stretch, double Metres)> Worked { get; } = new();
    /// <summary>Every stretch not driven, with the reason: the planner's refusal of a turn onto it,
    /// or how the walk ended when no turn onto it was ever asked for.</summary>
    public List<(StretchId Stretch, string Reason)> Unworked { get; } = new();
    /// <summary>Where the walk went on by hand, as an operator does when there is no turn: from which stretch to
    /// which, and what the planner had said.</summary>
    public List<(StretchId From, StretchId To, string Why)> HandMoves { get; } = new();
    /// <summary>The turns and the moves by hand, in the order they came.</summary>
    public List<WalkStep> Steps { get; } = new();
    /// <summary>Metres of pass driven before the first move by hand, and in all.</summary>
    public double MetresBeforeHand, Metres;
    /// <summary>What the walk itself found wrong with an answer, apart from the judge's rules.</summary>
    public List<string> Faults { get; } = new();
    public string End = "";

    public IEnumerable<Breach> Breaches => Turns.SelectMany(t => t.Verdict.Breaches);
}

/// <summary>
/// The plain walk of Plans/UTURN_PLANNER_BUILD_PLAN.md (step 1.1): a field worked from a planner's
/// answers alone. The tractor is put exactly on each path: no pipeline, no steering, no time. It
/// starts on a stretch, asks which stretch comes next, asks for a turn onto each candidate in order,
/// takes the first given, has it judged, and goes on from where it lands, until the planner has
/// nothing more or refuses every candidate. It is deterministic, so a change in its result is a
/// change in the planner.
/// <para>A field gets worked one way or another: with no turn, an operator drives to ground still
/// to work and switches AutoSteer on again. With <c>byHand</c> the walk does the same (to the
/// nearest end of the nearest stretch not yet worked) and goes on, so that what a refusal costs is
/// counted as it is: moves by hand, not ground lost.</para>
/// </summary>
public static class PlainWalk
{
    /// <param name="across">The side the work goes (+1 / -1); null asks the planner for the first turn's side.</param>
    public static WalkResult Run(ITurnPlanner planner, StretchId start, Along way, TurnMode mode, int? across = null, bool byHand = false, int maxTurns = 5000)
    {
        var res = new WalkResult();
        var judge = new TurnJudge(planner.Inputs);
        var worked = new HashSet<StretchId>();
        var refused = new Dictionary<StretchId, TurnRefusal>();

        var on = Find(planner, start);
        if (on == null) { res.End = $"{start} is not a stretch of the field"; return Finish(planner, res, worked, refused); }
        int side = across ?? planner.FirstTurnSide(start, way, mode).Across;
        if (side == 0) { res.End = "no ground on either side for the first turn"; worked.Add(start); res.Worked.Add((start, on.Length)); return Finish(planner, res, worked, refused); }

        double s = on.Entry(way);
        int preferred = side;

        // With no turn from here: to the nearest end of the nearest stretch not yet worked, as an operator would.
        bool GoByHand(string why)
        {
            if (planner.PassRange is not { } range) return false;
            var here = planner.PointOn(on.Id.Pass, on.Exit(way), way);
            Stretch? best = null; Along bestWay = way; double bestD = double.MaxValue;
            for (int k = range.Lowest; k <= range.Highest; k++)
                foreach (var q in planner.Stretches(k))
                {
                    if (worked.Contains(q.Id)) continue;
                    foreach (var w in new[] { Along.WithTrack, Along.AgainstTrack })
                    {
                        var at = planner.PointOn(k, q.Entry(w), w);
                        double d = Math.Sqrt(Math.Pow(at.Easting - here.Easting, 2) + Math.Pow(at.Northing - here.Northing, 2));
                        if (d < bestD) { bestD = d; best = q; bestWay = w; }
                    }
                }
            if (best == null) { res.End = "the field is done"; return false; }
            if (res.HandMoves.Count == 0) res.MetresBeforeHand = res.Worked.Sum(x => x.Metres);
            res.HandMoves.Add((on.Id, best.Id, why));
            res.Steps.Add(new WalkStep(on.Id, way, best.Id, bestWay, true, why));
            on = best; way = bestWay; s = on.Entry(way);
            // As the pipeline walk's operator: the work goes on to the walk's side while it has a stretch left on that
            // side of the pass put on, else to the other (G05: past the top of the field, the work goes down).
            bool Open(int a)
            {
                for (int k = on.Id.Pass + a; k >= range.Lowest && k <= range.Highest; k += a)
                    if (planner.Stretches(k).Any(q => !worked.Contains(q.Id))) return true;
                return false;
            }
            side = !Open(preferred) && Open(-preferred) ? -preferred : preferred;
            return true;
        }

        while (true)
        {
            worked.Add(on.Id);
            var next = planner.Next(on.Id, way, mode, new DriveState(worked, side, res.Turns.Count));
            if (next.Candidates.Count == 0)
            {
                res.Worked.Add((on.Id, Math.Abs(on.Exit(way) - s)));
                res.End = next.End switch
                {
                    OrderEnd.FieldDone => "the field is done",
                    OrderEnd.NoPassThatWay => "the mode's next pass is not in the field",
                    _ => "the planner gave no stretch and no reason",
                };
                if (next.End == OrderEnd.None) res.Faults.Add($"after {on.Id}: no candidate and no reason");
                if (byHand && GoByHand(res.End)) continue;
                break;
            }

            var pose = planner.PointOn(on.Id.Pass, s, way);
            NextStretch? taken = null; TurnAnswer? answer = null;
            foreach (var cand in next.Candidates)
            {
                if (worked.Contains(cand.Stretch) && mode.Order == TurnOrder.Snake) res.Faults.Add($"after {on.Id}: the snake was offered {cand.Stretch}, already worked");
                var a = planner.Turn(TurnAsk.From(planner, pose, on.Id, way, cand.Stretch, cand.Way));
                if (a.Path != null) { taken = cand; answer = a; break; }
                if (a.Refusal == null) { res.Faults.Add($"{on.Id} to {cand.Stretch}: no path and no reason"); continue; }
                res.Refusals.Add(new WalkedRefusal(on.Id, cand.Stretch, a.Refusal));
                refused[cand.Stretch] = a.Refusal;
            }
            if (taken is not { } to || answer == null)
            {
                res.Worked.Add((on.Id, Math.Abs(on.Exit(way) - s)));
                res.End = $"no turn from {on.Id}: {res.Refusals[^1].Why.Sentence()}";
                if (byHand && GoByHand(res.End)) continue;
                break;
            }

            var runs = Find(planner, to.Stretch) is { } onto ? JudgedTurn.ShortRuns(on, way, onto, to.Way) : null;
            var verdict = judge.Judge(new JudgedTurn(answer.Path!, on.Id.Pass, way, to.Stretch.Pass, to.Way, pose, runs));
            res.Turns.Add(new WalkedTurn(on.Id, way, to.Stretch, to.Way, answer, verdict));
            res.Steps.Add(new WalkStep(on.Id, way, to.Stretch, to.Way, false));
            var landed = Find(planner, to.Stretch);
            // As the drive: in the normal order the work goes on to the side the turn went (PlannedDrive.SideFollows).
            if (mode.Order == TurnOrder.Normal && to.Stretch.Pass != on.Id.Pass) side = Math.Sign(to.Stretch.Pass - on.Id.Pass);

            // What the judge cannot see: the answer against the planner's own table.
            if ((answer.LeavesAt - s) * (int)way < -0.5) res.Faults.Add($"{on.Id} to {to.Stretch}: the turn leaves the pass {Math.Abs(answer.LeavesAt - s):F1} m behind the tractor");
            if (answer.LeavesAt < on.From - 0.5 || answer.LeavesAt > on.To + 0.5) res.Faults.Add($"{on.Id} to {to.Stretch}: the turn leaves the pass outside its stretch");
            if (answer.Lands != to.Stretch) res.Faults.Add($"{on.Id} to {to.Stretch}: the answer lands on {answer.Lands}");
            if (landed == null) { res.Faults.Add($"{on.Id}: the planner offered {to.Stretch}, which is no stretch"); res.End = "the planner offered a stretch that does not exist"; break; }
            if (answer.LandsAt < landed.From - 0.5 || answer.LandsAt > landed.To + 0.5) res.Faults.Add($"{on.Id} to {to.Stretch}: the turn lands outside the stretch");
            // The judge leaves out what lies along the two passes: a path may run some metres along the pass it lands on
            // (on its stretch), and a turn may go straight on along its own pass past the stretch's end before it bends.
            double straightOn = Math.Max(0, (planner.Locate(verdict.LeadEnd, on.Id.Pass, way).S - answer.LeavesAt) * (int)way);
            if (answer.Length < verdict.Length + straightOn - 2 || answer.Length > verdict.Length + straightOn + 12) res.Faults.Add($"{on.Id} to {to.Stretch}: the answer says {answer.Length:F0} m, the path measures {verdict.Length + straightOn:F0} m");
            if (mode is { Order: TurnOrder.Normal, SkipRows: > 0 } && to.Stretch.Pass != on.Id.Pass
                && Math.Abs(to.Stretch.Pass - on.Id.Pass) % (mode.SkipRows + 1) != 0)
                res.Faults.Add($"{on.Id} to {to.Stretch}: a pass the skip leaves out");

            res.Worked.Add((on.Id, Math.Abs(answer.LeavesAt - s)));
            on = landed; way = to.Way; s = answer.LandsAt;
            if (res.Turns.Count >= maxTurns) { res.End = $"stopped after {maxTurns} turns"; res.Faults.Add(res.End); break; }
        }
        return Finish(planner, res, worked, refused);
    }

    private static Stretch? Find(ITurnPlanner planner, StretchId id) =>
        planner.Stretches(id.Pass).FirstOrDefault(q => q.Id == id);

    private static WalkResult Finish(ITurnPlanner planner, WalkResult res, HashSet<StretchId> worked, Dictionary<StretchId, TurnRefusal> refused)
    {
        res.Metres = res.Worked.Sum(x => x.Metres);
        if (res.HandMoves.Count == 0) res.MetresBeforeHand = res.Metres;
        if (planner.PassRange is not { } range) return res;
        for (int k = range.Lowest; k <= range.Highest; k++)
            foreach (var q in planner.Stretches(k))
                if (!worked.Contains(q.Id))
                    res.Unworked.Add((q.Id, refused.TryGetValue(q.Id, out var why) ? why.Sentence() : "never asked for: " + res.End));
        return res;
    }
}
