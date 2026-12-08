// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>
/// What the state machine is given of the search planner (Plans/UTURN_PLANNER_BUILD_PLAN.md, 2.3), by
/// the GPS cycle's link to it: the planner made for this fix's field and track, where the tractor is
/// on its stretch, the stretches worked, and the one question put to the planner.
/// </summary>
internal interface IPlannerView
{
    ITurnPlanner? Planner { get; }
    /// <summary>There is a field and a track to plan in: a planner is made, being made, or could not be.</summary>
    bool HasInputs { get; }
    /// <summary>Why no planner could be made for the inputs; null when one was, or is being made.</summary>
    string? Failure { get; }
    Place? Here { get; }
    IReadOnlySet<StretchId> Worked { get; }
    bool IsWorked(StretchId id);
    void TurnDriven(StretchId from, Along way, NextStretch landedOn);
    PlannerQuestion Ask(TurnRequest request);
    PlannerQuestion AskManual(ManualTurnRequest request);
    PlannerQuestion<FirstSide> AskFirstSide(StretchId on, Along way, TurnMode mode);
    void CallOff();
}

/// <summary>
/// The automatic U-turn with the search planner (Plans/UTURN_PLANNER_BUILD_PLAN.md, 2.3b). The state
/// machine keeps what is about the person: the trigger and the alarm, the arrow, the hand-back, a turn
/// missed; the turn itself comes from the planner, in every mode by the same questions: where this
/// stretch ends (the link's place), which stretch comes next (<see cref="ITurnPlanner.Next"/>, with the
/// stretches worked and the side the work goes), and a turn onto each candidate in order, searched
/// on the planner's worker; the first found is the turn. With none, the operator is told why, once.
/// <para><b>Thread.</b> The GPS cycle's worker, as the rest of the state machine.</para>
/// </summary>
public sealed partial class YouTurnStateMachine
{
    /// <summary>The end being planned: the stretch and the way it is driven, the planner asked, the
    /// candidates and the one being asked about.</summary>
    private sealed class PlannedEnd(ITurnPlanner planner, StretchId from, Along way)
    {
        public ITurnPlanner Planner { get; } = planner;
        public StretchId From { get; } = from;
        public Along Way { get; } = way;
        public IReadOnlyList<NextStretch>? Candidates;
        public int Index;
        public PlannerQuestion? Question;
        public PlannerQuestion<FirstSide>? Side;
        public TurnRefusal? FirstRefusal;
        /// <summary>The shortest of the turns refused only for Max Turn Length, if any was.</summary>
        public TurnRefusal? TooLong;
        /// <summary>What the operator is told when no candidate has a turn: a turn refused only for Max Turn Length
        /// is said as that, the shortest one, so the operator raises the setting or drives there; else the reason for
        /// the nearest candidate.</summary>
        public TurnRefusal? Why => TooLong ?? FirstRefusal;
        /// <summary>A turn was taken, or the operator told there is none: nothing more is asked at this end.</summary>
        public bool Settled;
        public bool Accepted;
        public double LeavesAt;
        public NextStretch Onto;
    }

    private PlannedEnd? _plannedEnd;
    // The stretch end the tractor was last found past (in a gap, or past the pass's last stretch), and the way: looked at once.
    private (StretchId Behind, Along Way)? _pastSeen;
    // The pass with no stretch the tractor was last found on, and the way: told once.
    private (int Pass, Along Way)? _noStretchSeen;
    // How far along the planner turn's path the tractor has come: the index of its nearest point.
    private int _pathProgress;
    // The side the work goes (+1 to higher passes, -1 lower): the first turn's side, or the operator's arrow.
    private int _across;
    private int _plannerTurnsMade;
    // The turn planned or driven is the planner's: its completion moves onto the pass it lands on and nothing else.
    private bool _plannerTurn;

    /// <summary>The planner's turns: the side the work goes, 0 before the first turn on this track.</summary>
    internal int PlannerAcross => _across;

    private void ForgetPlanner()
    {
        CallOffManual();
        _plannedEnd?.Question?.CallOff();
        _plannedEnd?.Side?.CallOff();
        _plannedEnd = null;
        _pastSeen = null;
        _noStretchSeen = null;
        _across = 0;
        _plannerTurnsMade = 0;
        _plannerTurn = false;
    }

    /// <summary>AutoSteer is off: the operator drives. An end told with no turn is asked again when AutoSteer is
    /// engaged again, and told again if there is still none (the operator who drove round an obstacle and engaged
    /// it again heard nothing on the way to that end). A turn planned is kept.</summary>
    internal void AutoSteerOff()
    {
        if (_plannedEnd is { Settled: true, Accepted: false }) _plannedEnd = null;
        _pastSeen = null;
        _noStretchSeen = null;
    }

