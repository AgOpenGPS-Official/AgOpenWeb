// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.YouTurn;

using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>
/// Drives the YouTurn state machine: zone tracking, distance-to-headland, turn creation
/// gating, trigger detection, reset on overshoot, and completion. Mutates
/// <see cref="YouTurnState"/> and <see cref="GuidanceState"/> directly; returns an
/// <see cref="YouTurnEffects"/> describing the side-effects the caller must apply
/// (map updates, guidance state reset, status message).
/// </summary>
public sealed class YouTurnStateMachine
{
    // Turn-creation window: only consider creating a turn when the tractor is this far
    // from the headland (raycast distance to the turn line).
    //
    // Min stays a "too late to start a smooth turn" guard. Max is large so the turn is
    // plotted as soon as the upcoming turn-line crossing is ahead — i.e. right after the
    // previous turn completes and the tractor settles onto the new pass — matching current
    // AgOpenGPS (its distance-to-turn readout tracks a turn that is plotted across the whole
    // pass, not one built only near the boundary). This is safe because the turn ENTRY is the
    // track × turn-line crossing (fixed geometry; see YouTurnCreationService "find crossing"),
    // so an early plot yields the identical path. The raycast returns double.MaxValue when no
    // crossing lies ahead, so "no turn ahead" is still naturally excluded by this upper bound.
    // 2000 m comfortably exceeds any real field pass while staying below that no-hit sentinel.
    private const double MinDistanceToCreate = 10.0;
    private const double MaxDistanceToCreate = 2000.0;

    // Alignment tolerance around the AB line direction (forward or reverse) for turn gating.
    // ~20 degrees. Wider tolerances risk creating turns while mid-turn when heading swings.
    private static readonly double AlignmentTolerance = Math.PI / 9;

    // A tractor this close to the planned path, heading along it, is on the path and the
    // turn starts (#306). The entry leg is the current pass itself, so the tractor joins it
    // wherever it is when the turn is armed; an exact rendezvous with the path's first point
    // was never needed.
    private const double OnPathLateralMeters = 1.5;

    // Completion thresholds.
    // ClosestApproachThreshold: if the tractor was this close to the end
    // point and starts moving away, the turn is complete. This is more
    // robust than a fixed radius check because it works at any speed/GPS rate.
    private const double ClosestApproachThreshold = 5.0;
    private const double CompletionMinTraveledMeters = 5.0;

    private readonly YouTurnCreationService _creation;
    // U-turn sound latches (AgOpenGPS turnTooCloseTrigger / isBoundAlarming) (#110).
    // _missedSounded: a missed turn sounds once (#570). Not re-armed by a new plan, which a
    // missed turn is followed by at once: only when a turn starts or U-turn is switched off.
    private bool _creationFailSounded, _approachAlarmed, _missedSounded;
    /// <summary>The AB line heading last logged (rad), so its debug line is written when it changes.</summary>
    private double _loggedAbHeading = double.NaN;
    private readonly YouTurnPathingService _pathing;
    private readonly PolygonIndexCache _headlandIndex = new(); // the zone test, every GPS cycle
    private readonly ILogger<YouTurnStateMachine> _logger;
    private readonly ConfigurationStore _configStore;

    // The snake's worked-pass test samples a pass across the whole field, so each pass is
    // decided once per plan and per turn, not on every cycle: a finished field plans no turn
    // and would otherwise test every pass again on each cycle. Cleared when the snake is
    // planned again, a turn completes, or the track, nudge or cultivated area changes.
    private readonly Dictionary<int, bool> _coveredPasses = new();
    private (List<int>? Plan, Models.Track.Track? Track, double Nudge, Boundary? Boundary, IReadOnlyList<Vec3>? Headland) _coveredPassesKey;

    // Which way the last turn stepped across the field (+1 to a higher pass, -1 lower) and on
    // which track (by name: a nudge or edit makes a new Track). A normal turn keeps stepping that
    // way, as AgOpenGPS does by flipping isTurnLeft after each turn, so the work goes on across
    // the field and a swapped turn (the U-turn arrow) carries on to the new side (#523).
    private int _lastStep;
    private string? _lastStepTrack;
    private int _lastStepPass; // the pass that turn landed on

    public YouTurnStateMachine(
        YouTurnCreationService creation,
        YouTurnPathingService pathing,
        ILogger<YouTurnStateMachine> logger,
        ConfigurationStore configStore)
    {
        _creation = creation;
        _pathing = pathing;
        if (Planner.SearchTurnBuilder.Enabled) _pathing.Planner = _creation._searchBuilder;
        _logger = logger;
        _configStore = configStore;
    }

    /// <summary>
    /// Per-cycle inputs for the state machine. Immutable snapshot — the state machine
    /// reads these but does not retain references beyond a single call.
    /// </summary>
    public readonly record struct TickContext(
        Position CurrentPosition,
        Models.Track.Track? SelectedTrack,
        Boundary? Boundary,
        IReadOnlyList<Vec3>? HeadlandLine,
        int UTurnSkipRows,
        bool IsSkipWorkedMode,
        double HeadlandCalculatedWidth,
        double HeadlandDistance,
        bool IsAlternateSkipMode = false, // AgOpenGPS SkipMode.Alternative (#111)
        Func<double, double, bool>? IsPointCovered = null, // the job's coverage: worked passes on the map
        // The operator's headland line, for the warning that a turn leaves its pass before it
        // ("Headland too narrow"); null with none or with it off. HeadlandLine above is the turn line.
        IReadOnlyList<Vec3>? WorkHeadlandLine = null);

