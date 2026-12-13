// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>Where the pipeline walk of a field first went another way than the plain walk: the steps the two took
/// alike before it, each walk's step there, and why, when it is a difference the walks are built to have.</summary>
public sealed record WalkDivergence(int Same, WalkStep? Plain, WalkStep? Piped, string? Explained)
{
    public override string ToString() => $"same for the first {Same} steps; plain: {Plain?.ToString() ?? "(none)"}; pipeline: {Piped?.ToString() ?? "(none)"}"
        + (Explained != null ? $" [explained: {Explained}]" : " [OPEN]");
}

/// <summary>
/// The pipeline walk held against the plain walk, field by field (Plans/UTURN_PLANNER_BUILD_PLAN.md, 2.6). The two walk
/// the same field from the same start with the same operator (<see cref="PipelineWalk"/>), so they take the same steps
/// until the app does something else than its planner would. Only the first step where they part is looked at: after
/// it the two are on other passes, and the rest follows from it.
/// <para>A difference is a fault of the wiring or of the following, or the one difference the walks are built to have:
/// where the turn is asked from. The plain walk asks from exactly where it landed or was put; the app asks from where
/// the tractor is when it asks, at the end of a turn's lead-out or a metre into a stretch it was put on. A step is
/// explained when the plain walk's turn, asked again from where the app asked, is refused: the app was given another
/// answer from there. Everything else is open.</para>
/// </summary>
public static class WalkComparison
{
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    /// <summary>The first step where the two walks part, or null when they took the same steps.</summary>
    public static WalkDivergence? First(ITurnPlanner table, WalkResult plain, PipelineWalkResult piped)
    {
        int i = 0;
        while (i < plain.Steps.Count && i < piped.Steps.Count && plain.Steps[i].SameAs(piped.Steps[i])) i++;
        if (i == plain.Steps.Count && i == piped.Steps.Count) return null;
        return new WalkDivergence(i, i < plain.Steps.Count ? plain.Steps[i] : null, i < piped.Steps.Count ? piped.Steps[i] : null,
            Explain(table, plain, piped, i));
    }

    /// <summary>Why the plain walk's step <paramref name="i"/> is one the app was not to take, or null.</summary>
    private static string? Explain(ITurnPlanner table, WalkResult plain, PipelineWalkResult piped, int i)
    {
        if (i >= plain.Steps.Count || plain.Steps[i].From is not { } fromId) return null;
        var step = plain.Steps[i];
        // Both by hand from the stretch: the app gave no turn in either. The plain walk takes over at the stretch's end,
        // the app's operator where told or where AutoSteer went off, and from there another stretch, or the other end of
        // the same one, may be the nearest to go on from (G27 neck: told past the end, the app's operator went to pass
        // 19, the plain walk to 18). Where the operator goes is the walk's, not the app's.
        if (step.ByHand && i < piped.Steps.Count && piped.Steps[i] is { ByHand: true } byHand && byHand.From == step.From
            && byHand.Way == step.Way)
            return F($"both by hand from {step.From}, taken over at another place: the app's operator went to {byHand.To} {byHand.LandWay}");
        // The app on another pass. Where the tractor was put (the start, or a move by hand), the app's guidance picks the
        // pass from the tractor's distance to the nearest part of the reference line, the plain walk has none: far from a
        // wavy curve another part of it may be the nearer (G26: put on pass -69, 205.5 m out, 204 m from the curve). After
        // a turn the app is where it landed, and another pass is a difference to look at.
        if (i < piped.Steps.Count && piped.Steps[i].From is { } appFrom && appFrom.Pass != fromId.Pass)
            return i == 0 || plain.Steps[i - 1].ByHand
                ? F($"put on {fromId.ToString().Split(" stretch")[0]}, the app's guidance took {appFrom.ToString().Split(" stretch")[0]}")
                : null;
        var from = table.Stretches(fromId.Pass).FirstOrDefault(s => s.Id == fromId);
        if (from == null) return null;
        // Where the plain walk asked: where its last turn landed, or the stretch's entry.
        double start = i > 0 && !plain.Steps[i - 1].ByHand
            ? plain.Turns[plain.Steps.Take(i - 1).Count(s => !s.ByHand)].Answer.LandsAt
            : from.Entry(step.Way);
        double On(Vec3 at) => Math.Abs(table.Locate(new Vec2(at.Easting, at.Northing), fromId.Pass, step.Way).S - start);

        if (!step.ByHand && step.To is { } to)
        {
            var turn = plain.Turns[plain.Steps.Take(i).Count(s => !s.ByHand)];
            // The plain walk's turn, asked again from where the app first asked, is refused.
            if (piped.AskedFrom.TryGetValue(i, out var asked)
                && table.Turn(TurnAsk.From(table, asked, from.Id, step.Way, to, step.LandWay)) is { Path: null } again)
                return F($"asked {On(asked):F1} m on (the plain walk's turn leaves {Math.Abs(turn.Answer.LeavesAt - start):F1} m on): {again.Refusal?.Sentence()}");
            // The app asks one stretch a fix, the later ones from further on: it asked the plain walk's turn itself and
            // was refused it.
            if (piped.Refused.TryGetValue(i, out var refused) && refused.FirstOrDefault(r => r.Onto == to.ToString()) is { Onto: not null } no)
                return F($"the app asked the plain walk's turn {On(no.At):F1} m on (the plain walk's leaves {Math.Abs(turn.Answer.LeavesAt - start):F1} m on) and was refused it: {no.Why}");
        }
        // The app turned onto a stretch that the plain walk, from where it asked, was refused.
        if (i < piped.Steps.Count && piped.Steps[i] is { ByHand: false, To: { } onto } app && app.From == step.From && app.Way == step.Way
            && table.Turn(TurnAsk.From(table, table.PointOn(fromId.Pass, start, step.Way), fromId, step.Way, onto, app.LandWay)) is { Path: null } refusedPlain)
            return F($"the plain walk was refused the app's turn onto {onto} from where it asked: {refusedPlain.Refusal?.Sentence()}");
        return null;
    }
}