    /// <summary>The track's heading where the tractor is: the curve's local heading, or A to B for an AB line.</summary>
    private static double TrackHeadingAt(Models.Track.Track track, Position position) => track.Points.Count > 2
        ? LocalCurveHeading(track, position)
        : Math.Atan2(track.Points[1].Easting - track.Points[0].Easting, track.Points[1].Northing - track.Points[0].Northing);

    /// <summary>The mode the operator drives in, as the planner reads it. The skip means the same to both:
    /// the step is the rows skipped plus one, and at least 2 outside the normal mode.</summary>
    private static TurnMode PlannerMode(in TickContext ctx) => new(
        ctx.IsSkipWorkedMode ? TurnOrder.Snake : ctx.IsAlternateSkipMode ? TurnOrder.Alternate : TurnOrder.Normal,
        Math.Max(0, ctx.UTurnSkipRows));

    /// <summary>
    /// One cycle with the search planner: the turn planned from the planner, triggered and completed.
    /// The same gate as <see cref="Tick"/>: AutoSteer engaged, a track, U-turns on, a turn line.
    /// </summary>
    internal YouTurnEffects TickPlanned(in TickContext ctx, GuidanceWorkingState guidance, YouTurnWorkingState turn, IPlannerView view)
    {
        var effects = new YouTurnEffects();
        var track = ctx.SelectedTrack;
        if (track == null || track.Points.Count < 2) return effects;

        var position = ctx.CurrentPosition;
        double headingRadians = position.Heading * Math.PI / 180.0;
        double abHeading = TrackHeadingAt(track, position);
        var here = view.Here;
        // Aligned with the pass the tractor is on, as the planner has it: on a curve a pass far from the reference
        // runs another way than the curve's nearest point (G25's tip: 26 degrees on a pass 164 m out), and taken as
        // not aligned the tractor drove out of the field on AutoSteer with nothing asked or told. On a pass with no
        // stretch the track's heading: the planner has no line for a pass far outside the field.
        double passHeading = here is { Kind: not PlaceKind.NoStretch } && view.Planner is { } located
            ? located.PointOn(guidance.HowManyPathsAway, here.S, Along.WithTrack).Heading
            : abHeading;
        double headingDiff = headingRadians - passHeading;
        while (headingDiff > Math.PI) headingDiff -= 2 * Math.PI;
        while (headingDiff < -Math.PI) headingDiff += 2 * Math.PI;
        if (!turn.IsExecuting) guidance.IsHeadingSameWay = Math.Abs(headingDiff) < Math.PI / 2;
        bool aligned = Math.Abs(headingDiff) < AlignmentTolerance || Math.Abs(headingDiff) > Math.PI - AlignmentTolerance;

        turn.DistanceToHeadland = aligned && here is { Stretch: not null, Kind: PlaceKind.OnStretch or PlaceKind.BeforeStretch }
            ? here.ToEnd : double.MaxValue;
        if (ctx.HeadlandLine != null)
            turn.CurrentZone = DetermineZone(position.Easting, position.Northing, ctx.Boundary, ctx.HeadlandLine);
        turn.DistanceToTrigger = 0;

        // A manual turn asked for: nothing else is planned until it is answered.
        PollManual(in ctx, track, guidance, turn, effects, view);

        // The operator's arrow with a turn planned and not yet driven: planned again to that side.
        if (turn.NextUTurnDirectionLeftOverride.HasValue && turn.TurnPath != null && !turn.IsExecuting)
        {
            DiscardPlannedTurn(turn);
            _plannerTurn = false;
            _plannedEnd = null;
            effects.SyncTurnPathToMap = true;
            effects.SyncNextTrackToMap = true;
        }
        // A planned turn dropped from outside (the skip changed): planned again.
        if (_plannedEnd is { Accepted: true } && turn.TurnPath == null && !turn.IsExecuting)
        {
            _plannedEnd = null;
            _plannerTurn = false;
        }

        // Driven past the end being planned, on the same pass the same way, with no turn found yet: that end is
        // settled with what was found, so the operator is told (a short stretch can be passed in a fix or two,
        // before every candidate was asked). A move by hand to another pass settles nothing.
        if (_plannedEnd is { Settled: false } open && !turn.IsExecuting && turn.TurnPath == null && _manualQuestion == null
            && guidance.HowManyPathsAway == open.From.Pass && open.Way == (guidance.IsHeadingSameWay ? Along.WithTrack : Along.AgainstTrack)
            && here is { } past && (past.Kind == PlaceKind.PastLastStretch || (past.Stretch is { } other && other != open.From)))
        {
            open.Question?.CallOff();
            open.Question = null;
            open.Side?.CallOff();
            open.Side = null;
            var why = open.Why ?? new TurnRefusal(RefusalReason.TooLateToStart);
            // Already past that end, where the pass leaves the field or crosses an obstacle before the next stretch, or
            // past the last: "at the end of this pass" is behind the tractor, and what is ahead is told, as the gap rule
            // below tells it (Tapada da Casa: put on a stretch of 0.7 m, told 3 m before an obstacle, and driven onto it).
            bool pastIntoTrouble = past.Kind == PlaceKind.PastLastStretch
                || (past.Kind == PlaceKind.BeforeStretch && LeavesFieldBefore(open.Planner, open.From.Pass, open.Way, past, ctx.Boundary));
            Settle(open, effects, pastIntoTrouble ? PastTheEnd(FirstStretchOf(open.Planner, open.From).EndAhead(open.Way).Cause) : NoTurnAtThisEnd(why));
        }

        // Past where a stretch of this pass ends, the way it is driven, with no turn from that end and nothing told of
        // it: AutoSteer was engaged there (after a move by hand), and no end was asked. Past the last stretch, or in a
        // gap that the fence or an obstacle crosses before the next stretch, the operator is told now, once. A gap
        // the pass stays in the field through (only nearer the fence or an obstacle than the U-turn distance) is
        // driven on to the stretch ahead, whose end is planned. The way AutoSteer takes the tractor is enough, aligned
        // or not: engaged coming onto the pass at an angle (G33's neck, 20 to 23 degrees off), it was out of the field
        // before it was aligned. Before the pass's first stretch the tractor is driving in from the headland, and is
        // told only if the pass leaves the field before that stretch (G33's neck: engaged on a pass whose first stretch
        // is beyond the neck).
        if (!turn.IsExecuting && _manualQuestion == null && view.Planner is { } planned
            && here is { Kind: PlaceKind.BeforeStretch or PlaceKind.PastLastStretch } gap)
        {
            var way = guidance.IsHeadingSameWay ? Along.WithTrack : Along.AgainstTrack;
            if (StretchBehind(planned, guidance.HowManyPathsAway, way, gap) is { } behind)
            {
                if (_pastSeen != (behind.Id, way))
                {
                    _pastSeen = (behind.Id, way);
                    bool settled = _plannedEnd is { Settled: true } told && ReferenceEquals(told.Planner, planned)
                        && told.From == behind.Id && told.Way == way;
                    if (!settled && (gap.Kind == PlaceKind.PastLastStretch
                            || LeavesFieldBefore(planned, guidance.HowManyPathsAway, way, gap, ctx.Boundary)))
                        TellNoTurn(effects, PastTheEnd(behind.EndAhead(way).Cause));
                }
            }
            else if (gap is { Kind: PlaceKind.BeforeStretch, Stretch: { } first } && _pastSeen != (first, way))
            {
                _pastSeen = (first, way);
                if (LeavesFieldBefore(planned, guidance.HowManyPathsAway, way, gap, ctx.Boundary))
                    TellNoTurn(effects, LeavesAhead(FirstStretchOf(planned, first).EndAhead(way == Along.WithTrack ? Along.AgainstTrack : Along.WithTrack).Cause));
            }
        }
        else if (here is { Kind: PlaceKind.OnStretch }) _pastSeen = null;

        // On AutoSteer on a pass with no stretch at all (only in the headland, or outside the field): there is no end
        // to turn at. Quinta Torta: engaged at the bend, the guidance took such a pass and drove out of the field with
        // nothing said. Told once for the pass and the way.
        if (!turn.IsExecuting && _manualQuestion == null && view.Planner != null && here is { Kind: PlaceKind.NoStretch })
        {
            var way = guidance.IsHeadingSameWay ? Along.WithTrack : Along.AgainstTrack;
            if (_noStretchSeen != (guidance.HowManyPathsAway, way))
            {
                _noStretchSeen = (guidance.HowManyPathsAway, way);
                TellNoTurn(effects, OperatorText.Say("No U-turn: this pass is not in the field - take over manually."));
            }
        }
        else if (here is { Kind: not PlaceKind.NoStretch }) _noStretchSeen = null;

        if (!turn.IsExecuting && turn.TurnPath == null && _manualQuestion == null && aligned && view.Planner is { } planner
            && here is { Stretch: { } on, Kind: PlaceKind.OnStretch or PlaceKind.BeforeStretch })
            PlanFromPlanner(in ctx, track, abHeading, headingRadians, guidance, turn, effects, view, planner, on);

        if (turn.TurnPath is { Count: > 2 } path && !turn.IsTriggered && !turn.IsExecuting)
            TriggerPlanned(track, position, headingRadians, path, here, turn, effects);

        var driving = _plannedEnd is { Accepted: true } ? _plannedEnd : null;
        int made = _plannerTurnsMade;
        if (_plannerTurn) CheckPlannedCompletion(in ctx, guidance, turn, effects);
        else CheckCompletion(in ctx, guidance, turn, effects);
        // Driven to its end: the stretch left and the one landed on, as far as the turn took them.
        if (_plannerTurnsMade != made && driving != null) view.TurnDriven(driving.From, driving.Way, driving.Onto);
        return effects;
    }