    /// <summary>
    /// Run one cycle of the state machine. Precondition: autosteer engaged, track active,
    /// YouTurn enabled, headland line has ≥3 points. The caller should gate these before
    /// invoking Tick.
    /// </summary>
    public YouTurnEffects Tick(in TickContext ctx, GuidanceWorkingState guidance, YouTurnWorkingState turn)
    {
        var effects = new YouTurnEffects();
        var track = ctx.SelectedTrack;
        if (track == null || track.Points.Count < 2 || ctx.HeadlandLine == null)
            return effects;

        var currentPosition = ctx.CurrentPosition;
        double headingRadians = currentPosition.Heading * Math.PI / 180.0;
        bool isCurve = track.Points.Count > 2;

        // Local AB heading. For curves, use the heading at the nearest point;
        // for AB lines, derive from the two endpoints.
        double abHeading;
        if (isCurve)
        {
            abHeading = LocalCurveHeading(track, currentPosition);
            // SPIKE: with the search planner the line's heading is the heading of the pass driven, where the tractor is.
            if (_creation._searchBuilder.Observe(track, ctx.Boundary, guidance, _configStore)
                && _creation._searchBuilder.PassHeading(track, currentPosition, guidance.HowManyPathsAway) is { } passHeading)
                abHeading = passHeading;
        }
        else
        {
            var trackPointA = track.Points[0];
            var trackPointB = track.Points[1];
            double abDx = trackPointB.Easting - trackPointA.Easting;
            double abDy = trackPointB.Northing - trackPointA.Northing;
            abHeading = Math.Atan2(abDx, abDy);
            // Only when it changes: written every 30th count, it was 1273 of the 2000 lines a bug
            // report keeps (a simulator report), so the report reached back only 21 minutes.
            if (!(Math.Abs(abHeading - _loggedAbHeading) < 1e-3))
            {
                _loggedAbHeading = abHeading;
                _logger.LogDebug("[YouTurn] AB Line: abHeading={Deg:F1}°", abHeading * 180 / Math.PI);
            }
        }

        // Is the vehicle heading the same way as the AB line (forward) or reverse?
        double headingDiff = headingRadians - abHeading;
        while (headingDiff > Math.PI) headingDiff -= 2 * Math.PI;
        while (headingDiff < -Math.PI) headingDiff += 2 * Math.PI;
        bool headingSameWay = Math.Abs(headingDiff) < Math.PI / 2;
        // Held while a turn is driven, as the pipeline holds it: the turn and the old pass's
        // line were placed for the old direction, and flipping it halfway round the arc moved
        // that line by twice the tool offset (#591). The first cycle after the turn takes the new one.
        if (!turn.IsExecuting) guidance.IsHeadingSameWay = headingSameWay;

        bool alignedForward = Math.Abs(headingDiff) < AlignmentTolerance;
        bool alignedReverse = Math.Abs(headingDiff) > (Math.PI - AlignmentTolerance);
        bool isAlignedWithABLine = alignedForward || alignedReverse;

        // The distance to the end of the pass is measured only when the tractor is aligned with
        // the track; otherwise heading swings mid-turn create spurious proximity readings.
        double travelHeading = abHeading;
        if (!headingSameWay)
        {
            travelHeading += Math.PI;
            if (travelHeading >= Math.PI * 2) travelHeading -= Math.PI * 2;
        }

        // The pass is where the tool runs, so the turn is planned from the pass line: the pivot
        // moved by the tool offset (+ = right of the direction of travel), as AgOpenGPS plans from
        // the line (ABLine.rEastAB), not the pivot. On the edge pass a side-shift mower works the
        // cultivated area while the tractor runs in the headland, outside the headland line and
        // parallel to it: measured from the pivot the line was never ahead and no turn was ever
        // planned (field job J12). Without a tool offset it is the pivot. The tractor's own zone
        // (CurrentZone) stays the pivot's.
        double toolOffset = _configStore.Tool.Offset;
        var passPoint = toolOffset == 0 ? currentPosition : new Position
        {
            Easting = currentPosition.Easting + Math.Cos(travelHeading) * toolOffset,
            Northing = currentPosition.Northing - Math.Sin(travelHeading) * toolOffset,
            Heading = currentPosition.Heading,
            Speed = currentPosition.Speed,
        };

        turn.DistanceToHeadland = isAlignedWithABLine
            ? DistanceToPassEnd(in ctx, track, guidance, passPoint, headingSameWay)
            : double.MaxValue;

        turn.CurrentZone = DetermineZone(currentPosition.Easting, currentPosition.Northing, ctx.Boundary, ctx.HeadlandLine);
        var passZone = toolOffset == 0 ? turn.CurrentZone : DetermineZone(passPoint.Easting, passPoint.Northing, ctx.Boundary, ctx.HeadlandLine);

        bool isInCultivatedArea = passZone == TractorZone.InCultivatedArea;
        bool isInHeadlandZone = turn.CurrentZone == TractorZone.InHeadland;

        // SPIKE: with the search planner there is no fixed distance inside which no turn is planned: the planner is asked
        // from wherever the tractor is, and says so when no turn can start in what is left of the pass.
        // (SPIKE_MIN_CREATE=10: today's distance, to compare.)
        double minToCreate = !Planner.SearchTurnBuilder.Enabled ? MinDistanceToCreate
            : Environment.GetEnvironmentVariable("SPIKE_MIN_CREATE") is { } mc ? double.Parse(mc, System.Globalization.CultureInfo.InvariantCulture) : 0;
        bool headlandInRange = turn.DistanceToHeadland > minToCreate &&
                               turn.DistanceToHeadland < MaxDistanceToCreate;

        if (turn.TurnPath == null && !turn.IsExecuting && turn.DistanceToHeadland < 100)
        {
            _logger.LogDebug("[YouTurn] Zone={Zone}, dist={Dist:F1}m, aligned={Aligned}, inRange={InRange}",
                turn.CurrentZone, turn.DistanceToHeadland, isAlignedWithABLine, headlandInRange);
        }

        // ── TURN CREATION ───────────────────────────────────────────────
        bool canCreateTurn = isInCultivatedArea && headlandInRange;
        if (!canCreateTurn && ctx.IsSkipWorkedMode && isInHeadlandZone && isAlignedWithABLine
            && turn.SnakeSequence != null && turn.TurnPath == null && !turn.IsExecuting
            && _pathing.LandingLength(track, abHeading, guidance.HowManyPathsAway, ctx.Boundary, ctx.HeadlandLine,
                passPoint, !headingSameWay, 0, stopAt: 1.0) == 0)
        {
            // In the headland at the far end of a field: the tractor reached the end of the
            // current pass; the snake sequence may still have more passes to work. Heading out
            // of the field, not into it: a turn that ends in the headland (the last metres of
            // its arc are not driven) leaves the tractor there on its new pass, facing the
            // field with the headland line just ahead. Taken as the end of that pass, every pass
            // had no room "at this end" and the end of the field was sounded as the turn
            // finished; the turn for the far end came a cycle later.
            canCreateTurn = _pathing.GetNextSnakePath(turn, WorkedPasses(in ctx, track, guidance, turn)).HasValue;
        }

        // Default: no armable trigger point — widget shows nothing meaningful.
        // Recomputed below when a precomputed turn path exists and execution hasn't started.
        turn.DistanceToTrigger = 0;

        // ── DIRECTION-OVERRIDE RE-ARM ───────────────────────────────────
        // If the operator pressed the swap-direction button while a turn
        // was already rendered (TurnPath != null) but execution hasn't
        // begun, drop the rendered path so the CREATE branch below
        // recomputes it with the new direction this same cycle. The
        // override flag itself is cleared by TakeDirectionSwap in the
        // Handle*Creation methods — leave it set here.
        // Mid-arc flips are unsafe and stay no-op.
        if (turn.NextUTurnDirectionLeftOverride.HasValue
            && turn.TurnPath != null
            && !turn.IsExecuting)
        {
            _logger.LogDebug("[YouTurn] Direction override set with rendered path — re-arming with {Dir}",
                turn.NextUTurnDirectionLeftOverride.Value ? "LEFT" : "RIGHT");
            DiscardPlannedTurn(turn);
            effects.SyncTurnPathToMap = true;
            effects.SyncNextTrackToMap = true;
        }

        if (!ctx.IsAlternateSkipMode) turn.AltSign = 0; // pattern restarts when re-entered

        bool waitingForPlanner = false;
        // SPIKE: the snake's order is planned before the planner is asked ahead, as the turn's creation would plan it
        // (HandleSnakeCreation): asked ahead with no order, the turn onto the order's pass was then looked for in the cycle.
        if (Planner.SearchTurnBuilder.Enabled && ctx.IsSkipWorkedMode && turn.TurnPath == null && !turn.IsExecuting && canCreateTurn && isAlignedWithABLine)
        {
            long stamp = SnakeFieldStamp(ctx.Boundary, ctx.HeadlandLine);
            if (!YouTurnPathingService.IsSnakeOnPass(turn, guidance.HowManyPathsAway)
                || !ReferenceEquals(turn.SnakeSequence, _snakePlan) || stamp != _snakePlanFieldStamp)
                PlanSnake(in ctx, track, abHeading, guidance, turn, stamp);
        }
        // SPIKE: the search planner looks for its turns off the GPS cycle. The turns this end may need are asked for
        // first; until they are there no turn is made, and the cycle asks again.
        if (Planner.SearchTurnBuilder.Enabled && turn.TurnPath == null && !turn.IsExecuting && canCreateTurn && isAlignedWithABLine
            && !_creation._searchBuilder.Warm(track, passPoint, guidance.HowManyPathsAway, headingSameWay, ctx.UTurnSkipRows,
                ctx.IsSkipWorkedMode ? Planner.SearchTurnBuilder.Order.Snake : ctx.IsAlternateSkipMode ? Planner.SearchTurnBuilder.Order.Alternate : Planner.SearchTurnBuilder.Order.Skip,
                ctx.IsSkipWorkedMode ? _pathing.GetNextSnakePath(turn, WorkedPasses(in ctx, track, guidance, turn)) : null))
        { canCreateTurn = false; waitingForPlanner = true; }

        if (turn.TurnPath == null && !turn.IsExecuting && canCreateTurn && isAlignedWithABLine)
        {
            _failedEndIdle = 0;
            if (ctx.IsSkipWorkedMode)
                HandleSnakeCreation(in ctx, track, abHeading, currentPosition, headingRadians, guidance, turn, effects);
            else if (!TriedJustNow(in ctx, track, guidance, turn, EndFieldStamp(in ctx)))
            {
                if (ctx.IsAlternateSkipMode)
                    HandleAlternateCreation(in ctx, track, abHeading, headingRadians, guidance, turn, effects);
                else
                    HandleNormalCreation(in ctx, track, abHeading, currentPosition, headingRadians, guidance, turn, effects);
                // No turn here: tried again in 1.5 s, or at once when something that can change the
                // answer does (see _failedEnd). Built again on every cycle, a turn that can't be made
                // (a tractor parked with AutoSteer on, a turn that fits nowhere) filled the 2000 lines
                // of a bug report's log in 13 s (95 builds).
                // SPIKE: the mode's pass has no turn: a turn ahead is looked for before the operator is told (SPIKE_AHEAD).
                if (turn.TurnPath == null && Planner.SearchTurnBuilder.LookAhead
                    && TurnAhead(in ctx, track, abHeading, currentPosition, headingRadians, guidance, turn, effects))
                {
                    _failedEnd = null; _creationFailSounded = false;
                }
                else if (turn.TurnPath == null)
                {
                    _failedEnd = EndKey(in ctx, track, guidance, turn, EndFieldStamp(in ctx));
                    _failedEndCycles = 0;
                }
            }
        }
        else if (turn.TurnPath != null || turn.IsExecuting
                 || (_failedEnd != null && ++_failedEndIdle >= FailedEndRetryCycles))
        {
            // A turn planned or driven, or not looking for one for 1.5 s (off the line, out of the
            // creation window): an end where none built is tried again next time. A pass that crosses
            // a headland strip has another end past it. A shorter spell keeps it: the heading or the
            // distance to the end flickering at the edge of the gate (a tractor parked with AutoSteer
            // on, a single antenna's heading) built the turn again every other cycle.
            _failedEnd = null;
            _failedEndIdle = 0;
        }
        // ── NO TURN, HEADING OUT ────────────────────────────────────────
        // In the headland on the line, heading out of the field, with no turn planned or under
        // way and nothing said yet: no turn can be made from here, since the turn is laid out from
        // before the headland. AutoSteer was switched on again in the headland after a dropped
        // turn (field job T10), or the turn was never planned. AgOpenGPS can't turn there either
        // and sounds its creation failure (FailCreate, "too close"); this drove on out of the field
        // in silence. Not after an end of field or a refused turn: the operator was told then
        // (_creationFailSounded). Heading out is judged along the pass: the straight ray finding
        // no headland line ahead settles it on an AB line, but a curved pass can bend into the
        // field past where a straight line from here runs along the headland (field job J10, a
        // recorded curve, just after a turn), so the pass itself is walked ahead for cultivated
        // ground (the landing check's walk, the other way round).
        if (turn.TurnPath == null && !turn.IsExecuting && !_creationFailSounded && !_missedSounded
            && passZone == TractorZone.InHeadland && isAlignedWithABLine && turn.DistanceToHeadland == double.MaxValue
            && _pathing.LandingLength(track, abHeading, guidance.HowManyPathsAway, ctx.Boundary, ctx.HeadlandLine,
                passPoint, !headingSameWay, 0, stopAt: 1.0) == 0)
        {
            _logger.LogDebug("[YouTurn] In the headland heading out with no turn - turn missed");
            SoundMissed(effects);
            // Also for a pass that lies in the headland strip the whole way (along a side of the
            // field), where it comes mid-pass: worded for both, and it keeps "take over manually".
            effects.StatusMessage = "No U-turn can be made this close to the boundary on this pass. Take over manually at the end of the field.";
        }

        // SPIKE: with the search planner, past the end of the stretch of pass with no turn and nothing said. The rule
        // above knows the end at the turn line only; a stretch that ends at an obstacle has no headland after it, and
        // AutoSteer switched on in its last metres drove on to the obstacle with nothing said. Not where the snake
        // order judges the end itself (in the headland, heading out: a turn or "End of field reached").
        if (Planner.SearchTurnBuilder.Enabled && turn.TurnPath == null && !turn.IsExecuting && !_creationFailSounded && !_missedSounded
            && isAlignedWithABLine && !(ctx.IsSkipWorkedMode && turn.SnakeSequence != null && isInHeadlandZone)
            && _creation._searchBuilder.PastEnd(track, passPoint, guidance.HowManyPathsAway, headingSameWay) == true)
        {
            _logger.LogDebug("[YouTurn] Past the end of the stretch of pass with no turn - turn missed");
            SoundMissed(effects);
            effects.StatusMessage = "No U-turn can be made from here: the end of this pass is behind. Take over manually.";
        }

        // ── TOO CLOSE TO PLAN ───────────────────────────────────────────
        // "Headland" in this method is the turn line (HeadlandLine: the fence moved in by the
        // U-turn distance from boundary), not the operator's headland. The screen doesn't draw
        // the turn line, so the messages to the operator say "boundary".
        // In the cultivated area on the line, heading for the headland, with no turn planned or
        // under way, and already closer to it than a turn is planned (MinDistanceToCreate): none
        // will be. AutoSteer switched on again a few metres before the headland after a dropped
        // turn (field job T10, 2026-11-14 nightly: 6 m), or the line joined that late. It drove on
        // through the headland and out of the field with nothing said; AgOpenGPS can't turn there
        // either and sounds "too close". Said once, before the headland. Not after an end of field
        // or a refused turn (the operator was told then). Only at the pass's last crossing: a pass
        // that cuts across a corner of the cultivated area and comes back into it further on (field
        // jobs W1 and J3 on Baetas, at the start) has its end there. The pass is walked ahead past
        // the crossing for cultivated ground. Not with skip
        // worked passes and the order planned: the end of the pass is judged in the headland,
        // heading out (above), with a turn or "End of field reached"; on a pass too short to plan
        // on (field job W1, the narrow end of Baetas) the missed turn was said first, where the
        // field was done.
        if (turn.TurnPath == null && !turn.IsExecuting && !_creationFailSounded && !_missedSounded
            && !(ctx.IsSkipWorkedMode && turn.SnakeSequence != null)
            && isInCultivatedArea && isAlignedWithABLine && turn.DistanceToHeadland <= minToCreate
            && !_pathing.CultivatedAhead(track, abHeading, guidance.HowManyPathsAway, ctx.Boundary, ctx.HeadlandLine,
                passPoint, headingSameWay, from: turn.DistanceToHeadland + 2))
        {
            _logger.LogDebug("[YouTurn] {Dist:F1}m from the headland with no turn planned - too close, turn missed", turn.DistanceToHeadland);
            SoundMissed(effects);
            effects.StatusMessage = "U-turn missed: too close to the boundary to turn. Take over manually.";
        }

        // ── TURN TRIGGER ────────────────────────────────────────────────
        // The planned path begins with an entry leg that IS the current pass, so the tractor
        // is on the path as soon as it is on that leg and takes the turn from wherever it
        // joins (#306). The old rule, within 2 m of the path's first point, never fired when
        // the turn was armed late and the leg already began behind the tractor; the path then
        // stayed on screen while the tractor drove into the headland with no warning.
        if (turn.TurnPath != null && turn.TurnPath.Count > 2 && !turn.IsTriggered && !turn.IsExecuting)
        {
            var turnStart = turn.TurnPath[0];
            double distToTurnStart = Math.Sqrt(
                (currentPosition.Easting - turnStart.Easting) * (currentPosition.Easting - turnStart.Easting) +
                (currentPosition.Northing - turnStart.Northing) * (currentPosition.Northing - turnStart.Northing));
            var arcStart = turn.ArcStart ?? turnStart;
            double distToArcStart = Math.Sqrt(
                (currentPosition.Easting - arcStart.Easting) * (currentPosition.Easting - arcStart.Easting) +
                (currentPosition.Northing - arcStart.Northing) * (currentPosition.Northing - arcStart.Northing));

            // Publish the pivot→path-start distance for the UI countdown widget as ARC LENGTH
            // ALONG THE TRACK, not straight-line. On a curve that wraps a field end, the turn
            // start can be far to the east while the tractor drives west around the wrap toward
            // it — a Euclidean distance would COUNT UP as it drives away in a straight line, when
            // the operator expects it to COUNT DOWN as the pass is worked. Falls back to the
            // straight-line value for AB lines (2-point tracks) where the two are identical.
            turn.DistanceToTrigger = track.Points.Count > 2
                ? ArcLengthAlongTrack(track.Points, currentPosition, turnStart)
                : distToTurnStart;

            // Alarm once as the tractor comes within 20 m of the arc, where the path leaves
            // the pass. AgOpenGPS tests a 18–20 m band, which a fast approach steps straight
            // over between fixes — the alarm then sounded on roughly every other turn (#150).
            if (distToArcStart <= 20.0 && !_approachAlarmed)
            {
                _approachAlarmed = true;
                effects.ApproachAlarmSound = true;
            }

            if (IsOnPath(turn.TurnPath, currentPosition, headingRadians))
            {
                turn.IsTriggered = true;
                turn.IsExecuting = true;
                _missedSounded = false;
                ForgetDirectionChoice(turn);
                effects.StatusMessage = "YouTurn triggered!";
                _logger.LogDebug("[YouTurn] Triggered on the path, {Dist:F1}m from the arc", distToArcStart);
            }
            else if (isAlignedWithABLine && IsHeadingAlong(turn.TurnPath, headingRadians)
                     && IsBehind(arcStart, currentPosition, headingRadians)
                     && IsBehindAlongTrack(track, arcStart, currentPosition, guidance.IsHeadingSameWay))
            {
                // SPIKE: with the search planner the turn from here is the planner's too. The path is dropped and the
                // next cycle asks the planner from where the tractor is: a turn it has checked, or its reason for none.
                // Today's turn from here is an arc tested only for leaving the field.
                if (Planner.SearchTurnBuilder.Enabled)
                {
                    SpikeArcBehind++;
                    _logger.LogDebug("[YouTurn] Arc start {Dist:F1}m behind the tractor - asking the planner again from here", distToArcStart);
                    DiscardPlannedTurn(turn);
                    effects.SyncTurnPathToMap = true;
                    effects.SyncNextTrackToMap = true;
                    return effects;
                }
                // The arc already begins behind the tractor, so this path cannot be joined.
                // Turn from here instead, the way a manual turn does; when there is no room
                // for that either, say so, because the operator has to turn by hand now.
                var fromHere = _creation.CreateManualArcPath(
                    currentPosition, abHeading, turn.IsTurnLeft,
                    ctx.Boundary, guidance, ctx.UTurnSkipRows, turn.NextTrack);
                // Only a turn that stays in the field. The manual builder checks no more than
                // where the turn ends; started by the app itself, a turn must keep inside the
                // boundary and out of obstacles, or the operator takes over (#698's rule for the
                // fallback turn).
                if (fromHere.Count > 2 && !YouTurnCreationService.LeavesField(fromHere, ctx.Boundary))
                {
                    turn.TurnPath = fromHere;
                    turn.ArcStart = null;
                    turn.YouTurnCounter = 0;
                    turn.IsTriggered = true;
                    turn.IsExecuting = true;
                    _missedSounded = false;
                    ForgetDirectionChoice(turn);
                    effects.StatusMessage = "YouTurn started from here: the planned arc was already behind the tractor";
                    _logger.LogDebug("[YouTurn] Arc start {Dist:F1}m behind the tractor - turning from here ({Count} points)",
                        distToArcStart, fromHere.Count);
                }
                else
                {
                    _logger.LogDebug("[YouTurn] Arc start {Dist:F1}m behind the tractor and no room to turn from here - turn missed",
                        distToArcStart);
                    DiscardPlannedTurn(turn);
                    SoundMissed(effects);
                    effects.StatusMessage = "U-turn missed: too close to the boundary to turn. Take over manually.";
                }
                effects.SyncTurnPathToMap = true;
                effects.SyncNextTrackToMap = true;
            }
            else if (isInHeadlandZone && IsPastStart(turn.TurnPath, currentPosition))
            {
                // In the headland, past where the path begins, and never on it: the turn is
                // missed. Not while the path's first point is still ahead: the planner lays
                // the turn out from the boundary, and where the field's headland line is
                // drawn further in than that, the path begins inside the headland. The
                // tractor then enters the headland on its pass before it reaches the path.
                SpikeMissedOffPath++;
                _logger.LogDebug("[YouTurn] In the headland past the path's start without joining it - turn missed");
                DiscardPlannedTurn(turn);
                SoundMissed(effects);
                effects.StatusMessage = "U-turn missed: near the boundary and off the turn path. Take over manually.";
                effects.SyncTurnPathToMap = true;
                effects.SyncNextTrackToMap = true;
            }
        }

        // ── TURN COMPLETION ─────────────────────────────────────────────
        // Two-stage completion:
        //   (1) Early-completion gated on remaining ARC LENGTH along the
        //       path (not Euclidean distance to endpoint). Switches
        //       guidance back to the regular track before the pure-
        //       pursuit goal can collapse to zero on the final segment.
        //   (2) Legacy closest-approach as a backstop for the case
        //       where (1) misses (e.g., a very short path where the
        //       arc-length never exceeds the lookahead).
        CheckCompletion(in ctx, guidance, turn, effects);

        // SPIKE: the last word. With the search planner every end of a stretch of pass ends in one of three ways: a
        // turn, a message that says why there is none, or this. Whatever the rules above did or did not do (a message
        // already said at another end and latched, an answer still waited for, a case nobody thought of), the tractor
        // does not come to the end of its pass on AutoSteer with no turn and nothing said about this end. Said once
        // per end, 4 s before it (10 m at least); while the planner's answer is still waited for, 2 s before (5 m at
        // least); and past the end. An end is a stretch of pass driven one way: a pass that leaves the field and comes
        // back has two.
        if (Planner.SearchTurnBuilder.Enabled && Environment.GetEnvironmentVariable("SPIKE_LAST_WORD") != "0")
        {
            var end = _creation._searchBuilder.EndKey;
            if (effects.TellOperator && end != null) _toldEnd = end;
            bool pastEnd = _creation._searchBuilder.PastEnd(track, passPoint, guidance.HowManyPathsAway, headingSameWay) == true;
            double speed = Math.Max(0, currentPosition.Speed);
            double within = waitingForPlanner ? Math.Max(5, speed * 2) : Math.Max(10, speed * 4);
            if (turn.TurnPath == null && !turn.IsExecuting && isAlignedWithABLine && end != null && !Equals(end, _toldEnd)
                && (pastEnd || turn.DistanceToHeadland <= within))
            {
                _toldEnd = end;
                _logger.LogDebug("[YouTurn] {Dist:F1}m from the end of the pass with no turn and nothing said about this end", turn.DistanceToHeadland);
                effects.StatusMessage = "No U-turn is planned for the end of this pass. Take over manually.";
                effects.TurnCreationFailedSound = true;
                effects.TellOperator = true;
            }
        }

        return effects;
    }
    private object? _toldEnd;
    /// <summary>SPIKE: how often a planned path's arc was behind the tractor, and how often a turn was missed off its path.</summary>
    public static int SpikeArcBehind, SpikeMissedOffPath;

    /// <summary>
    /// Run only the turn-completion checks for a turn that is already executing. The
    /// caller uses this when the full <see cref="Tick"/> is gated off (no headland line)
    /// but a manual turn is in progress — without it a manual turn in a field with no
    /// headland never completes (#163).
    /// </summary>
    public YouTurnEffects TickExecutingTurn(in TickContext ctx, GuidanceWorkingState guidance, YouTurnWorkingState turn)
    {
        var effects = new YouTurnEffects();
        if (ctx.SelectedTrack == null || ctx.SelectedTrack.Points.Count < 2) return effects;
        CheckCompletion(in ctx, guidance, turn, effects);
        return effects;
    }

    /// <summary>
    /// Complete the executing turn because U-turn guidance reached the end of the path
    /// (AgOpenGPS CYouTurn calls CompleteYouTurn from its guidance the same way). Backstop
    /// for the arc-length / closest-approach checks: guidance stops steering once it
    /// reports the path finished, so an uncompleted turn would leave the tractor with no
    /// steering at all. No-op when no turn is executing.
    /// </summary>
    public YouTurnEffects CompleteFromGuidance(in TickContext ctx, GuidanceWorkingState guidance, YouTurnWorkingState turn)
    {
        var effects = new YouTurnEffects();
        if (!turn.IsExecuting) return effects;
        if (guidance.IsReverse && _configStore.Guidance.UTurnStyle != 1) // a K-turn reverses as part of it
        {
            // Off the path while reversing: the operator backed out of the turn, so it didn't
            // happen. Stay on this pass; the turn is planned again from here (#588). AgOpenGPS
            // completes it (it changed pass when the turn started), leaving guidance on the
            // pass the turn was going to.
            _logger.LogDebug("[YouTurn] Left the turn path in reverse - turn cancelled, staying on path {Cur}",
                guidance.HowManyPathsAway);
            CancelTurn(turn, effects);
            return effects;
        }
        _logger.LogDebug("[YouTurn] Guidance reached end of turn path — completing turn");
        CompleteTurn(in ctx, guidance, turn, effects);
        return effects;
    }

    /// <summary>Drop the turn being driven without moving to another pass (#588).</summary>
    private static void CancelTurn(YouTurnWorkingState turn, YouTurnEffects effects)
    {
        DiscardPlannedTurn(turn);
        turn.IsExecuting = false;
        turn.YouTurnCounter = 0;
        effects.SyncTurnPathToMap = true;
        effects.SyncNextTrackToMap = true;
        effects.IsInYouTurnMapFlag = false;
        effects.StatusMessage = "U-turn cancelled: reversed out of the turn";
    }

    private void CheckCompletion(in TickContext ctx, GuidanceWorkingState guidance, YouTurnWorkingState turn, YouTurnEffects effects)
    {
        var currentPosition = ctx.CurrentPosition;
        if (turn.IsExecuting && turn.TurnPath != null && turn.TurnPath.Count > 2)
        {
            var startPoint = turn.TurnPath[0];
            var endPoint = turn.TurnPath[turn.TurnPath.Count - 1];

            double distToTurnStart = Math.Sqrt(
                (currentPosition.Easting - startPoint.Easting) * (currentPosition.Easting - startPoint.Easting) +
                (currentPosition.Northing - startPoint.Northing) * (currentPosition.Northing - startPoint.Northing));
            double distToTurnEnd = Math.Sqrt(
                (currentPosition.Easting - endPoint.Easting) * (currentPosition.Easting - endPoint.Easting) +
                (currentPosition.Northing - endPoint.Northing) * (currentPosition.Northing - endPoint.Northing));

            // Early-completion: ARC-LENGTH-based, NOT Euclidean. On omega
            // U-turns the path's start and end are physically close
            // (~3 m apart on the v12 production geometry), so a
            // Euclidean distToTurnEnd check fires the moment the path
            // is plotted — the v14 break. Arc-length to the end via the
            // pivot's closest path index correctly tracks actual
            // progress along the loop and only crosses the lookahead
            // threshold when the pivot really is in the last few
            // segments.
            //
            // Magic number 4.0 m matches
            // ConfigurationStore.Guidance.GoalPointLookAheadHold (the
            // pure-pursuit lookahead in YouTurnGuidanceService). Once
            // remaining arc-length falls below lookahead, the walk
            // can't satisfy the configured lookahead anyway — the goal
            // would collapse toward the path endpoint on subsequent
            // ticks. Defense-in-depth backstop: the
            // YouTurnGuidanceService collapsed-goal post-walk guard
            // (commit 61674b59) still catches the corner case if this
            // check misses.
            const double EarlyCompletionLookahead = 4.0;
            double remainingArc = ComputeRemainingArcLength(turn.TurnPath, currentPosition);
            double totalArc = ComputeTotalArcLength(turn.TurnPath);
            double traveledArc = totalArc - remainingArc;

            // Fire when:
            //   (a) less than lookahead of arc-length remains (the goal
            //       would collapse on the final segment), AND
            //   (b) at least lookahead of arc-length has been traversed
            //       (the tractor has genuinely progressed; protects
            //       against tick-0 fire on paths shorter than 2 ×
            //       lookahead AND against fresh-path-pivot-near-end
            //       cases where creation was wrong).
            // Together these require the path itself to be longer than
            // 2 × lookahead, which is true for any production U-turn
            // path (the v12 omega is ~42 m) but false for synthetic
            // test paths (~3-5 m). Short paths fall through to the
            // legacy closest-approach detector.
            if (remainingArc < EarlyCompletionLookahead
                && traveledArc > EarlyCompletionLookahead)
            {
                _logger.LogDebug("[YouTurn] Early-completion (remaining arc {Arc:F1}m < {L:F1}m, "
                    + "traveled {Tr:F1}m): distStart={DistStart:F2}m distEnd={DistEnd:F2}m",
                    remainingArc, EarlyCompletionLookahead, traveledArc,
                    distToTurnStart, distToTurnEnd);
                CompleteTurn(in ctx, guidance, turn, effects);
                return;
            }

            // Closest-approach backstop: complete when the tractor was
            // close to end, is now moving away, and has traveled far
            // enough from the start. Speed/GPS-rate independent — a
            // fixed radius check misses the end point at high speeds
            // because discrete GPS steps jump over it.
            bool wasClose = turn.PreviousDistToTurnEnd < ClosestApproachThreshold;
            bool movingAway = distToTurnEnd > turn.PreviousDistToTurnEnd;
            bool traveledEnough = distToTurnStart > CompletionMinTraveledMeters;
            // "Close to the end" must also hold along the path. A manual turn onto a pass
            // less than 5 m away ends beside its own first metres: the tractor drives past
            // the end point, a pass width away, on its way into the turn, and that read as
            // reaching the end and leaving it, with the whole loop still to drive (#272).
            bool onFinalStretch = remainingArc < ClosestApproachThreshold;

            if (wasClose && movingAway && traveledEnough && onFinalStretch
                && distToTurnEnd < distToTurnStart)
            {
                _logger.LogDebug("[YouTurn] Closest-approach completion: distEnd={DistEnd:F1}m prevDist={Prev:F1}m distStart={DistStart:F1}m",
                    distToTurnEnd, turn.PreviousDistToTurnEnd, distToTurnStart);
                CompleteTurn(in ctx, guidance, turn, effects);
            }

            turn.PreviousDistToTurnEnd = distToTurnEnd;
        }
    }

    /// <summary>
    /// Sum of segment lengths from the closest path point to
    /// <paramref name="pivot"/> through the path's last point. Returns
    /// arc-length remaining "along the path", which is topology-aware
    /// (handles omega U-turns where the path's start and end are
    /// physically close but separated by the full loop's arc).
    /// </summary>
    // SPIKE: how far along the turn being driven the tractor has come (a point of the path), with the search planner on.
    private IReadOnlyList<Vec3>? _progressPath;
    private int _progressIndex;

    private double ComputeRemainingArcLength(
        IReadOnlyList<Vec3> path, Position pivot)
    {
        if (path.Count < 2) return 0;

        // Closest path index.
        int closestIdx = 0;
        double minDistSq = double.MaxValue;
        int from = 0, to = path.Count;
        if (Planner.SearchTurnBuilder.Enabled)
        {
            // SPIKE: the nearest point is looked for only in the 10 m of path after the last one found. A turn that
            // loops (passes narrower than twice the radius) comes back past its own first metres and its own end: the
            // nearest point of the whole path was then one near the end, and the turn was taken as done 13 m into it.
            if (!ReferenceEquals(path, _progressPath)) { _progressPath = path; _progressIndex = 0; }
            from = _progressIndex; to = from + 1;
            for (double arc = 0; to < path.Count && arc < 10; to++)
                arc += Math.Sqrt(Math.Pow(path[to].Easting - path[to - 1].Easting, 2) + Math.Pow(path[to].Northing - path[to - 1].Northing, 2));
        }
        for (int i = from; i < to; i++)
        {
            double dx = path[i].Easting - pivot.Easting;
            double dy = path[i].Northing - pivot.Northing;
            double d2 = dx * dx + dy * dy;
            if (d2 < minDistSq) { minDistSq = d2; closestIdx = i; }
        }
        if (Planner.SearchTurnBuilder.Enabled) _progressIndex = closestIdx;

        // Sum segment lengths from closestIdx to end.
        double remaining = 0;
        for (int i = closestIdx; i < path.Count - 1; i++)
        {
            double dx = path[i + 1].Easting - path[i].Easting;
            double dy = path[i + 1].Northing - path[i].Northing;
            remaining += Math.Sqrt(dx * dx + dy * dy);
        }
        return remaining;
    }

    /// <summary>
    /// Arc length along <paramref name="track"/> between the point nearest
    /// <paramref name="pivot"/> and the point nearest <paramref name="turnStart"/>. Gives a
    /// "distance remaining as the pass is worked" that decreases as the tractor advances toward
    /// the turn, even when the turn start is straight-line far away (a curve wrapping a field
    /// end). Snaps both ends to the nearest track point, so the readout steps at roughly the
    /// track point spacing (~2 m) — fine for a distance display.
    /// </summary>
    private static double ArcLengthAlongTrack(
        IReadOnlyList<Vec3> track, Position pivot, Vec3 turnStart)
    {
        int NearestIdx(double e, double n)
        {
            int best = 0; double bestSq = double.MaxValue;
            for (int i = 0; i < track.Count; i++)
            {
                double de = track[i].Easting - e, dn = track[i].Northing - n;
                double d2 = de * de + dn * dn;
                if (d2 < bestSq) { bestSq = d2; best = i; }
            }
            return best;
        }

        int pivotIdx = NearestIdx(pivot.Easting, pivot.Northing);
        int turnIdx = NearestIdx(turnStart.Easting, turnStart.Northing);
        int lo = Math.Min(pivotIdx, turnIdx), hi = Math.Max(pivotIdx, turnIdx);

        double len = 0;
        for (int i = lo; i < hi; i++)
        {
            double de = track[i + 1].Easting - track[i].Easting;
            double dn = track[i + 1].Northing - track[i].Northing;
            len += Math.Sqrt(de * de + dn * dn);
        }
        return len;
    }

    /// <summary>
    /// Total arc length of <paramref name="path"/>, computed as the sum of
    /// pairwise distances between consecutive points. Used to gate the
    /// early-completion check against short synthetic paths.
    /// </summary>
    private static double ComputeTotalArcLength(IReadOnlyList<Vec3> path)
    {
        double total = 0;
        for (int i = 0; i < path.Count - 1; i++)
        {
            double dx = path[i + 1].Easting - path[i].Easting;
            double dy = path[i + 1].Northing - path[i].Northing;
            total += Math.Sqrt(dx * dx + dy * dy);
        }
        return total;
    }

    /// <summary>Heading of a curve track at its point nearest <paramref name="position"/>, radians.</summary>
    private static double LocalCurveHeading(Models.Track.Track track, Position position)
    {
        double minDistSq = double.MaxValue;
        int nearestIdx = 0;
        for (int i = 0; i < track.Points.Count; i++)
        {
            double dx = track.Points[i].Easting - position.Easting;
            double dy = track.Points[i].Northing - position.Northing;
            double distSq = dx * dx + dy * dy;
            if (distSq < minDistSq) { minDistSq = distSq; nearestIdx = i; }
        }
        return track.Points[nearestIdx].Heading;
    }