    private void PlanFromPlanner(in TickContext ctx, Models.Track.Track track, double abHeading, double headingRadians,
        GuidanceWorkingState guidance, YouTurnWorkingState turn, YouTurnEffects effects, IPlannerView view,
        ITurnPlanner planner, StretchId on)
    {
        var way = guidance.IsHeadingSameWay ? Along.WithTrack : Along.AgainstTrack;
        if (_plannedEnd is not { } end || !ReferenceEquals(end.Planner, planner) || end.From != on || end.Way != way)
        {
            _plannedEnd?.Question?.CallOff();
            _plannedEnd?.Side?.CallOff();
            _plannedEnd = end = new PlannedEnd(planner, on, way);
        }
        if (end.Settled) return;

        if (end.Question == null)
        {
            if (end.Candidates == null)
            {
                var mode = PlannerMode(in ctx);
                // The operator's arrow: the work goes to that side from now on.
                if (turn.NextUTurnDirectionLeftOverride is { } left)
                {
                    turn.NextUTurnDirectionLeftOverride = null;
                    turn.HeldDirectionLeft = left;
                    // Left of the way driven is the lower passes driving with the track, the higher against it.
                    _across = left == (way == Along.WithTrack) ? -1 : 1;
                    end.Side?.CallOff();
                    end.Side = null;
                }
                // The first turn's side, once a track: measured on the planner's worker (it walks the work area).
                if (_across == 0)
                {
                    end.Side ??= view.AskFirstSide(on, way, mode);
                    if (!end.Side.IsDone) return;
                    var side = end.Side;
                    end.Side = null;
                    if (side.IsDropped) return; // asked again next fix, of the planner there is then
                    _across = side.Answer!.Across;
                    if (_across == 0)
                    {
                        Settle(end, effects, OperatorText.Say("No U-turn: there is no ground to work on either side of this pass - take over manually."));
                        return;
                    }
                }
                if (_across == 0)
                {
                    Settle(end, effects, OperatorText.Say("No U-turn: there is no ground to work on either side of this pass - take over manually."));
                    return;
                }
                view.IsWorked(on);
                var worked = new HashSet<StretchId>(view.Worked) { on };
                var next = planner.Next(on, way, mode, new DriveState(worked, _across, _plannerTurnsMade));
                if (next.Candidates.Count == 0)
                {
                    Settle(end, effects, next.End == OrderEnd.FieldDone
                        ? OperatorText.Say("End of field reached")
                        : OperatorText.Say("No U-turn: the next pass in this mode is not in the field - take over manually at the end of this pass."));
                    return;
                }
                end.Candidates = next.Candidates;
            }
            var asked = end.Candidates[end.Index];
            var pose = new Vec3(ctx.CurrentPosition.Easting, ctx.CurrentPosition.Northing, headingRadians);
            end.Question = view.Ask(new TurnRequest(pose, on, way, asked.Stretch, asked.Way));
        }

        var question = end.Question;
        if (!question.IsDone) return;
        end.Question = null;
        if (question.Answer is { Path: { Count: > 2 } path } answer)
        {
            var onto = end.Candidates![end.Index];
            AcceptPlanned(track, abHeading, guidance, turn, effects, end, onto, answer, path);
            return;
        }
        if (question.IsDropped) return; // asked again next fix, of the planner there is then
        end.FirstRefusal ??= question.Answer?.Refusal;
        if (question.Answer?.Refusal is { Reason: RefusalReason.LongerThanMaxTurnLength } tooLong
            && (end.TooLong == null || tooLong.Needed < end.TooLong.Needed))
            end.TooLong = tooLong;
        _logger.LogDebug("[YouTurn] Planner: no turn from {From} onto {To}: {Why}", on, end.Candidates![end.Index].Stretch,
            question.Answer?.Refusal?.Sentence());
        if (++end.Index >= end.Candidates.Count)
            Settle(end, effects, NoTurnAtThisEnd(end.Why));
    }