    /// <summary>
    /// Manually trigger a U-turn in the specified direction. Used for tracks along boundaries
    /// where automatic headland detection doesn't fire.
    /// </summary>
    public YouTurnEffects TriggerManual(
        bool turnLeft,
        bool isAutoSteerEngaged,
        in TickContext ctx,
        GuidanceWorkingState guidance,
        YouTurnWorkingState turn)
    {
        // Every way out but a started turn is a press that did nothing: the operator is told why.
        var effects = new YouTurnEffects { TellOperator = true };

        if (!isAutoSteerEngaged || ctx.SelectedTrack == null)
        {
            effects.StatusMessage = "Enable autosteer first";
            return effects;
        }

        if (turn.IsExecuting)
        {
            // Refuse to swap paths while the guidance service is actively following
            // one — doing so could whip the steering mid-arc.
            effects.StatusMessage = "U-turn already in progress";
            return effects;
        }

        // If an auto-trigger plotted a path but it hasn't engaged yet, discard it so
        // the manual trigger's immediate arc takes over. Also drops a snake / alternate
        // target pass, so the manual turn completes by its own direction.
        if (turn.TurnPath != null) effects.SyncTurnPathToMap = true;
        DiscardPlannedTurn(turn);

        var track = ctx.SelectedTrack;
        if (track.Points.Count < 2)
        {
            effects.StatusMessage = "Invalid track";
            return effects;
        }

        var currentPosition = ctx.CurrentPosition;
        double headingRadians = currentPosition.Heading * Math.PI / 180.0;

        // The line's heading where the tractor is: the curve's local heading (AgOpenGPS
        // curve.manualUturnHeading), or A→B for an AB line. A curve's first-to-last-point
        // heading can be far off its local one, which turned the arc away from the tractor
        // and ended it short of the next pass.
        double abHeading;
        if (track.Points.Count > 2)
        {
            abHeading = LocalCurveHeading(track, currentPosition);
            // SPIKE: with the search planner the line's heading is the heading of the pass driven, where the tractor is.
            if (_creation._searchBuilder.Observe(track, ctx.Boundary, guidance, _configStore)
                && _creation._searchBuilder.PassHeading(track, currentPosition, guidance.HowManyPathsAway) is { } passHeading)
                abHeading = passHeading;
        }
        else
        {
            var trackPointA = track.Points[0];
            var trackPointB = track.Points[1];
            abHeading = Math.Atan2(trackPointB.Easting - trackPointA.Easting, trackPointB.Northing - trackPointA.Northing);
        }

        double headingDiff = headingRadians - abHeading;
        while (headingDiff > Math.PI) headingDiff -= 2 * Math.PI;
        while (headingDiff < -Math.PI) headingDiff += 2 * Math.PI;
        guidance.IsHeadingSameWay = Math.Abs(headingDiff) < Math.PI / 2;

        turn.IsTurnLeft = turnLeft;
        turn.WasHeadingSameWayAtTurnStart = guidance.IsHeadingSameWay;

        _logger.LogDebug("[ManualYouTurn] Triggering {Dir} turn, isHeadingSameWay={Way}",
            turnLeft ? "LEFT" : "RIGHT", guidance.IsHeadingSameWay);

        _pathing.ComputeNextTrack(track, abHeading, guidance, turn,
            ctx.UTurnSkipRows, ctx.IsSkipWorkedMode, ctx.SelectedTrack);
        effects.SyncNextTrackToMap = true;
        if (turn.NextTrack is { Points.Count: < 2 })
        {
            // The curve's offset removed all of that pass (#694): there is nothing to turn onto.
            DiscardPlannedTurn(turn);
            effects.StatusMessage = "No pass there: the curve is too tight";
            return effects;
        }
        effects.IsInYouTurnMapFlag = true;

        // Manual triggers skip the boundary-anchored Dubins pipeline used by auto turns.
        // The arc starts at the tractor's current position so the turn begins the instant
        // the path renders — no headland traversal, no entry/exit legs (#260).
        var path = _creation.CreateManualArcPath(
            ctx.CurrentPosition, abHeading, turnLeft,
            ctx.Boundary, guidance, ctx.UTurnSkipRows, turn.NextTrack);

        if (path.Count > 2)
        {
            turn.TurnPath = path;
            turn.YouTurnCounter = 0;
            effects.SyncTurnPathToMap = true;
            // Manual turns trigger immediately — no proximity check against the turn start.
            turn.IsTriggered = true;
            turn.IsExecuting = true;
            _missedSounded = false;
            ForgetDirectionChoice(turn);
            effects.StatusMessage = $"Manual {(turnLeft ? "left" : "right")} U-turn started";
            effects.TellOperator = false;
        }
        else
        {
            effects.StatusMessage = "Not enough room — turn would put the tool past the boundary";
        }

        return effects;
    }

    /// <summary>
    /// Clear all U-turn state. Called when closing a field. Safe to call at any time.
    /// </summary>
    public static void ClearState(YouTurnWorkingState turn)
    {
        ForgetDirectionChoice(turn);
        DiscardPlannedTurn(turn);
        turn.IsExecuting = false;
        turn.YouTurnCounter = 0;
        turn.CurrentZone = TractorZone.OutsideBoundary;
    }

    /// <summary>
    /// The active track changed: everything planned or driven on the old one goes (the turn,
    /// the pass it lands on, the snake order, the alternate pattern, the worked-pass cache).
    /// </summary>
    public void ForgetTrack(YouTurnWorkingState turn)
    {
        ClearState(turn);
        turn.SnakeSequence = null;
        turn.SnakeIndex = -1;
        turn.AltSign = 0;
        _coveredPasses.Clear();
        _failedEnd = null;
    }

    /// <summary>
    /// Drop a planned turn that isn't being driven yet: the path, the next track and the
    /// snake / alternate target pass (#1203). The next tick plans a fresh one. Without the
    /// target reset, a later Normal or manual turn would complete onto the stale pass.
    /// </summary>
    public static void DiscardPlannedTurn(YouTurnWorkingState turn)
    {
        turn.TurnPath = null;
        turn.NextTrack = null;
        turn.IsTriggered = false;
        turn.ReturnPassTargetPath = null;
        turn.PlannedNextPath = null;
        // The operator's side from the U-turn arrow goes into the next plan too (#577).
        if (!turn.IsExecuting && turn.HeldDirectionLeft is { } held)
            turn.NextUTurnDirectionLeftOverride ??= held;
    }

    /// <summary>A turn has started: the arrow's side was for this turn, not the next.</summary>
    private static void ForgetDirectionChoice(YouTurnWorkingState turn)
    {
        turn.HeldDirectionLeft = null;
        turn.NextUTurnDirectionLeftOverride = null;
    }

    // ── Private helpers ─────────────────────────────────────────────────

    /// <summary>
    /// True when the tractor is on the path: within <see cref="OnPathLateralMeters"/> of its
    /// nearest segment and heading along that segment (within <see cref="AlignmentTolerance"/>).
    /// The heading test keeps the exit leg, which runs the other way on the next pass, and an
    /// omega's crossing legs from counting. No allocation; the path is a few hundred points.
    /// </summary>
    internal static bool IsOnPath(List<Vec3> path, Position position, double headingRadians)
    {
        double px = position.Easting, py = position.Northing;
        double bestD2 = double.MaxValue;
        int best = -1;
        for (int i = 0; i < path.Count - 1; i++)
        {
            double ax = path[i].Easting, ay = path[i].Northing;
            double dx = path[i + 1].Easting - ax, dy = path[i + 1].Northing - ay;
            double len2 = dx * dx + dy * dy;
            if (len2 < 1e-9) continue;
            double t = ((px - ax) * dx + (py - ay) * dy) / len2;
            if (t < 0) t = 0; else if (t > 1) t = 1;
            double ex = ax + t * dx - px, ey = ay + t * dy - py;
            double d2 = ex * ex + ey * ey;
            if (d2 < bestD2) { bestD2 = d2; best = i; }
        }
        if (best < 0 || bestD2 > OnPathLateralMeters * OnPathLateralMeters) return false;

        double segHeading = Math.Atan2(path[best + 1].Easting - path[best].Easting,
                                       path[best + 1].Northing - path[best].Northing);
        double diff = headingRadians - segHeading;
        while (diff > Math.PI) diff -= 2 * Math.PI;
        while (diff < -Math.PI) diff += 2 * Math.PI;
        return Math.Abs(diff) < AlignmentTolerance;
    }

    /// <summary>True when the tractor drives the way the path sets off (its first segment), within 90°.
    /// A tractor going back down the pass is not a candidate for a turn planned at the far end.</summary>
    internal static bool IsHeadingAlong(List<Vec3> path, double headingRadians)
    {
        double segHeading = Math.Atan2(path[1].Easting - path[0].Easting, path[1].Northing - path[0].Northing);
        double diff = headingRadians - segHeading;
        while (diff > Math.PI) diff -= 2 * Math.PI;
        while (diff < -Math.PI) diff += 2 * Math.PI;
        return Math.Abs(diff) < Math.PI / 2;
    }

    /// <summary>True when the tractor is level with or beyond the path's first point, measured
    /// along the way the path sets off. Until then the path is still ahead of it.</summary>
    internal static bool IsPastStart(List<Vec3> path, Position position)
    {
        double dx = path[1].Easting - path[0].Easting, dy = path[1].Northing - path[0].Northing;
        return (position.Easting - path[0].Easting) * dx + (position.Northing - path[0].Northing) * dy >= 0;
    }

    /// <summary>
    /// On an open curve, true when <paramref name="point"/> is not ahead of the tractor along the
    /// track (the way it drives it): the nearest point of the track to it comes no later than the
    /// tractor's. Behind the tractor in a straight line is not enough on a curve that comes back
    /// past itself: a boundary curve made the long way round leaves the opening between its ends
    /// at A on the line it comes in on at B, the same way, so a turn planned at B lies straight
    /// behind a tractor setting off from A, a whole pass ahead along the track (#694). AB lines
    /// and closed loops: true (the straight-line test decides).
    /// </summary>
    internal static bool IsBehindAlongTrack(Models.Track.Track track, Vec3 point, Position position, bool headingSameWay)
    {
        var pts = track.Points;
        if (pts.Count <= 2 || track.IsClosed) return true;
        int pointIdx = 0, tractorIdx = 0;
        double bestP = double.MaxValue, bestT = double.MaxValue;
        for (int i = 0; i < pts.Count; i++)
        {
            double pe = pts[i].Easting - point.Easting, pn = pts[i].Northing - point.Northing;
            double te = pts[i].Easting - position.Easting, tn = pts[i].Northing - position.Northing;
            double p2 = pe * pe + pn * pn, t2 = te * te + tn * tn;
            if (p2 < bestP) { bestP = p2; pointIdx = i; }
            if (t2 < bestT) { bestT = t2; tractorIdx = i; }
        }
        return headingSameWay ? pointIdx <= tractorIdx : pointIdx >= tractorIdx;
    }

    /// <summary>True when <paramref name="point"/> lies behind the tractor along its heading.</summary>
    internal static bool IsBehind(Vec3 point, Position position, double headingRadians)
    {
        double dx = point.Easting - position.Easting, dy = point.Northing - position.Northing;
        return dx * Math.Sin(headingRadians) + dy * Math.Cos(headingRadians) < 0;
    }

    private void HandleSnakeCreation(
        in TickContext ctx,
        Models.Track.Track track,
        double abHeading,
        Position currentPosition,
        double headingRadians,
        GuidanceWorkingState guidance,
        YouTurnWorkingState turn,
        YouTurnEffects effects)
    {
        // Plan the snake from the pass the tractor is on: at the first turn, and again when the
        // tractor isn't on the pass the plan has it on: the operator moved to another pass
        // midway (snap, or drove there), or a swapped turn left the order. Going on from the
        // old pass sent the turn onto a worked pass, or back onto the one the tractor was on.
        // Planned for the field as it was before the headland or the outer boundary changed (a
        // headland built again with another width): the passes in it and their order are not this
        // field's. The old order sent the turn the wrong way, onto a pass by the fence where it would
        // not build.
        long fieldStamp = SnakeFieldStamp(ctx.Boundary, ctx.HeadlandLine);
        if (!YouTurnPathingService.IsSnakeOnPass(turn, guidance.HowManyPathsAway)
            || !ReferenceEquals(turn.SnakeSequence, _snakePlan) || fieldStamp != _snakePlanFieldStamp)
        {
            PlanSnake(in ctx, track, abHeading, guidance, turn, fieldStamp);
        }

        // This end was tried and no turn built: again every 1.5 s, silently (see _failedEnd).
        if (TriedJustNow(in ctx, track, guidance, turn, fieldStamp)) return;

        // Never onto a worked pass: the next pass of the order that is still to do.
        var isWorked = WorkedPasses(in ctx, track, guidance, turn);
        int? nextPath = _pathing.GetNextSnakePath(turn, isWorked);
        // An order planned before the headland or boundary changed can go on to a pass that is
        // no longer in the field: plan it again for the field as it is.
        if (nextPath is { } stale && !_pathing.IsPathInsideCultivated(track, abHeading, stale, ctx.Boundary, ctx.HeadlandLine))
        {
            _logger.LogDebug("[YouTurn] Snake pass {Pass} is outside the field - planning the snake again", stale);
            PlanSnake(in ctx, track, abHeading, guidance, turn, fieldStamp);
            isWorked = WorkedPasses(in ctx, track, guidance, turn);
            nextPath = _pathing.GetNextSnakePath(turn, isWorked);
        }
        if (nextPath == null)
        {
            _logger.LogDebug("[YouTurn] Snake sequence complete — field done");
            // SPIKE: the passes with a stretch still to do are named: not driven to (the turn longer than the ground it
            // opens) or no turn onto them was found.
            var left = YouTurnPathingService.SnakeLeftBehind(turn, isWorked);
            effects.StatusMessage = left.Count == 0 ? "Field complete — all tracks worked"
                : $"The snake is finished. Still to work by hand: pass {string.Join(", ", left.OrderBy(k => k))}";
            SoundCreationFailed(effects);
            return;
        }

        // The operator swapped the direction: turn onto the nearest unworked pass on that side,
        // as AgOpenGPS's GetNextNotWorkedTrack does. CompleteTurn then plans the snake again
        // from that pass.
        int target = nextPath.Value;
        int operatorSide = 0; // the side the operator chose with the U-turn arrow, +1 higher passes
        // The arrow is the operator's side whichever way the order goes (TakeDirectionSwap keeps it
        // in HeldDirectionLeft): taken only when it asked for the other side, an arrow pointing the
        // order's way was forgotten, and with no turn onto the order's pass the nearest pass was
        // looked for on both sides.
        bool swappedSide = TakeDirectionSwap(turn, guidance, target);
        if (!swappedSide && turn.HeldDirectionLeft is { } arrowLeft)
            operatorSide = (arrowLeft ^ guidance.IsHeadingSameWay) ? 1 : -1; // as plannedLeft in TakeDirectionSwap
        if (swappedSide)
        {
            bool positive = target < guidance.HowManyPathsAway;
            operatorSide = positive ? 1 : -1;
            int skip = _pathing.GetNextUnworkedPathSkip(track, guidance.HowManyPathsAway, positive, ctx.UTurnSkipRows + 1, isWorked);
            int swapped = guidance.HowManyPathsAway + (positive ? skip : -skip);
            if (_pathing.IsPathLandable(track, abHeading, swapped, ctx.Boundary, ctx.HeadlandLine, currentPosition, guidance.IsHeadingSameWay, turn.DistanceToHeadland, guidance.HowManyPathsAway))
                target = swapped;
            else
                RefuseDirectionSwap(swapped, effects);
        }

        // SPIKE: turns ahead (SPIKE_SNAKE_AHEAD). The order's pass is kept unless playing it on runs out of turns and one
        // of the nearest passes still to do does not; nothing is said while those turns are still looked for.
        if (!swappedSide && Planner.SearchTurnBuilder.SnakeDepth > 0 && Planner.SearchTurnBuilder.Enabled && turn.SnakeSequence is { } playOrder)
        {
            int here = guidance.HowManyPathsAway, step = ctx.UTurnSkipRows + 1, orderPass = target;
            var beside = playOrder.Distinct().Where(q => q != orderPass && q != here && Math.Abs(q - here) <= MaxFallbackStep(step)
                    && (operatorSide == 0 || Math.Sign(q - here) == operatorSide) && !isWorked(q))
                .OrderBy(q => Math.Sign(q - here) == Math.Sign(orderPass - here) ? 0 : 1)
                .ThenBy(q => Math.Abs(q - here) < step ? 1 : 0).ThenBy(q => Math.Abs(q - here)).ToList();
            var (other, wait) = _creation._searchBuilder.SnakeAhead(track, currentPosition, here, guidance.IsHeadingSameWay, target, playOrder, beside, isWorked);
            if (wait) return;
            if (other is { } o) target = o;
        }

        // SPIKE: the pass next door, when the turn onto the order's pass is far longer than a plain turn and one of the
        // nearest passes still to do has a shorter turn (the passes TurnOntoNearestOpenPass would look at).
        if (!swappedSide && _creation._searchBuilder.Landable(track, currentPosition, guidance.HowManyPathsAway, guidance.IsHeadingSameWay, target) == true
            && turn.SnakeSequence is { } orderNow)
        {
            int here = guidance.HowManyPathsAway, step = ctx.UTurnSkipRows + 1, orderPass = target;
            var nextDoor = orderNow.Distinct().Where(q => q != orderPass && q != here && Math.Abs(q - here) <= MaxFallbackStep(step)
                && (operatorSide == 0 || Math.Sign(q - here) == operatorSide) && !isWorked(q));
            if (_creation._searchBuilder.PassNextDoor(track, currentPosition, here, guidance.IsHeadingSameWay, target, nextDoor) is { } nearer)
                target = nearer;
        }

        // The order's next pass may be inside only at the far end (an hourglass field's other
        // lobe): a turn onto it here lands in the headland and drives out of the field.
        bool landable = _pathing.IsPathLandable(track, abHeading, target, ctx.Boundary, ctx.HeadlandLine, currentPosition, guidance.IsHeadingSameWay, turn.DistanceToHeadland, guidance.HowManyPathsAway);
        // SPIKE: further over than the order's step, and the turn found is longer than the stretch it reaches: not
        // driven. The order is asked again next cycle and goes on to the next stretch left.
        if (landable && !swappedSide && Math.Abs(target - guidance.HowManyPathsAway) > Math.Max(2, ctx.UTurnSkipRows + 1)
            && _creation._searchBuilder.NotWorth(track, currentPosition, guidance.HowManyPathsAway, guidance.IsHeadingSameWay, target))
            return;
        YouTurnCreationService.TurnPathResult? refused = null;
        if (landable)
        {
            AimTurnAt(track, abHeading, guidance, turn, effects, target, "Snake");
            var built = BuildTurnPath(in ctx, track, headingRadians, abHeading, guidance, turn, effects);
            if (built.Path != null) return;
            refused = built;
        }
        else
        {
            _logger.LogDebug("[YouTurn] Snake pass {Pass} is too short inside the field at this end", target);
        }

        // No turn onto the order's pass here: the nearest pass still to do that has room at this
        // end, and the order is planned again from where the turn lands. Only the order's pass was
        // tried, so with the far side of the field next in the order, the end of the field was said
        // with a pass three over left to do. Ours, not AgOpenGPS's: its GetNextNotWorkedTrack
        // starts at the skip in the turn's direction and steps outward past worked tracks, checks
        // neither room nor whether the turn builds, and never looks at the other side.
        if (TurnOntoNearestOpenPass(in ctx, track, abHeading, headingRadians, guidance, turn, effects, isWorked, target, operatorSide))
            return;

        if (refused is { } failed)
        {
            // Aimed at the order's pass again: the map and the message are about that one.
            AimTurnAt(track, abHeading, guidance, turn, effects, target, "Snake");
            ReportNoTurn(failed, effects);
            _failedEnd = EndKey(in ctx, track, guidance, turn, fieldStamp);
            _failedEndCycles = 0;
            return;
        }
        effects.StatusMessage = _pathing.NoLandingMessage(track, abHeading, target, ctx.Boundary, ctx.HeadlandLine,
            currentPosition, guidance.IsHeadingSameWay, turn.DistanceToHeadland, guidance.HowManyPathsAway) ?? NoLandingFallback;
        SoundCreationFailed(effects);
        _failedEnd = EndKey(in ctx, track, guidance, turn, fieldStamp);
        _failedEndCycles = 0;
    }

    // An end where no turn was made onto the order's pass or the nearest open passes (a hard fence
    // the turns don't clear: each build moves the turn back 0.5 m at a time, up to 30 m), and in the
    // normal and alternative modes an end where no turn was made (TriedJustNow). Tick
    // looks for a turn on every GPS cycle while the end is ahead, and the passes tried here
    // tripled the builds of each look, so the end is remembered and tried again every 1.5 s
    // (FailedEndRetryCycles: AgOpenGPS waits that long, makeUTurnCounter, before it builds again
    // after a reset), silently: the operator was told once (_creationFailSounded), and a turn
    // that comes to fit as the tractor moves on is planned without a word. Tried at once when
    // something that can change the answer does: the pass, the direction of travel, the nudge,
    // the snake order, the field or headland (SnakeFieldStamp), the skip, the U-turn arrow or a
    // turn setting (the operator lowering the radius to make it fit). Forgotten when a turn is
    // planned or driven, when Tick has not looked for a turn for 1.5 s, the track changes or U-turn
    // is switched off.
    private EndTried? _failedEnd;
    private int _failedEndCycles;
    private int _failedEndIdle; // cycles in a row not looking for a turn since one did not build
    private const int FailedEndRetryCycles = 15; // GPS cycles at 10 Hz

    private readonly record struct EndTried(Models.Track.Track Track, int Pass, bool HeadingSameWay, double Nudge,
        List<int>? Snake, long FieldStamp, int SkipRows, bool? Arrow, int Settings);

    /// <summary>
    /// This end was tried a moment ago and no turn was made, so it is not tried again this cycle
    /// (<see cref="_failedEnd"/>), in every mode. When it is tried, the side the operator picked
    /// with the U-turn arrow goes into the try again: the try that made no turn took the arrow
    /// (<see cref="TakeDirectionSwap"/>), so the retry 1.5 s later turned the other way. Kept in
    /// <see cref="YouTurnWorkingState.HeldDirectionLeft"/> until a turn starts, as a planned turn
    /// dropped before then gets it back (<see cref="DiscardPlannedTurn"/>, #577).
    /// </summary>
    private bool TriedJustNow(in TickContext ctx, Models.Track.Track track, GuidanceWorkingState guidance,
        YouTurnWorkingState turn, long fieldStamp)
    {
        if (_failedEnd is { } failedEnd && failedEnd == EndKey(in ctx, track, guidance, turn, fieldStamp))
        {
            if (++_failedEndCycles < FailedEndRetryCycles) return true;
            _logger.LogDebug("[YouTurn] Trying the end again (no turn built here {Seconds:F1} s ago)", FailedEndRetryCycles / 10.0);
        }
        _failedEnd = null;
        _failedEndCycles = 0;
        if (turn.HeldDirectionLeft is { } held)
            turn.NextUTurnDirectionLeftOverride ??= held;
        return false;
    }

    /// <summary>
    /// The field an end was tried on, for the normal and alternative modes: the turn line, the
    /// operator's headland (the side of the first turn) and the fence made hard or soft, so an edit
    /// of any of them tries the end again at once.
    /// </summary>
    private static long EndFieldStamp(in TickContext ctx) =>
        (SnakeFieldStamp(ctx.Boundary, ctx.HeadlandLine) * 31 + SnakeFieldStamp(null, ctx.WorkHeadlandLine)) * 31
            + (ctx.Boundary?.OuterBoundary?.IsHard == true ? 1 : 0);

    private EndTried EndKey(in TickContext ctx, Models.Track.Track track, GuidanceWorkingState guidance,
        YouTurnWorkingState turn, long fieldStamp)
    {
        var c = _configStore;
        var g = c.Guidance;
        int settings = HashCode.Combine(
            HashCode.Combine(g.UTurnRadius, g.UTurnDistanceFromBoundary, g.UTurnExtension, g.UTurnSmoothing, g.UTurnStyle),
            HashCode.Combine(c.ActualToolWidth, c.Tool.Width, c.Tool.Overlap,
                AgOpenWeb.Models.Tool.RigGeometry.Stamp(c.Vehicle, c.Tool)),
            HashCode.Combine(ctx.HeadlandCalculatedWidth, ctx.HeadlandDistance, ctx.IsAlternateSkipMode));
        return new EndTried(track, guidance.HowManyPathsAway, guidance.IsHeadingSameWay, guidance.NudgeOffset,
            turn.SnakeSequence, fieldStamp, ctx.UTurnSkipRows, turn.NextUTurnDirectionLeftOverride, settings);
    }

    /// <summary>
    /// The furthest pass the fallback turns onto: twice the skip's step (4 passes with 1 row
    /// skipped). Further, the "U-turn" runs along the headland across the field (W1 on Baetas:
    /// 80 m in two minutes, and 128 m onto a pass that took the tractor out of the field), and
    /// AgOpenGPS never goes there (GetNextNotWorkedTrack steps outward on the turn's side past
    /// worked tracks): the end of the field is said and the operator decides.
    /// </summary>
    private static int MaxFallbackStep(int skipStep) => 2 * skipStep;

    /// <summary>At most this many passes still to do are looked at on each side for one with room.</summary>
    private const int MaxOpenPassesLookedAt = 6;

    /// <summary>
    /// A turn onto the nearest pass of the snake order other than <paramref name="orderPass"/> that is
    /// still to do and has room at this end, on the side the order is going first (the passes on the
    /// other side are the ones it comes back for), then on the other side; only on the operator's
    /// side when they chose one. On each side a pass at least the skip away comes before a nearer one
    /// (a turn onto the next pass is a loop), and one turn is built: when the nearest does not fit
    /// (a hard fence on that side), the ones further that way fit no better. True when one was built
    /// and is the planned turn. Ours: AgOpenGPS (CYouTurn.GetNextNotWorkedTrack) only steps outward
    /// on the turn's side past worked tracks; the other side, passes nearer than the skip and the
    /// room and build checks are not in it.
    /// </summary>
    private bool TurnOntoNearestOpenPass(
        in TickContext ctx,
        Models.Track.Track track,
        double abHeading,
        double headingRadians,
        GuidanceWorkingState guidance,
        YouTurnWorkingState turn,
        YouTurnEffects effects,
        Func<int, bool> isWorked,
        int orderPass,
        int operatorSide)
    {
        if (turn.SnakeSequence is not { } seq) return false;
        int current = guidance.HowManyPathsAway;
        int skip = ctx.UTurnSkipRows + 1;
        int orderSide = orderPass >= current ? 1 : -1;
        int[] sides = operatorSide != 0 ? new[] { operatorSide } : new[] { orderSide, -orderSide };
        foreach (int side in sides)
        {
            var candidates = seq.Distinct()
                .Where(p => p != orderPass && Math.Sign(p - current) == side && Math.Abs(p - current) <= MaxFallbackStep(skip))
                .OrderBy(p => Math.Abs(p - current) < skip ? 1 : 0)
                .ThenBy(p => Math.Abs(p - current));
            int looked = 0;
            foreach (int pass in candidates)
            {
                if (isWorked(pass)) continue;
                if (++looked > MaxOpenPassesLookedAt) break;
                if (!_pathing.IsPathLandable(track, abHeading, pass, ctx.Boundary, ctx.HeadlandLine, ctx.CurrentPosition,
                        guidance.IsHeadingSameWay, turn.DistanceToHeadland, current))
                    continue;
                AimTurnAt(track, abHeading, guidance, turn, effects, pass, "Snake (nearest open pass)");
                if (BuildTurnPath(in ctx, track, headingRadians, abHeading, guidance, turn, effects).Path != null)
                {
                    _logger.LogDebug("[YouTurn] Snake pass {Order} has no turn at this end - turning onto pass {Pass}, the nearest still to do",
                        orderPass, pass);
                    return true;
                }
                break;
            }
        }
        return false;
    }

    // The snake order this state machine planned, and the field it planned it for.
    private List<int>? _snakePlan;
    private long _snakePlanFieldStamp;

    private void PlanSnake(in TickContext ctx, Models.Track.Track track, double abHeading,
        GuidanceWorkingState guidance, YouTurnWorkingState turn, long fieldStamp)
    {
        // The rows the operator skips, at least one (AgOpenGPS: "at least 1" in the skip modes).
        _pathing.BuildSnakeSequence(track, abHeading, guidance, turn, ctx.Boundary, ctx.HeadlandLine,
            step: Math.Max(2, ctx.UTurnSkipRows + 1));
        _snakePlan = turn.SnakeSequence;
        _snakePlanFieldStamp = fieldStamp;
    }

    /// <summary>
    /// A fingerprint of the field a snake order is planned for: every point of the headland line and
    /// every corner of the outer boundary, to the centimetre, so a headland built again (another width,
    /// edited) or a boundary changed counts. Four points of each were read before: a corner moved
    /// anywhere else, the count the same, kept the order planned for the old field. Read every cycle a
    /// turn can be made: a few thousand points, with no allocation.
    /// </summary>
    internal static long SnakeFieldStamp(Boundary? boundary, IReadOnlyList<Vec3>? headlandLine)
    {
        var h = new HashCode();
        if (headlandLine != null)
        {
            h.Add(headlandLine.Count);
            for (int k = 0; k < headlandLine.Count; k++)
            {
                h.Add(Cm(headlandLine[k].Easting));
                h.Add(Cm(headlandLine[k].Northing));
            }
        }
        var outer = boundary?.OuterBoundary?.Points;
        if (outer != null)
        {
            h.Add(outer.Count);
            for (int k = 0; k < outer.Count; k++)
            {
                h.Add(Cm(outer[k].Easting));
                h.Add(Cm(outer[k].Northing));
            }
        }
        return h.ToHashCode();
    }