    /// <summary>No turn at the end of this pass, and why.</summary>
    private static OperatorText NoTurnAtThisEnd(TurnRefusal? why) =>
        OperatorText.Say("No U-turn:").Then(why?.Text() ?? OperatorText.Say("No turn was found."))
            .ThenSay("Take over manually at the end of this pass.");

    /// <summary>The tractor past the end of a stretch, and what ends it.</summary>
    private static OperatorText PastTheEnd(EndCause cause) => cause switch
    {
        EndCause.Obstacle => OperatorText.Say("No U-turn: the tractor is past the end of this pass, at an obstacle - take over manually."),
        EndCause.LineEnd => OperatorText.Say("No U-turn: the tractor is past the end of this pass, at the end of the track - take over manually."),
        _ => OperatorText.Say("No U-turn: the tractor is past the end of this pass, at the boundary - take over manually."),
    };

    /// <summary>The tractor before a pass's first stretch, the pass leaving the field (or crossing an obstacle) before it.</summary>
    private static OperatorText LeavesAhead(EndCause cause) => cause == EndCause.Obstacle
        ? OperatorText.Say("No U-turn: this pass crosses an obstacle ahead of the tractor - take over manually.")
        : OperatorText.Say("No U-turn: this pass leaves the field ahead of the tractor - take over manually.");