    private static long Cm(double metres) => (long)Math.Round(metres * 100);

    /// <summary>
    /// The worked-pass test for the snake: marked worked, or covered on the job's map
    /// (<see cref="YouTurnPathingService.IsPassWorked"/>). The map test is remembered for the
    /// plan in hand (see <see cref="_coveredPasses"/>); the tractor's own pass, the only one
    /// being covered as it drives, is never the next pass of the plan.
    /// </summary>
    private Func<int, bool> WorkedPasses(in TickContext ctx, Models.Track.Track track, GuidanceWorkingState guidance,
        YouTurnWorkingState turn)
    {
        var boundary = ctx.Boundary;
        var headlandLine = ctx.HeadlandLine;
        var isPointCovered = ctx.IsPointCovered;
        double nudge = guidance.NudgeOffset;
        var plan = turn.SnakeSequence;
        if (!ReferenceEquals(plan, _coveredPassesKey.Plan) || !ReferenceEquals(track, _coveredPassesKey.Track)
            || nudge != _coveredPassesKey.Nudge || !ReferenceEquals(boundary, _coveredPassesKey.Boundary)
            || !ReferenceEquals(headlandLine, _coveredPassesKey.Headland))
        {
            _coveredPasses.Clear();
            _coveredPassesKey = (plan, track, nudge, boundary, headlandLine);
        }
        return pass =>
        {
            // SPIKE: with the search planner a pass is worked when every stretch of it is.
            if (_creation._searchBuilder.PassDone(track, pass, isPointCovered) is { } done) return done;
            if (track.IsPathWorked(pass)) return true;
            if (!_coveredPasses.TryGetValue(pass, out bool covered))
                _coveredPasses[pass] = covered = _pathing.IsPassWorked(track, pass, nudge, boundary, headlandLine, isPointCovered);
            return covered;
        };
    }

    /// <summary>
    /// Turn onto a planned pass (snake sequence or alternative skip): the target path sets
    /// the turn side and width, and CompleteTurn jumps straight to it.
    /// </summary>
    private void CreateTurnToPath(
        in TickContext ctx,
        Models.Track.Track track,
        double abHeading,
        double headingRadians,
        GuidanceWorkingState guidance,
        YouTurnWorkingState turn,
        YouTurnEffects effects,
        int nextPath,
        string mode)
    {
        AimTurnAt(track, abHeading, guidance, turn, effects, nextPath, mode);
        CreatePathAndSync(in ctx, track, headingRadians, abHeading, guidance, turn, effects);
    }

    /// <summary>
    /// Aim the coming turn at <paramref name="nextPath"/>: its side, its width, the next track and
    /// the pass it completes onto. Nothing is built; aimed again, the turn is aimed only at the new pass.
    /// </summary>
    private void AimTurnAt(
        Models.Track.Track track,
        double abHeading,
        GuidanceWorkingState guidance,
        YouTurnWorkingState turn,
        YouTurnEffects effects,
        int nextPath,
        string mode)
    {
        var config = _configStore;
        double widthMinusOverlap = config.ActualToolWidth - config.Tool.Overlap;
        // The next pass is driven the other way: the tool shift changes sign (#446).
        double toolShift = Models.Track.PassGeometry.ToolShift(config.Tool.Offset, guidance.IsHeadingSameWay);
        // With the nudge, as the exit leg and the line steered after the turn (#591).
        double nextDistAway = Models.Track.PassGeometry.Offset(track, nextPath, widthMinusOverlap, guidance.NudgeOffset, -toolShift);
        int pathDiff = nextPath - guidance.HowManyPathsAway;

        // The planned path dictates pathDiff (snake / alternative), not the regular skip logic.
        // The callers have already turned it to the operator's side if the direction was swapped.
        bool positiveOffset = pathDiff > 0;
        turn.IsTurnLeft = positiveOffset ^ guidance.IsHeadingSameWay;
        turn.WasHeadingSameWayAtTurnStart = guidance.IsHeadingSameWay;
        // Signed in the turn direction, as in YouTurnPathingService.
        turn.NextTrackTurnOffset = (pathDiff * widthMinusOverlap + 2 * toolShift) * (positiveOffset ? 1 : -1);

        var refA = track.Points[0];
        var refB = track.Points[track.Points.Count - 1];
        double perpAngle = abHeading + Math.PI / 2;

        if (track.Points.Count == 2)
        {
            double offsetE = Math.Sin(perpAngle) * nextDistAway;
            double offsetN = Math.Cos(perpAngle) * nextDistAway;
            turn.NextTrack = Models.Track.Track.FromABLine(
                $"Path {nextPath}",
                new Vec3(refA.Easting + offsetE, refA.Northing + offsetN, abHeading),
                new Vec3(refB.Easting + offsetE, refB.Northing + offsetN, abHeading));
        }
        else
        {
            // Offset then EXTEND the ends so the cyan next-track curve matches the
            // exit leg and the post-turn magenta line (no gap at the exit handoff).
            // Mirrors YouTurnPathingService.ComputeNextTrack; no-op on closed loops.
            var offsetPoints = CurveProcessing.ExtendPass(CurveProcessing.CurvePass(track.Points, nextDistAway));
            turn.NextTrack = Models.Track.Track.FromCurve($"Path {nextPath}", offsetPoints, track.IsClosed);
        }
        turn.NextTrack.IsActive = false;

        // CompleteTurn will jump directly to this path number instead of computing a skip.
        turn.ReturnPassTargetPath = nextPath;

        _logger.LogDebug("[YouTurn] {Mode}: path {Cur} -> {Next} (diff={Diff}, offset={Off:F1}m, turnLeft={Left})",
            mode, guidance.HowManyPathsAway, nextPath, pathDiff, nextDistAway, turn.IsTurnLeft);

        effects.SyncNextTrackToMap = true;
        effects.IsInYouTurnMapFlag = true;
    }

    /// <summary>
    /// Alternative skip (AgOpenGPS SkipMode.Alternative, CYouTurn.YouTurnTrigger): plan the
    /// next pass from the pattern; it advances when the turn completes (#111).
    /// </summary>
    private void HandleAlternateCreation(
        in TickContext ctx,
        Models.Track.Track track,
        double abHeading,
        double headingRadians,
        GuidanceWorkingState guidance,
        YouTurnWorkingState turn,
        YouTurnEffects effects)
    {
        int baseWidth = Math.Max(2, ctx.UTurnSkipRows + 1); // AgOpenGPS "at least 1" row skipped
        if (turn.AltSign == 0 || turn.AltBaseWidth != baseWidth)
        {
            // Start the pattern the way the turns have been going, away from the worked passes,
            // as normal turns do (#523) and AgOpenGPS's alternating isTurnLeft carries on. Left
            // to the pass number's sign it went back over worked passes (turn intervention T4).
            bool? keepPositive = _lastStep != 0 && _lastStepTrack == track.Name ? _lastStep > 0 : null;
            var (_, positive) = _pathing.WouldNextLineBeInsideBoundary(
                track, abHeading, guidance, ctx.Boundary, ctx.HeadlandLine, baseWidth - 1, keepPositive, ctx.CurrentPosition, turn.DistanceToHeadland);
            // The first turn on the track: the way the work is (J11: the pattern started at the
            // edge pass, all of it in the 42 m headland band, inside the turn line).
            if (keepPositive is null && WorkSideForFirstTurn(in ctx, track, abHeading, guidance, baseWidth - 1) is { } workSide)
                positive = workSide;
            turn.AltSign = positive ? 1 : -1;
            turn.AltBaseWidth = turn.AltWidth = baseWidth;
            turn.AltTurnSkips = baseWidth * 2 - 1;
            turn.AltPrevBig = false;
        }

        int nextPath = guidance.HowManyPathsAway + turn.AltSign * turn.AltWidth;
        // The operator swapped the direction: this turn goes to the other side and the pattern
        // alternates on from there, as AgOpenGPS's flipped isTurnLeft does.
        if (TakeDirectionSwap(turn, guidance, nextPath))
        {
            int swapped = guidance.HowManyPathsAway - turn.AltSign * turn.AltWidth;
            if (_pathing.IsPathLandable(track, abHeading, swapped, ctx.Boundary, ctx.HeadlandLine, ctx.CurrentPosition, guidance.IsHeadingSameWay, turn.DistanceToHeadland, guidance.HowManyPathsAway))
            {
                turn.AltSign = -turn.AltSign;
                nextPath = swapped;
            }
            else
            {
                RefuseDirectionSwap(swapped, effects);
            }
        }
        if (!_pathing.IsPathLandable(track, abHeading, nextPath, ctx.Boundary, ctx.HeadlandLine, ctx.CurrentPosition, guidance.IsHeadingSameWay, turn.DistanceToHeadland, guidance.HowManyPathsAway))
        {
            effects.StatusMessage = _pathing.IsPathInsideCultivated(track, abHeading, nextPath, ctx.Boundary, ctx.HeadlandLine)
                ? _pathing.NoLandingMessage(track, abHeading, nextPath, ctx.Boundary, ctx.HeadlandLine, ctx.CurrentPosition,
                    guidance.IsHeadingSameWay, turn.DistanceToHeadland, guidance.HowManyPathsAway) ?? NoLandingFallback
                : "End of field reached";
            SoundCreationFailed(effects);
            return;
        }
        CreateTurnToPath(in ctx, track, abHeading, headingRadians, guidance, turn, effects, nextPath, "Alternative");
    }

    /// <summary>
    /// The side the first turn on a track goes: the way the work is. With a headland, the side
    /// whose next pass (<paramref name="skipRows"/> over) has at least the landing length in the
    /// area it encloses; null with no work area, or no such pass on either side. The turn line
    /// alone counts the passes in the headland band too, and the pass along the fence the operator
    /// started beside (Olival, T5: -7, all of it in the 16 m band) took the first turn there, then
    /// the end of the field. Where the work is, not whether a turn can land there from here (J8
    /// starts outside the field, the far turn line 295 m ahead, where no pass is landable yet),
    /// but a pass worth driving: the edge pass has a sliver in the work area (15 m of pass -15 on
    /// Olival, J20; J17), or lies in the headland band inside the turn line (J11, alternate skip),
    /// which made both sides count and the tie-break sent the first turn at the edge, where the
    /// end of the field would be said with the whole field undone.
    /// </summary>
    private bool? WorkSideForFirstTurn(in TickContext ctx, Models.Track.Track track, double abHeading,
        GuidanceWorkingState guidance, int skipRows)
    {
        if (ctx.WorkHeadlandLine is not { Count: >= 3 } work)
        {
            _logger.LogDebug("[YouTurn] First turn: no work area given (headland off or none)");
            return null;
        }
        var (workInside, workPositive) = _pathing.WouldNextLineBeInsideBoundary(
            track, abHeading, guidance, ctx.Boundary, work, skipRows, null,
            minInside: YouTurnPathingService.MinLandingLength);
        _logger.LogDebug("[YouTurn] First turn: the work area's side {Side} (a pass of {Min:F0} m or more there: {Inside})",
            workPositive ? "+" : "-", YouTurnPathingService.MinLandingLength, workInside);
        return workInside ? workPositive : null;
    }

    // After an alternative-skip turn: flip side and alternate the width, except every
    // (2W-1)th turn, which keeps the side (AgOpenGPS YouTurnTrigger).
    internal static void AdvanceAlternate(YouTurnWorkingState turn)
    {
        if (turn.AltSign == 0) return;
        if (--turn.AltTurnSkips == 0)
        {
            turn.AltTurnSkips = turn.AltBaseWidth * 2 - 1;
            return;
        }
        turn.AltSign = -turn.AltSign;
        turn.AltPrevBig = !turn.AltPrevBig;
        turn.AltWidth = turn.AltPrevBig ? turn.AltBaseWidth - 1 : turn.AltBaseWidth;
    }