    private static Stretch FirstStretchOf(ITurnPlanner planner, StretchId id) => planner.Stretches(id.Pass).First(s => s.Id == id);

    /// <summary>The stretch of <paramref name="pass"/> behind the tractor driving <paramref name="way"/> where it is
    /// in a gap (the one before the stretch ahead) or past the last; none before the first stretch (driving in from
    /// the headland) or on a pass with none.</summary>
    private static Stretch? StretchBehind(ITurnPlanner planner, int pass, Along way, Place here)
    {
        var all = planner.Stretches(pass);
        if (all.Count == 0) return null;
        if (here.Kind == PlaceKind.PastLastStretch) return way == Along.WithTrack ? all[^1] : all[0];
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].Id != here.Stretch) continue;
            int j = way == Along.WithTrack ? i - 1 : i + 1;
            return j >= 0 && j < all.Count ? all[j] : null;
        }
        return null;
    }

    /// <summary>Driving <paramref name="way"/> on <paramref name="pass"/> from where the tractor is in a gap to the
    /// stretch ahead, the pass leaves the field or crosses an obstacle (not a drive-through one): looked at every
    /// metre, once for a gap. Not when the tractor is out of the field there: it is driving in (a job started in a
    /// notch of the fence, J5).</summary>
    private static bool LeavesFieldBefore(ITurnPlanner planner, int pass, Along way, Place here, Boundary? boundary)
    {
        if (boundary?.OuterBoundary is not { } outer) return false;
        Stretch? ahead = null;
        foreach (var s in planner.Stretches(pass)) if (s.Id == here.Stretch) ahead = s;
        if (ahead == null) return false;
        double from = here.S, to = ahead.Entry(way);
        int steps = (int)Math.Ceiling(Math.Abs(to - from));
        for (int i = 0; i <= steps; i++)
        {
            var p = planner.PointOn(pass, from + Math.Sign(to - from) * Math.Min(i, Math.Abs(to - from)), way);
            bool outside = !outer.IsPointInside(p.Easting, p.Northing);
            foreach (var inner in boundary.InnerBoundaries)
                outside |= !inner.IsDriveThrough && inner.IsPointInside(p.Easting, p.Northing);
            if (outside) return i > 0;
        }
        return false;
    }

    /// <summary>No turn at this end: the operator is told why, with the sound, once for each end. An end
    /// is settled once (a stretch and the way it is driven), so after a move by hand the next end without a
    /// turn is told too, where the present method's sound waits for a turn to be built.</summary>
    private void Settle(PlannedEnd end, YouTurnEffects effects, OperatorText why)
    {
        end.Settled = true;
        TellNoTurn(effects, why);
    }

    /// <summary>The operator told there is no turn, with the sound.</summary>
    private void TellNoTurn(YouTurnEffects effects, OperatorText why)
    {
        _logger.LogDebug("[YouTurn] Planner: {Why}", why);
        effects.StatusMessage = why.Wire;
        _creationFailSounded = true;
        effects.TurnCreationFailedSound = true;
        effects.TellOperator = true;
    }

    private void AcceptPlanned(Models.Track.Track track, double abHeading, GuidanceWorkingState guidance, YouTurnWorkingState turn,
        YouTurnEffects effects, PlannedEnd end, NextStretch onto, TurnAnswer answer, IReadOnlyList<Vec3> path)
    {
        end.Settled = end.Accepted = true;
        end.LeavesAt = answer.LeavesAt;
        end.Onto = onto;
        // The side, the next track drawn and the pass the turn completes onto, as every planned turn.
        AimTurnAt(track, abHeading, guidance, turn, effects, onto.Stretch.Pass, "Planner");
        turn.TurnPath = WithLeadOut(end.Planner, path, onto, answer.LandsAt);
        turn.ArcStart = path[0];
        turn.YouTurnCounter = 0;
        _plannerTurn = true;
        _pathProgress = 0;
        _creationFailSounded = false;
        _approachAlarmed = false;
        effects.SyncTurnPathToMap = true;
        effects.StatusMessage ??= $"YouTurn path created ({path.Count} points)";
        _logger.LogDebug("[YouTurn] Planner: pass {From} to {To} ({Way}), {Length:F0} m, leaving at {Leaves:F1} m",
            end.From, onto.Stretch, onto.Way, answer.Length, answer.LeavesAt);
    }

    /// <summary>How far ahead of the last nearest point the next is looked for, in path points (a planner
    /// path has a point every half metre or so: some 20 m, where a fix moves the tractor under 2 m).</summary>
    private const int ProgressWindow = 40;

    /// <summary>
    /// A planner turn completes when less than the pure-pursuit look-ahead (4 m, as
    /// <see cref="CheckCompletion"/>) is left of its path, measured from the tractor's progress along it:
    /// the nearest point is looked for only a little ahead of the last one. A U-turn's lead-out runs back
    /// beside the pass it left, a pass width from the turn's start; the nearest point of the whole path,
    /// which the present method's completion takes (its paths may be taken up part-way), would be on the
    /// lead-out within the turn's first metres, and the turn would complete there.
    /// </summary>
    private void CheckPlannedCompletion(in TickContext ctx, GuidanceWorkingState guidance, YouTurnWorkingState turn, YouTurnEffects effects)
    {
        if (!turn.IsExecuting || turn.TurnPath is not { Count: > 2 } path) return;
        var at = ctx.CurrentPosition;
        int last = Math.Min(path.Count - 1, _pathProgress + ProgressWindow), best = _pathProgress;
        double bestD = double.MaxValue;
        for (int i = _pathProgress; i <= last; i++)
        {
            double dx = path[i].Easting - at.Easting, dy = path[i].Northing - at.Northing, d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        _pathProgress = best;
        double remaining = 0;
        for (int i = best; i < path.Count - 1; i++)
        {
            double dx = path[i + 1].Easting - path[i].Easting, dy = path[i + 1].Northing - path[i].Northing;
            remaining += Math.Sqrt(dx * dx + dy * dy);
        }
        if (remaining < PlannedCompletionArc)
        {
            _logger.LogDebug("[YouTurn] Planner turn completed, {Arc:F1}m of its path left", remaining);
            CompleteTurn(in ctx, guidance, turn, effects);
        }
    }

    private const double PlannedCompletionArc = 4.0;

    /// <summary>How far a planner turn's path goes on along the pass it lands on, metres.</summary>
    internal const double LeadOut = 10.0;

    /// <summary>
    /// The planner's path with <see cref="LeadOut"/> metres along the pass it lands on, never past the
    /// stretch's far end. The planner's path ends where it joins the pass; the follower cuts its last
    /// bend, and the turn completes within a few metres of its end, so without the lead-out the tractor
    /// could still be turning when the turn completes, and the way it drives its new pass is read from
    /// its heading on the next fix (<c>GuidanceStep</c>). The present method's paths end with such a leg.
    /// </summary>
    private static List<Vec3> WithLeadOut(ITurnPlanner planner, IReadOnlyList<Vec3> path, NextStretch onto, double landsAt)
    {
        var all = new List<Vec3>(path.Count + (int)LeadOut + 1);
        all.AddRange(path);
        var stretches = planner.Stretches(onto.Stretch.Pass);
        if (onto.Stretch.Index < 0 || onto.Stretch.Index >= stretches.Count) return all;
        int sign = (int)onto.Way;
        double room = Math.Max(0, (stretches[onto.Stretch.Index].Exit(onto.Way) - landsAt) * sign);
        double length = Math.Min(LeadOut, room);
        for (double d = 1; d <= length; d += 1)
            all.Add(planner.PointOn(onto.Stretch.Pass, landsAt + sign * d, onto.Way));
        return all;
    }

    private void TriggerPlanned(Models.Track.Track track, Position position, double headingRadians, List<Vec3> path,
        Place? here, YouTurnWorkingState turn, YouTurnEffects effects)
    {
        var start = path[0];
        double toStart = Math.Sqrt((position.Easting - start.Easting) * (position.Easting - start.Easting)
            + (position.Northing - start.Northing) * (position.Northing - start.Northing));
        // Along the pass where the planner can say it, as the operator drives it.
        turn.DistanceToTrigger = here != null && _plannedEnd is { Accepted: true } end
            ? Math.Abs(end.LeavesAt - here.S)
            : toStart;
        if (toStart <= 20.0 && !_approachAlarmed)
        {
            _approachAlarmed = true;
            effects.ApproachAlarmSound = true;
        }
        if (IsOnPath(path, position, headingRadians))
        {
            turn.IsTriggered = true;
            turn.IsExecuting = true;
            _missedSounded = false;
            ForgetDirectionChoice(turn);
            effects.StatusMessage = "YouTurn triggered!";
            _logger.LogDebug("[YouTurn] Planner turn triggered, {Dist:F1}m from its start", toStart);
        }
        else if (IsPastStart(path, position) && IsHeadingAlong(path, headingRadians) && toStart > OnPathLateralMeters)
        {
            // Past where the turn leaves the pass without joining it: planned again from here, and the
            // planner says whether there is still room.
            _logger.LogDebug("[YouTurn] Planner turn passed without joining it, {Dist:F1}m from its start - planned again", toStart);
            DiscardPlannedTurn(turn);
            _plannerTurn = false;
            _plannedEnd = null;
            effects.SyncTurnPathToMap = true;
            effects.SyncNextTrackToMap = true;
        }
    }

    // ── The manual turn (2.3c) ────────────────────────────────────────────────────────────────────

    // A manual turn asked of the planner and not yet answered: the button pressed, the pass and the way it was
    // asked from, the side it goes, and how many times it has been asked.
    private PlannerQuestion? _manualQuestion;
    private bool _manualLeft;
    private int _manualPass, _manualAcross, _manualAsks;
    private Along _manualWay;

    /// <summary>A manual turn has been asked of the planner and its answer has not come.</summary>
    internal bool ManualAsked => _manualQuestion != null;

    /// <summary>How many times a manual turn is asked again when its answer comes too late to drive, or is dropped.</summary>
    private const int ManualAsksMost = 3;

    /// <summary>
    /// The manual U-turn button with the search planner switched on (Plans/UTURN_PLANNER_BUILD_PLAN.md, 2.3c): a turn
    /// from where the tractor is, to the side pressed, onto the pass the skip says, asked of the planner on its worker
    /// (<see cref="ITurnPlanner.ManualTurn"/>), and driven as soon as it is answered. Every way out but a turn asked
    /// or started tells the operator why, as <see cref="TriggerManual"/> does. With no field or no track to plan in,
    /// the present manual turn, which needs neither.
    /// </summary>
    internal YouTurnEffects TriggerManualPlanned(bool turnLeft, bool isAutoSteerEngaged, in TickContext ctx,
        GuidanceWorkingState guidance, YouTurnWorkingState turn, IPlannerView view)
    {
        if (!view.HasInputs) return TriggerManual(turnLeft, isAutoSteerEngaged, in ctx, guidance, turn);

        var effects = new YouTurnEffects { TellOperator = true };
        if (!isAutoSteerEngaged || ctx.SelectedTrack == null)
        {
            effects.StatusMessage = OperatorText.Say("Enable autosteer first").Wire;
            return effects;
        }
        if (turn.IsExecuting)
        {
            effects.StatusMessage = OperatorText.Say("U-turn already in progress").Wire;
            return effects;
        }
        var track = ctx.SelectedTrack;
        if (track.Points.Count < 2)
        {
            effects.StatusMessage = OperatorText.Say("Invalid track").Wire;
            return effects;
        }

        // An automatic turn planned and not yet driven gives way to the button, as in the present method.
        if (turn.TurnPath != null || turn.NextTrack != null)
        {
            effects.SyncTurnPathToMap = true;
            effects.SyncNextTrackToMap = true;
        }
        DiscardPlannedTurn(turn);
        _plannedEnd?.Question?.CallOff();
        _plannedEnd?.Side?.CallOff();
        _plannedEnd = null;
        _plannerTurn = false;
        CallOffManual();

        var position = ctx.CurrentPosition;
        double headingDiff = position.Heading * Math.PI / 180.0 - TrackHeadingAt(track, position);
        while (headingDiff > Math.PI) headingDiff -= 2 * Math.PI;
        while (headingDiff < -Math.PI) headingDiff += 2 * Math.PI;
        guidance.IsHeadingSameWay = Math.Abs(headingDiff) < Math.PI / 2;

        _manualLeft = turnLeft;
        _manualPass = guidance.HowManyPathsAway;
        _manualWay = guidance.IsHeadingSameWay ? Along.WithTrack : Along.AgainstTrack;
        // Left of the way driven is the lower passes driving with the track, the higher against it.
        _manualAcross = turnLeft == (_manualWay == Along.WithTrack) ? -1 : 1;
        _manualAsks = 0;
        _logger.LogDebug("[ManualYouTurn] Asked of the planner: {Dir} from pass {Pass} ({Way})",
            turnLeft ? "left" : "right", _manualPass, _manualWay);
        AskManual(in ctx, view);
        effects.TellOperator = false;
        // The planner may have answered already (it answers on the asker's thread in the tests).
        PollManual(in ctx, track, guidance, turn, effects, view);
        return effects;
    }

    private void AskManual(in TickContext ctx, IPlannerView view)
    {
        _manualAsks++;
        var p = ctx.CurrentPosition;
        var pose = new Vec3(p.Easting, p.Northing, p.Heading * Math.PI / 180.0);
        _manualQuestion = view.AskManual(new ManualTurnRequest(pose, _manualPass, _manualWay, _manualAcross, Math.Max(0, ctx.UTurnSkipRows) + 1));
    }

    /// <summary>The manual turn asked for is no longer wanted: AutoSteer off, the track gone or changed.</summary>
    internal void CallOffManual()
    {
        _manualQuestion?.CallOff();
        _manualQuestion = null;
    }

    /// <summary>
    /// Run when the automatic tick is not (the U-turn switched off, no turn line): a manual turn's answer taken, and
    /// the checks of a turn being driven.
    /// </summary>
    internal YouTurnEffects TickManualPlanned(in TickContext ctx, GuidanceWorkingState guidance, YouTurnWorkingState turn, IPlannerView view)
    {
        var effects = new YouTurnEffects();
        var track = ctx.SelectedTrack;
        if (track == null || track.Points.Count < 2) return effects;
        PollManual(in ctx, track, guidance, turn, effects, view);
        if (_plannerTurn) CheckPlannedCompletion(in ctx, guidance, turn, effects);
        else CheckCompletion(in ctx, guidance, turn, effects);
        return effects;
    }

    /// <summary>The manual turn's answer, once it has come: the turn driven, asked again, or the operator told why not.</summary>
    private void PollManual(in TickContext ctx, Models.Track.Track track, GuidanceWorkingState guidance, YouTurnWorkingState turn,
        YouTurnEffects effects, IPlannerView view)
    {
        if (_manualQuestion is not { IsDone: true } question) return;
        _manualQuestion = null;

        if (question.Answer is { Path: { Count: > 2 } path, Lands: { } lands } answer)
        {
            // The turn leaves the pass a little ahead of where the tractor was asked from. Answered after the tractor
            // passed that point it would be driven from behind: asked again from here.
            var position = ctx.CurrentPosition;
            var start = path[0];
            double ahead = (start.Easting - position.Easting) * Math.Sin(start.Heading)
                + (start.Northing - position.Northing) * Math.Cos(start.Heading);
            if (ahead < 0)
            {
                if (AskManualAgain(in ctx, view)) return;
                TellManual(effects, OperatorText.Say("No U-turn: the tractor passed where the turn would start before it was found - press again."));
                return;
            }
            StartManualPlanned(track, guidance, turn, effects, view, answer, path, new NextStretch(lands, Opposite(_manualWay)));
            return;
        }
        if (question.IsDropped)
        {
            // The field, the track or a setting changed while it was searched: asked of the planner made for them.
            if (view.Failure is { } failure)
                TellManual(effects, OperatorText.Say("No U-turn: the turns could not be planned for this field - {why}", OperatorText.Words("why", failure)));
            else if (!AskManualAgain(in ctx, view))
                TellManual(effects, OperatorText.Say("No U-turn: the field or track changed while the turn was searched - press again."));
            return;
        }
        var why = question.Answer?.Refusal;
        _logger.LogDebug("[ManualYouTurn] Planner: no turn: {Why}", why?.Sentence());
        TellManual(effects, OperatorText.Say("No U-turn:").Then(why?.Text() ?? OperatorText.Say("No turn was found.")));
    }

    private bool AskManualAgain(in TickContext ctx, IPlannerView view)
    {
        if (_manualAsks >= ManualAsksMost || !view.HasInputs) return false;
        _logger.LogDebug("[ManualYouTurn] Asked of the planner again, from where the tractor is now");
        AskManual(in ctx, view);
        return true;
    }

    private static void TellManual(YouTurnEffects effects, OperatorText why)
    {
        effects.StatusMessage = why.Wire;
        effects.TellOperator = true;
    }

    private static Along Opposite(Along way) => way == Along.WithTrack ? Along.AgainstTrack : Along.WithTrack;

    /// <summary>The planner's manual turn driven from now: aimed at the pass it lands on, as every planner turn, and
    /// started at once, as every manual turn. The work goes on to the side the operator turned.</summary>
    private void StartManualPlanned(Models.Track.Track track, GuidanceWorkingState guidance, YouTurnWorkingState turn,
        YouTurnEffects effects, IPlannerView view, TurnAnswer answer, IReadOnlyList<Vec3> path, NextStretch onto)
    {
        AimTurnAt(track, TrackHeadingAt(track, new Position { Easting = path[0].Easting, Northing = path[0].Northing }),
            guidance, turn, effects, onto.Stretch.Pass, "Manual");
        turn.TurnPath = view.Planner is { } planner ? WithLeadOut(planner, path, onto, answer.LandsAt) : path.ToList();
        turn.ArcStart = path[0];
        turn.YouTurnCounter = 0;
        turn.IsTriggered = true;
        turn.IsExecuting = true;
        _plannerTurn = true;
        _pathProgress = 0;
        _across = _manualAcross;
        _missedSounded = false;
        _creationFailSounded = false;
        _approachAlarmed = false;
        ForgetDirectionChoice(turn);
        effects.SyncTurnPathToMap = true;
        effects.SyncNextTrackToMap = true;
        effects.IsInYouTurnMapFlag = true;
        effects.StatusMessage = $"Manual {(_manualLeft ? "left" : "right")} U-turn started";
        effects.TellOperator = false;
        _logger.LogDebug("[ManualYouTurn] Planner: pass {From} to {To}, {Length:F0} m, leaving at {Leaves:F1} m",
            _manualPass, onto.Stretch, answer.Length, answer.LeavesAt);
    }
}