    private void HandleNormalCreation(
        in TickContext ctx,
        Models.Track.Track track,
        double abHeading,
        Position currentPosition,
        double headingRadians,
        GuidanceWorkingState guidance,
        YouTurnWorkingState turn,
        YouTurnEffects effects)
    {
        bool? keepPositive = _lastStep != 0 && _lastStepTrack == track.Name ? _lastStep > 0 : null;
        var (nextLineInside, positiveDirection) = _pathing.WouldNextLineBeInsideBoundary(
            track, abHeading, guidance, ctx.Boundary, ctx.HeadlandLine, ctx.UTurnSkipRows, keepPositive, currentPosition, turn.DistanceToHeadland);
        // The first turn on a track goes the way the work is (WorkSideForFirstTurn); with no pass
        // in the work area on either side (a boundary curve's outer passes), the turn line decides.
        if (keepPositive is null && WorkSideForFirstTurn(in ctx, track, abHeading, guidance, ctx.UTurnSkipRows) is { } workSide)
            (nextLineInside, positiveDirection) = (true, workSide);

        _logger.LogDebug("[YouTurn] Creating turn? nextLineInside={Inside} positiveDir={Dir}", nextLineInside, positiveDirection);
        // The turns step one way across the field (#523). When that side has no pass left, the
        // turn back lands on the pass it came from, just worked: the field is done, as AgOpenGPS
        // ends it (the next pass out of bounds: FailCreate). Before the first turn on this track
        // the inside side is the way to go, and the operator's arrow still turns either way.
        // Skipped passes are filled with the alternative or ignore-worked modes. Only on the pass
        // the last turn landed on: moved to another pass, or the field opened again, the tractor
        // may start from this edge.
        bool steppedBack = false;
        if (nextLineInside && keepPositive is { } stepping && guidance.HowManyPathsAway == _lastStepPass
            && positiveDirection != stepping && turn.NextUTurnDirectionLeftOverride is null)
        {
            nextLineInside = false;
            steppedBack = true;
        }
        if (!nextLineInside)
        {
            // A pass inside the field somewhere, but with no room to land on at this end (a
            // corner pass, the far lobe of an hourglass): the operator takes over here too.
            // Stepped back, that is the next pass on the way the turns go: the pass just worked
            // has room but is no pass to go to, and the next one may still run on through the
            // field (field job J3, a narrowing lobe with 40 % of the field left), which is not
            // the end of the field.
            bool roomSomewhere = steppedBack
                ? _pathing.IsPathInsideCultivated(track, abHeading,
                    guidance.HowManyPathsAway + (keepPositive == true ? 1 : -1) * (ctx.UTurnSkipRows + 1), ctx.Boundary, ctx.HeadlandLine)
                : _pathing.WouldNextLineBeInsideBoundary(
                    track, abHeading, guidance, ctx.Boundary, ctx.HeadlandLine, ctx.UTurnSkipRows, keepPositive).isInside;
            _logger.LogDebug("[YouTurn] Next line would be outside boundary{Room} - stopping U-turns (headland {Dist:F1}m ahead of ({E:F1},{N:F1}) heading {Hdg:F0}°, zone {Zone})",
                roomSomewhere ? " at this end" : "", turn.DistanceToHeadland, currentPosition.Easting, currentPosition.Northing, currentPosition.Heading, turn.CurrentZone);
            effects.StatusMessage = roomSomewhere
                ? NoLandingMessageForNextPass(in ctx, track, abHeading, currentPosition, guidance, turn, keepPositive, steppedBack)
                : "End of field reached";
            SoundCreationFailed(effects);
            return;
        }

        _logger.LogDebug("[YouTurn] Creating turn path at {Dist:F1}m from headland", turn.DistanceToHeadland);
        // IsTurnLeft depends on which direction has cultivated area and the current heading.
        // positiveDirection ^ IsHeadingSameWay gives the correct turn direction.
        turn.IsTurnLeft = positiveDirection ^ guidance.IsHeadingSameWay;
        // The operator swapped the direction (the U-turn arrow, legacy FormGPS.SwapDirection):
        // turn the other way, when the pass on that side is inside the field.
        int pathsToMove = ctx.UTurnSkipRows + 1;
        int plannedPath = guidance.HowManyPathsAway + (positiveDirection ? pathsToMove : -pathsToMove);
        if (TakeDirectionSwap(turn, guidance, plannedPath))
        {
            int swapped = guidance.HowManyPathsAway + (positiveDirection ? -pathsToMove : pathsToMove);
            if (_pathing.IsPathLandable(track, abHeading, swapped, ctx.Boundary, ctx.HeadlandLine, currentPosition, guidance.IsHeadingSameWay, turn.DistanceToHeadland, guidance.HowManyPathsAway))
            {
                turn.IsTurnLeft = !turn.IsTurnLeft;
                _logger.LogDebug("[YouTurn] Direction swapped: turnLeft={Left}", turn.IsTurnLeft);
            }
            else
            {
                RefuseDirectionSwap(swapped, effects);
            }
        }
        turn.WasHeadingSameWayAtTurnStart = guidance.IsHeadingSameWay;

        _pathing.ComputeNextTrack(
            track, abHeading, guidance, turn,
            ctx.UTurnSkipRows, ctx.IsSkipWorkedMode, ctx.SelectedTrack);
        effects.SyncNextTrackToMap = true;
        effects.IsInYouTurnMapFlag = true;

        CreatePathAndSync(in ctx, track, headingRadians, abHeading, guidance, turn, effects);
    }

    /// <summary>
    /// Take the operator's direction swap (the U-turn arrow) for a turn planned onto
    /// <paramref name="plannedPath"/>, and clear it so it never reaches a later turn. True
    /// when the operator asked for the other side; the caller then picks a pass there.
    /// </summary>
    private static bool TakeDirectionSwap(YouTurnWorkingState turn, GuidanceWorkingState guidance, int plannedPath)
    {
        if (turn.NextUTurnDirectionLeftOverride is not { } overrideLeft) return false;
        turn.NextUTurnDirectionLeftOverride = null;
        turn.HeldDirectionLeft = overrideLeft;
        // Same rule as CreateTurnToPath: a higher pass number lies right of the AB heading.
        bool plannedLeft = (plannedPath > guidance.HowManyPathsAway) ^ guidance.IsHeadingSameWay;
        return overrideLeft != plannedLeft;
    }

    /// <summary>The swapped side has no pass inside the field: keep the planned turn.</summary>
    /// <summary>The missed-turn sound, once until a turn starts or U-turn is switched off (#570).</summary>
    private void SoundMissed(YouTurnEffects effects)
    {
        if (_missedSounded) return;
        _missedSounded = true;
        effects.TurnCreationFailedSound = true;
        effects.TellOperator = true;
    }

    /// <summary>U-turn switched off: the next missed or failed turn sounds again (AgOpenGPS
    /// resets turnTooCloseTrigger on the U-turn button).</summary>
    public void OnYouTurnSwitchedOff()
    {
        _missedSounded = _creationFailSounded = false;
        _failedEnd = null;
    }

    /// <summary>
    /// No turn can be made: the turn would not build, or there is no pass to turn onto (the end of
    /// the field, every pass worked). Sounds once until a turn is built or U-turn is switched off,
    /// as AgOpenGPS plays sndUTurnTooClose for every FailCreate, the next pass outside the field
    /// included. Before, the end of the field showed only a status line and the tractor drove into
    /// the headland in silence.
    /// </summary>
    private void SoundCreationFailed(YouTurnEffects effects)
    {
        if (_creationFailSounded) return;
        _creationFailSounded = true;
        effects.TurnCreationFailedSound = true;
        effects.TellOperator = true;
    }

    private void RefuseDirectionSwap(int swappedPath, YouTurnEffects effects)
    {
        _logger.LogDebug("[YouTurn] Direction swap refused: path {Path} is outside the field", swappedPath);
        effects.StatusMessage = "U-turn direction not changed: no pass on that side inside the field";
    }

    /// <summary>SPIKE: no turn onto the mode's pass. The planner's pass ahead (within three, with a turn on from it) is
    /// turned onto, and the operator is told which. True: a turn is planned, or its turns are still being looked for
    /// (nothing is said yet).</summary>
    private bool TurnAhead(in TickContext ctx, Models.Track.Track track, double abHeading, Position currentPosition,
        double headingRadians, GuidanceWorkingState guidance, YouTurnWorkingState turn, YouTurnEffects effects)
    {
        int here = guidance.HowManyPathsAway;
        int side = _lastStep != 0 && _lastStepTrack == track.Name ? Math.Sign(_lastStep) : 1;
        var (pass, waiting) = _creation._searchBuilder.PassAhead(track, currentPosition, here, guidance.IsHeadingSameWay, side,
            WorkedPasses(in ctx, track, guidance, turn),
            // The skip mode's passes only: the rows skipped stay skipped. The alternate mode works every pass.
            ctx.IsAlternateSkipMode ? 1 : ctx.UTurnSkipRows + 1);
        string? said = effects.StatusMessage; bool told = effects.TellOperator, sound = effects.TurnCreationFailedSound;
        if (pass is { } ahead)
        {
            AimTurnAt(track, abHeading, guidance, turn, effects, ahead, "Ahead");
            if (BuildTurnPath(in ctx, track, headingRadians, abHeading, guidance, turn, effects).Path != null)
            {
                effects.StatusMessage = $"No U-turn onto the next pass: turning onto pass {ahead} instead";
                effects.TellOperator = true; effects.TurnCreationFailedSound = false;
                return true;
            }
            effects.StatusMessage = said; effects.TellOperator = told; effects.TurnCreationFailedSound = sound;
            return false;
        }
        if (!waiting) return false;
        effects.StatusMessage = null; effects.TellOperator = false; effects.TurnCreationFailedSound = false;
        return true;
    }

    private void CreatePathAndSync(
        in TickContext ctx,
        Models.Track.Track track,
        double headingRadians,
        double abHeading,
        GuidanceWorkingState guidance,
        YouTurnWorkingState turn,
        YouTurnEffects effects)
    {
        var result = BuildTurnPath(in ctx, track, headingRadians, abHeading, guidance, turn, effects);
        if (result.Path == null) ReportNoTurn(result, effects);
    }

    /// <summary>
    /// Build the turn onto the pass the turn is aimed at (its side, width and next track) and,
    /// when it builds, take it as the planned turn. A turn that does not build changes nothing:
    /// <see cref="ReportNoTurn"/> tells the operator, unless the caller tries another pass first.
    /// </summary>
    private YouTurnCreationService.TurnPathResult BuildTurnPath(
        in TickContext ctx,
        Models.Track.Track track,
        double headingRadians,
        double abHeading,
        GuidanceWorkingState guidance,
        YouTurnWorkingState turn,
        YouTurnEffects effects)
    {
        var result = _creation.CreateTurnPath(
            ctx.CurrentPosition, track, headingRadians, abHeading,
            ctx.Boundary, ctx.HeadlandLine,
            guidance, turn,
            ctx.UTurnSkipRows, ctx.HeadlandCalculatedWidth, ctx.HeadlandDistance);
        if (result.Path == null) return result;
        if (TurnLanding.PastLineEnd(result.Path, turn.NextTrack))
        {
            // The turn would hand over past the end of the line it is for: no turn (#694).
            _logger.LogDebug("[YouTurn] The turn would land past the end of pass {Next}'s line - no turn", turn.PlannedNextPath);
            return result with { Path = null, LandsPastLineEnd = true };
        }
        _creationFailSounded = false;
        _approachAlarmed = false;

        turn.TurnPath = result.Path;
        turn.ArcStart = result.ArcStart;
        turn.YouTurnCounter = 0;
        double startsInside = TurnStartInsideHeadlandLine(result.ArcStart, ctx.WorkHeadlandLine);
        if (startsInside > NarrowHeadlandToleranceM && effects.StatusMessage == null)
            effects.StatusMessage = HeadlandTooNarrowMessage(startsInside);
        else if (!result.UsedFallback && effects.StatusMessage == null)
            effects.StatusMessage = $"YouTurn path created ({result.Path.Count} points)";
        effects.SyncTurnPathToMap = true;
        return result;
    }

    /// <summary>A pass in the field but no room to land a turn on it at this end, when the reason
    /// can't be measured (it always can where a turn is refused for room).</summary>
    private const string NoLandingFallback = "No U-turn onto the next pass at this end - take over manually at the end of this pass";

    /// <summary>
    /// Why the turn at this end has no pass to land on, when there is a pass in the field (the
    /// normal mode): the next pass on the side the turns go, stepped back or not, else the side
    /// inside the field (both: the tie-break of <see cref="YouTurnPathingService.WouldNextLineBeInsideBoundary"/>),
    /// with what it lacks (<see cref="YouTurnPathingService.NoLandingMessage(Models.Track.Track, double, int, Boundary?, IReadOnlyList{Vec3}?, Position, bool, double, int?)"/>).
    /// </summary>
    private string NoLandingMessageForNextPass(in TickContext ctx, Models.Track.Track track, double abHeading, Position position,
        GuidanceWorkingState guidance, YouTurnWorkingState turn, bool? keepPositive, bool steppedBack)
    {
        int step = ctx.UTurnSkipRows + 1, here = guidance.HowManyPathsAway;
        int pass;
        if (steppedBack) pass = here + (keepPositive == true ? step : -step);
        else
        {
            bool pos = _pathing.IsPathInsideCultivated(track, abHeading, here + step, ctx.Boundary, ctx.HeadlandLine);
            bool neg = _pathing.IsPathInsideCultivated(track, abHeading, here - step, ctx.Boundary, ctx.HeadlandLine);
            bool positive = pos && neg ? keepPositive ?? here > 0 : pos;
            pass = here + (positive ? step : -step);
        }
        return _pathing.NoLandingMessage(track, abHeading, pass, ctx.Boundary, ctx.HeadlandLine, position,
            guidance.IsHeadingSameWay, turn.DistanceToHeadland, here) ?? NoLandingFallback;
    }

    /// <summary>No turn built: say why, and sound once (<see cref="SoundCreationFailed"/>).</summary>
    private void ReportNoTurn(YouTurnCreationService.TurnPathResult result, YouTurnEffects effects)
    {
        // SPIKE: the search planner's own reason.
        // It goes before "direction not changed": the operator's side was refused because no turn was found there, and
        // with none on the other side either that line was all the operator was told.
        if (result.Reason is { } reason && (effects.StatusMessage == null || effects.StatusMessage.StartsWith("U-turn direction not changed")))
            effects.StatusMessage = $"No U-turn onto the next pass: {reason} - take over manually at the end of this pass";
        if (result.ClearanceBlocked && effects.StatusMessage == null)
            effects.StatusMessage = "U-turn blocked: implement would swing into a hard boundary — take over manually.";
        // A turn built (the fallback too) that would hand over past the end of the next pass's line.
        if (result.LandsPastLineEnd && effects.StatusMessage == null)
            effects.StatusMessage = "No U-turn: the next pass ends before this end - take over manually";
        // No real turn fits and the fallback would leave the field (#692): the pass is driven to its
        // end with no turn, so the operator is told, not only sounded at. When the planner tried
        // every start along the pass and the arc always fell outside the turn line, the geometry
        // is what refuses (a pass next to a fence that runs along it: an 8 m radius onto an 8 m
        // pass needs 2 m on the fence side, which a tractor 4 m from the fence with the U-turn
        // distance at 2 m hasn't got; AgOpenGPS can't turn there either), and the operator is told
        // by how much, so a smaller U-turn distance from boundary or a hand turn is the choice.
        if (result.Path == null && result.UsedFallback && effects.StatusMessage == null)
            effects.StatusMessage = result.OutsideTurnLineBy is double by
                ? NoTurnFitsMessage(by, _configStore.Guidance.UTurnDistanceFromBoundary)
                : "No U-turn fits inside the boundary at this end - take over manually";
        SoundCreationFailed(effects);
    }

    /// <summary>The operator's message when no arc of this radius fits inside the turn line at
    /// this end: the geometry refuses the turn, and this says by how much.</summary>
    public static string NoTurnFitsMessage(double outsideBy, double distanceFromBoundary) => string.Format(CultureInfo.InvariantCulture,
        "No U-turn fits inside the boundary at this end: the closest would come {0:0.0} m nearer the boundary than the U-turn distance of {1:0.0} m allows - take over manually",
        Math.Max(outsideBy, 0.1), distanceFromBoundary);

    /// <summary>Less than this inside the headland line is the turn line's own rounding.</summary>
    private const double NarrowHeadlandToleranceM = 0.5;

    /// <summary>
    /// The operator's warning for a turn that leaves its pass before the headland line: the
    /// headland is narrower than the turn needs at this radius and pass spacing, so the turn,
    /// moved in to stay inside the turn line (as AgOpenGPS), starts in the cultivated area with
    /// the sections still on: a wedge of the pass end is left unsprayed and the other side is
    /// sprayed twice (field job scenarios: a 16 m headland, an 8 m radius on 8 m passes, the
    /// turn starting 4.6 m inside).
    /// </summary>
    public static string HeadlandTooNarrowMessage(double insideM) => string.Format(CultureInfo.InvariantCulture,
        "Headland too narrow for this U-turn: it leaves the pass {0:0.0} m before the headland line, still working. Widen the headland or reduce the U-turn radius.", insideM);

    /// <summary>How far inside the headland line (in the cultivated area) the turn leaves its
    /// pass: the arc's start, before the entry leg. 0 when it starts in the headland or there
    /// is no headland line.</summary>
    public static double TurnStartInsideHeadlandLine(Vec3? arcStart, IReadOnlyList<Vec3>? headlandLine)
    {
        if (arcStart is not { } a || headlandLine == null || headlandLine.Count < 3) return 0;
        if (!GeometryMath.IsPointInPolygon(headlandLine, a)) return 0;
        double best = double.MaxValue;
        for (int i = 0, j = headlandLine.Count - 1; i < headlandLine.Count; j = i++)
        {
            var p = headlandLine[j]; var q = headlandLine[i];
            double dx = q.Easting - p.Easting, dy = q.Northing - p.Northing, l2 = dx * dx + dy * dy;
            double t = l2 < 1e-12 ? 0 : Math.Clamp(((a.Easting - p.Easting) * dx + (a.Northing - p.Northing) * dy) / l2, 0, 1);
            double ex = p.Easting + t * dx - a.Easting, ey = p.Northing + t * dy - a.Northing;
            best = Math.Min(best, ex * ex + ey * ey);
        }
        return Math.Sqrt(best);
    }

    private void CompleteTurn(
        in TickContext ctx,
        GuidanceWorkingState guidance,
        YouTurnWorkingState turn,
        YouTurnEffects effects)
    {
        // Guard against double-call (turn completion can fire from both Tick and
        // eventual pipeline guidance completion).
        if (!turn.IsExecuting)
        {
            _logger.LogDebug("[YouTurn] CompleteTurn called but not in turn - ignoring");
            return;
        }

        var config = _configStore;
        int passBefore = guidance.HowManyPathsAway;

        if (turn.ReturnPassTargetPath.HasValue)
        {
            _logger.LogDebug("[YouTurn] Turn complete! Jumping to path {Target} (was {Cur})",
                turn.ReturnPassTargetPath.Value, guidance.HowManyPathsAway);
            guidance.HowManyPathsAway = turn.ReturnPassTargetPath.Value;
            turn.ReturnPassTargetPath = null;
            if (ctx.IsAlternateSkipMode) AdvanceAlternate(turn);
            else if (ctx.SelectedTrack != null)
            {
                // On to the pass the turn landed on. A swapped turn (the U-turn arrow) left the
                // planned order: the next turn plans the snake again from this pass, as a skip
                // change does (#410).
                _pathing.AdvanceSnakeSequence(turn, guidance.HowManyPathsAway,
                    WorkedPasses(in ctx, ctx.SelectedTrack, guidance, turn));
                _coveredPasses.Clear(); // decided again for the next turn
            }
        }
        else if (turn.PlannedNextPath is { } planned)
        {
            // Onto the pass the turn was built to reach. The skip may have changed while the
            // turn was driven; that applies from the next turn on (#585). AgOpenGPS lands there
            // too: it moves to the next pass when the turn starts (YouTurnTrigger).
            _logger.LogDebug("[YouTurn] Turn complete! Onto the planned path {Target} (was {Cur})",
                planned, guidance.HowManyPathsAway);
            guidance.HowManyPathsAway = planned;
        }
        else
        {
            int pathsToMove = ctx.UTurnSkipRows + 1;

            // WasHeadingSameWayAtTurnStart was saved at turn creation — IsHeadingSameWay has
            // since flipped (we just finished a 180° turn), so we need the pre-turn value.
            // CreateOffsetCurve offsets RIGHT of heading (positive perpAngle in the
            // Sin/Cos coordinate system). So positive pass = right of AB heading.
            // Turn left while heading same way = next pass is LEFT of heading = negative offset.
            bool positiveOffset = turn.IsTurnLeft ^ turn.WasHeadingSameWayAtTurnStart;

            if (ctx.IsSkipWorkedMode && ctx.SelectedTrack != null)
            {
                pathsToMove = _pathing.GetNextUnworkedPathSkip(
                    ctx.SelectedTrack, guidance.HowManyPathsAway, positiveOffset, pathsToMove);
            }

            int offsetChange = positiveOffset ? pathsToMove : -pathsToMove;
            guidance.HowManyPathsAway += offsetChange;

            _logger.LogDebug("[YouTurn] Turn complete! Normal: offset {Sign} by {Change}",
                positiveOffset ? "positive" : "negative", offsetChange);
        }

        _lastStep = Math.Sign(guidance.HowManyPathsAway - passBefore);
        _lastStepTrack = ctx.SelectedTrack?.Name;
        _lastStepPass = guidance.HowManyPathsAway;

        double widthMinusOverlap = config.ActualToolWidth - config.Tool.Overlap;
        _logger.LogDebug("[YouTurn] Now on path {Path} ({Off:F1}m from reference)",
            guidance.HowManyPathsAway, widthMinusOverlap * guidance.HowManyPathsAway);

        turn.LastTurnWasLeft = turn.IsTurnLeft;
        turn.PlannedNextPath = null;
        ForgetDirectionChoice(turn);
        turn.HasCompletedFirstTurn = true;
        turn.IsTriggered = false;
        turn.IsExecuting = false;
        turn.TurnPath = null;
        turn.NextTrack = null;
        // Keep counter high so the next turn creation window opens immediately.
        turn.YouTurnCounter = 10;

        effects.SyncTurnPathToMap = true;
        effects.SyncNextTrackToMap = true;
        effects.IsInYouTurnMapFlag = false;
        effects.TurnCompleted = true;
        effects.StatusMessage = $"Following path {guidance.HowManyPathsAway} ({widthMinusOverlap * Math.Abs(guidance.HowManyPathsAway):F1}m offset)";
    }

    // The pass the tractor is on, as the turn builder walks it (YouTurnCreationService.PassForTurn),
    // and its end ahead (PassEnds.Find: the one definition of where a pass ends), kept until the
    // pass, the way along it, the track or the field changes; the end is searched again only once
    // the tractor is past it. A cycle then costs a nearest-point search along the pass and no
    // polygon work (the hot-path budgets). This replaced a straight ray along the heading to the
    // nearest turn-line edge, which on a curve left the field early on the outside of a bend while
    // the pass ran on (field job J10), and on an AB line found the entry crossing driven in over.
    private sealed class PassAhead
    {
        public Models.Track.Track? Track;
        public double Offset;
        public bool SameWay;
        public Boundary? Boundary;
        public IReadOnlyList<Vec3>? TurnLine;
        public long FieldStamp;
        public RigReach Rig;
        public List<Vec3> Points = new();
        public PassEnd? End;
        public int SearchedFrom = -1;
    }
    private readonly PassAhead _passAhead = new();

    /// <summary>
    /// Metres along the pass from <paramref name="passPoint"/> to where the pass leaves the turn
    /// area ahead; <see cref="double.MaxValue"/> when it doesn't (past the last crossing).
    /// </summary>
    private double DistanceToPassEnd(in TickContext ctx, Models.Track.Track track, GuidanceWorkingState guidance,
        Position passPoint, bool headingSameWay)
    {
        var turnLine = ctx.HeadlandLine!;
        if (turnLine.Count < 3) return double.MaxValue;
        // SPIKE: with the search planner the end of the pass is the pass table's, the same end the turn is planned from.
        if (_creation._searchBuilder.Observe(track, ctx.Boundary, guidance, _configStore)
            && _creation._searchBuilder.DistanceToEnd(track, passPoint, guidance.HowManyPathsAway, headingSameWay) is { } toEnd)
            return toEnd;
        // The pass is where the tool runs (passPoint: the pivot moved by the tool offset), not the
        // line the pivot steers: on the edge pass with a side-shift mower the pivot's line runs in
        // the headland the whole way and has no end (field job J12).
        double width = _configStore.ActualToolWidth - _configStore.Tool.Overlap;
        double offset = Models.Track.PassGeometry.Offset(track, guidance.HowManyPathsAway, width, guidance.NudgeOffset);
        long stamp = SnakeFieldStamp(ctx.Boundary, turnLine);
        // The fence, for a stretch outside the turn line that is driven through; asked only at a point
        // outside the turn line, and the end is kept, so not on the cycle. Beside a hard fence the
        // rig must fit along the stretch (PassEnds.RigFits): how far it reaches either side of this
        // line, the implement's own (PassEnds.RigSides), is part of what the end was found for,
        // nothing with a soft fence.
        var fence = ctx.Boundary?.OuterBoundary is { IsValid: true } f ? f : null;
        var rig = fence is { IsHard: true } ? PassEnds.RigSides(_configStore, onToolLine: true) : default;
        var p = _passAhead;
        if (!ReferenceEquals(track, p.Track) || offset != p.Offset || headingSameWay != p.SameWay
            || !ReferenceEquals(ctx.Boundary, p.Boundary) || !ReferenceEquals(turnLine, p.TurnLine) || stamp != p.FieldStamp
            || rig != p.Rig)
        {
            p.Track = track;
            p.Offset = offset;
            p.SameWay = headingSameWay;
            p.Boundary = ctx.Boundary;
            p.TurnLine = turnLine;
            p.FieldStamp = stamp;
            p.Rig = rig;
            var outer = ctx.Boundary?.OuterBoundary;
            p.Points = outer != null && outer.IsValid
                ? YouTurnCreationService.PassForTurn(track, outer.Points, offset).Pass
                : YouTurnCreationService.PassForTurn(track, turnLine, offset).Pass;
            p.End = null;
            p.SearchedFrom = -1;
        }
        if (p.Points.Count < 2) return double.MaxValue;

        int near = PassEnds.NearestIndex(p.Points, passPoint.Easting, passPoint.Northing);
        int step = headingSameWay ? 1 : -1;
        Func<Vec3, bool>? insideField = fence == null ? null : q => fence.IsPointInside(q.Easting, q.Northing);
        void Search(int from)
        {
            p.End = PassEnds.Find(p.Points, from, headingSameWay, q => _headlandIndex.Contains(turnLine, q.Easting, q.Northing), turnLine, insideField,
                m => _logger.LogDebug("[YouTurn] Pass {Pass}: {What}", guidance.HowManyPathsAway, m), PassEnds.RigFits(fence, rig));
            p.SearchedFrom = from;
            if (p.End is { } e)
                _logger.LogDebug("[YouTurn] End of pass {Pass} ahead at ({E:F1},{N:F1}), point {Idx} of {Count}, from point {From}",
                    guidance.HowManyPathsAway, e.Crossing.Easting, e.Crossing.Northing, e.OutsideIndex, p.Points.Count, from);
            else
                _logger.LogDebug("[YouTurn] Pass {Pass} does not leave the turn area ahead of point {From} of {Count}",
                    guidance.HowManyPathsAway, from, p.Points.Count);
        }
        // The end found is kept while the tractor is before it; once past it (over the crossing,
        // as the straight ray then found nothing ahead), the next end on from there, if any.
        for (int tries = 0; tries < 3; tries++)
        {
            if (p.End is { } end)
            {
                if ((end.InsideIndex - near) * step >= 0)
                {
                    double d = PassEnds.DistanceAlong(p.Points, near, headingSameWay, passPoint.Easting, passPoint.Northing, end);
                    if (d >= 0) return d;
                    Search(end.OutsideIndex); // just over the crossing, nearest to the point before it
                }
                else
                    Search(near);
            }
            else
            {
                if (p.SearchedFrom >= 0 && (near - p.SearchedFrom) * step >= 0) return double.MaxValue;
                Search(near);
            }
        }
        return double.MaxValue;
    }

    private TractorZone DetermineZone(
        double easting,
        double northing,
        Boundary? boundary,
        IReadOnlyList<Vec3>? headlandLine)
    {
        // Cultivated area (inside the headland) — most common case, check first.
        if (headlandLine != null && headlandLine.Count >= 3)
        {
            if (_headlandIndex.Contains(headlandLine, easting, northing))
                return TractorZone.InCultivatedArea;
        }

        if (boundary?.OuterBoundary != null && boundary.OuterBoundary.IsValid)
        {
            if (boundary.OuterBoundary.IsPointInside(easting, northing))
                return TractorZone.InHeadland;
        }

        return TractorZone.OutsideBoundary;
    }
}

/// <summary>
/// Side effects emitted by the <see cref="YouTurnStateMachine"/>. The caller applies
/// these after state mutation: syncs the map service, resets guidance state when a
/// turn completes, and updates the UI status message.
/// </summary>
public sealed class YouTurnEffects
{
    /// <summary>Set when a user-visible status message should be raised.</summary>
    public string? StatusMessage { get; set; }

    /// <summary>True when the caller should push <c>YouTurnState.TurnPath</c> to the map.</summary>
    public bool SyncTurnPathToMap { get; set; }

    /// <summary>True when the caller should push <c>YouTurnState.NextTrack</c> to the map.</summary>
    public bool SyncNextTrackToMap { get; set; }

    /// <summary>
    /// When non-null, the caller should toggle the map's "in YouTurn" flag. This is the
    /// cyan-line / dotted-current-line render flag; it's independent of
    /// <c>YouTurnState.IsExecuting</c> — the map shows it from the moment a next track
    /// is drafted, and clears on completion.
    /// </summary>
    public bool? IsInYouTurnMapFlag { get; set; }

    /// <summary>
    /// True when a turn just completed. The caller should clear its
    /// TrackGuidanceState cache and re-sync the pipeline so guidance targets
    /// the newly-offset track from the start.
    /// </summary>
    public bool TurnCompleted { get; set; }

    /// <summary>U-turn sound (AgOpenGPS isTurnSoundOn, #110): the turn couldn't be created
    /// (sndUTurnTooClose), once per failure run.</summary>
    public bool TurnCreationFailedSound { get; set; }

    /// <summary>U-turn sound: 18–20 m before the turn starts (AgOpenGPS sndBoundaryAlarm).</summary>
    public bool ApproachAlarmSound { get; set; }

    /// <summary>
    /// True when the operator must see <see cref="StatusMessage"/>: a manual U-turn that was
    /// refused, and a turn that could not be made or was missed, once, with its sound. The status
    /// message alone is not sent to the web client, so a refused press did nothing at all on the
    /// screen and a turn that failed only sounded.
    /// </summary>
    public bool TellOperator { get; set; }
}
