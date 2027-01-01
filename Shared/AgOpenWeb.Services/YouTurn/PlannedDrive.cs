// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.YouTurn;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.YouTurn.Planner;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>
/// What the drive is given of the search planner (Plans/UTURN_PLANNER_BUILD_PLAN.md, 2.3), by the GPS
/// cycle's link to it: the planner made for this fix's field and track, where the tractor is on its
/// stretch, the stretches worked, and the questions put to the planner.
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
    /// <summary>A turn driven to its end, which left <paramref name="from"/> at <paramref name="leftAt"/>: the end of the
    /// stretch it left unworked, metres (0: none to tell).</summary>
    double TurnDriven(StretchId from, Along way, double leftAt, NextStretch landedOn);
    PlannerQuestion Ask(TurnRequest request);
    PlannerQuestion AskManual(ManualTurnRequest request);
    PlannerQuestion<FirstSide> AskFirstSide(StretchId on, Along way, TurnMode mode);
    /// <summary>The mode driven and the pass the tractor is on: what the planner's table of turns is filled for.</summary>
    void FillAround(TurnMode mode, int pass);
    /// <summary>For an end with no turn (asked by its first candidate): which of the operator's settings would give it
    /// one, when the planner has worked that out (<see cref="TurnTable.HelpFor"/>).</summary>
    TurnHelp? HelpFor(StretchId from, Along way, StretchId to, Along landWay);
    /// <summary>For one turn asked and refused: which of the operator's settings would give it, asked of the
    /// planner's worker (<see cref="TurnTable.HelpFor(TurnRequest, CancellationToken)"/>).</summary>
    PlannerQuestion<TurnHelpFound> AskHelp(TurnRequest request);
    void CallOff();
}

/// <summary>Where the planner's drive is, this fix (<see cref="PlannedDrive"/>): exactly one of these.</summary>
internal enum PlannedDriveState
{
    /// <summary>No track to turn on, or the U-turn switched off or without a turn line, and no turn of the button's.</summary>
    Off,
    /// <summary>The planner is being made, or could not be.</summary>
    NoPlanner,
    /// <summary>AutoSteer is off: the operator drives. With U-turns on the turn at the end ahead is shown, not taken (#702).</summary>
    ByHand,
    /// <summary>Before a stretch, the pass in the field to it: before a pass's first, or in a gap it stays in the field through.</summary>
    DrivingIn,
    /// <summary>On a stretch: its end is asking, has a turn, has none, or the field is done (<see cref="PlannedDrive.End"/>).</summary>
    OnStretch,
    /// <summary>Past the end of a stretch: past the pass's last, or in a gap the pass leaves the field in.</summary>
    PastEnd,
    /// <summary>On a pass with no stretch.</summary>
    OnNoStretch,
    /// <summary>A turn is being driven.</summary>
    Turning,
    /// <summary>A manual turn is asked of the planner and not yet answered.</summary>
    ManualAsked,
}

/// <summary>What is known of the end kept (<see cref="PlannedDrive.End"/>).</summary>
internal enum EndOutcome
{
    /// <summary>Its candidates are being asked.</summary>
    Asking,
    /// <summary>A turn was found and is planned.</summary>
    Turn,
    /// <summary>No turn, and the operator was told why.</summary>
    NoTurn,
    /// <summary>Nothing left to turn onto: the field is done.</summary>
    FieldDone,
}

/// <summary>
/// The drive with the search planner (Plans/UTURN_PLANNER_WIRING_PLAN.md, section 3): the automatic U-turn
/// and the manual one, in place of <see cref="YouTurnStateMachine"/> when the planner is switched on. The
/// turn comes from the planner, in every mode by the same questions: where this stretch ends (the link's
/// place), which stretch comes next (<see cref="ITurnPlanner.Next"/>, with the stretches worked and the side
/// the work goes), and a turn onto each candidate, all put to the planner's worker at once; the first in order
/// with a turn is the turn. With none, the operator is told why, once.
/// <para><b>When an end is asked.</b> As the tractor comes onto its stretch: when AutoSteer is engaged on it, and
/// for the stretch a turn lands on, when that turn is taken (<see cref="AskAhead"/>): the landing is known then,
/// and the search has the time the turn takes to drive. Asked only at the landing, a turn that must leave its pass
/// a few metres on was answered after the tractor had passed it (at 18 km/h, 5 m a second). What is asked early is
/// only searched early: the end is asked at the landing as it always was, of the stretches worked then, and takes
/// the answers already there.</para>
/// <para><b>The answers are mostly there already.</b> The planner keeps the turns of its stretch ends and fills
/// them in ahead, nearest the tractor first (<see cref="TurnTable"/>); the drive says each fix which mode is
/// driven and which pass the tractor is on, on AutoSteer or by hand (<see cref="IPlannerView.FillAround"/>). A
/// turn the table has is answered on the fix it is asked. A turn taken is kept: a better one found later for the
/// same end is for the next time that end is asked.</para>
/// <para><b>Each fix</b> (<see cref="Tick"/>) the drive is in one <see cref="PlannedDriveState"/>, worked out
/// from the fix's inputs (AutoSteer, the switches, the planner, the place on the pass, the way) and from what
/// it keeps: the end ahead (<see cref="EndAhead"/>), the turn planned or driven (<see cref="PlannedTurn"/>), the
/// stretch the last turn landed on while the tractor is still coming onto it (<see cref="Landed"/>), a manual
/// turn asked, the side the work goes, and what was last told of the place.</para>
/// <para><b>By hand</b> (AutoSteer off, U-turns on) the same look ahead runs, so the turn at the end ahead is on
/// the map with its alarm, as AgOpenGPS plans its turns whether AutoSteer is on or not (#702). Nothing is triggered
/// and nothing told: AutoSteer off is how a turn is stopped, and an end with no turn is told from the fix AutoSteer
/// is engaged.</para>
/// <para><b>Told once.</b> An end is told when its outcome is set: once for the end kept, and the end is
/// dropped (so told again) when AutoSteer goes off. A place (past an end, driving in where the pass leaves the
/// field, on a pass with no stretch) is told when it is another than the place before, and forgotten on a
/// stretch and when AutoSteer goes off.</para>
/// <para><b>What others change</b> reaches the drive as calls from <see cref="Pipeline.UTurnStep"/>:
/// <see cref="TurnDropped"/> (the turn cleared or a planned one discarded: AutoSteer off, a lateral move, a
/// nudge, the skip changed), <see cref="SwitchedOff"/>, <see cref="Forget"/> (another track) and
/// <see cref="CompleteFromGuidance"/>. The operator's arrow is taken from the working state, where the cycle
/// puts it (<see cref="YouTurnWorkingState.NextUTurnDirectionLeftOverride"/>).</para>
/// <para><b>What others read</b> is written to the working state from the drive's turn at the end of each
/// call (<see cref="Publish"/>): the path, triggered and executing, the side, the next track and the pass it
/// lands on. The drive does not read them back.</para>
/// <para><b>Thread.</b> The GPS cycle's worker only; its state is its own.</para>
/// </summary>
internal sealed class PlannedDrive
{
    // Aligned with the pass within this (forward or reverse), radians: 20 degrees, as the present method's.
    private static readonly double AlignmentTolerance = Math.PI / 9;

    /// <summary>The end kept, the one ahead of the tractor: the stretch and the way it is driven, the planner asked,
    /// its candidates and the question put for each.</summary>
    private sealed class EndAhead(ITurnPlanner planner, StretchId from, Along way)
    {
        public ITurnPlanner Planner { get; } = planner;
        public StretchId From { get; } = from;
        public Along Way { get; } = way;
        public EndOutcome Outcome = EndOutcome.Asking;
        public IReadOnlyList<NextStretch>? Candidates;
        /// <summary>The question put for each candidate; null for one not asked (yet, or again).</summary>
        public PlannerQuestion?[]? Questions;
        /// <summary>The first candidate not yet refused.</summary>
        public int Index;
        /// <summary>The candidates before <see cref="Index"/> refused for want of poses and asked again with the deep
        /// round's (<see cref="AskDeeper"/>), in order: the ones after are looked at meanwhile, and a turn found by one
        /// of these takes the place of theirs while there is time (<see cref="TakeDeeper"/>).</summary>
        public readonly List<(int Index, PlannerQuestion Question)> Deeper = new();
        public PlannerQuestion<FirstSide>? Side;
        public TurnRefusal? FirstRefusal;
        /// <summary>The shortest of the turns refused only for Max Turn Length, if any was.</summary>
        public TurnRefusal? TooLong;
        /// <summary>What the operator is told when no candidate has a turn: a turn refused only for Max Turn Length
        /// is said as that, the shortest one, so the operator raises the setting or drives there; else the reason for
        /// the nearest candidate.</summary>
        public TurnRefusal? Why => TooLong ?? FirstRefusal;

        public void CallOff()
        {
            CallOffFrom(0);
            Side?.CallOff();
            Side = null;
        }

        /// <summary>The candidates from this one on are no longer asked about.</summary>
        public void CallOffFrom(int index)
        {
            if (Questions == null) return;
            for (int i = index; i < Questions.Length; i++)
            {
                Questions[i]?.CallOff();
                Questions[i] = null;
            }
        }
    }

    /// <summary>The turn planned or driven: its path, where it comes from and lands, and what the working state
    /// shows of it.</summary>
    private sealed class PlannedTurn(List<Vec3> path, NextStretch onto, double leavesAt, double landsAt)
    {
        /// <summary>The planner that made it, and so the field, the implement and the settings it was made for.</summary>
        public ITurnPlanner? MadeBy { get; init; }
        public List<Vec3> Path { get; } = path;
        public NextStretch Onto { get; } = onto;
        public double LeavesAt { get; } = leavesAt;
        /// <summary>Where its path ends on the pass it lands on, metres along that pass.</summary>
        public double LandsAt { get; } = landsAt;
        /// <summary>The stretch it leaves and the way; null for a manual turn, which leaves from where the tractor was.</summary>
        public (StretchId Stretch, Along Way)? From;
        /// <summary>Triggered: the tractor is on it.</summary>
        public bool Driven;
        /// <summary>How far along the path the tractor has come: the index of its nearest point.</summary>
        public int Progress;
        /// <summary>Its ends against the headland line, when one of them is in the cultivated area (<see cref="NarrowHeadland"/>).</summary>
        public OperatorText? Narrow;
        public bool ApproachAlarmed;
        /// <summary>The operator has been told the end it leads to has no turn (<see cref="TellAhead"/>).</summary>
        public bool NextTold;
        /// <summary>The end it leads to has been asked (<see cref="AskAhead"/>).</summary>
        public bool NextAsked;
        public bool IsTurnLeft, WasHeadingSameWay;
        public double NextTrackTurnOffset;
        public Models.Track.Track? NextTrack;
    }

    /// <summary>A manual turn asked of the planner and not yet answered: the button pressed, the pass and the way it
    /// was asked from, the side it goes, and how many times it has been asked.</summary>
    private sealed class ManualAsk(bool left, int pass, Along way, int across)
    {
        public bool Left { get; } = left;
        public int Pass { get; } = pass;
        public Along Way { get; } = way;
        public int Across { get; } = across;
        public int Asks;
        public PlannerQuestion? Question;
    }

    private enum ToldKind { None, Past, Before, NoStretch }

    /// <summary>A place the operator is told of: past the end of a stretch, before a pass's first, or on a pass with none.</summary>
    private readonly record struct ToldPlace(ToldKind Kind, int Pass, int Stretch, Along Way);

    private readonly ConfigurationStore _config;
    private readonly ILogger _logger;
    private readonly PolygonIndexCache _headlandIndex = new(); // the zone test, every fix

    private EndAhead? _end;
    // The last fix was by hand with the turn ahead shown (#702), and what that look ahead may do, kept between
    // fixes so none is made per fix.
    private bool _shownByHand;
    // This call of Automatic is the look ahead by hand: nothing is triggered.
    private bool _byHand;
    // The side the work goes was measured for an end looked at by hand: it is that end's, and measured again for
    // another (on AutoSteer the side is measured once, where the work starts; by hand the operator is still on the
    // way there).
    private bool _sideByHand;
    private readonly YouTurnEffects _handEffects = new();
    private PlannedTurn? _turn;
    private ManualAsk? _manual;
    // The place last looked at and told of, if it was one to tell.
    private ToldPlace _place;
    // In the gap last looked at, the pass leaves the field before the stretch ahead.
    private bool _placeLeaves;
    // The side the work goes (+1 to higher passes, -1 lower): the first turn's side, the operator's arrow, and in the
    // normal order the side of the last turn driven (SideFollows).
    private int _across;
    private int _turnsMade;
    // The stretch the turn just driven landed on, the way it is driven and where: the turn says them until the
    // tractor is on that stretch and aligned with it (the follower cuts the turn's last bend, and the tractor is
    // still coming round when the turn completes).
    private (NextStretch Onto, double At)? _landed;
    // A turn driven to its end and not yet told to the stretches worked (the guidance completed it).
    private (StretchId From, Along Way, double LeftAt, NextStretch Onto)? _drove;
    // The end of a pass a turn left unworked, not yet told (#1113): told on the first fix with nothing else to tell.
    private OperatorText? _leftUntold;
    // A turn that leaves its pass before the headland line or comes onto the next one after it, not yet told
    // (#1344): told as the pass end's is. Once for a set-up: the headland line, the radius and the distance from
    // the boundary it was told for.
    private OperatorText? _narrowUntold;
    private (IReadOnlyList<Vec3>? Line, double Radius, double FromBoundary) _narrowToldFor;
    // The line where the work ends, as this fix has it: null with the headland off or none.
    private IReadOnlyList<Vec3>? _workHeadland;
    // The field's boundary, as this fix has it.
    private Boundary? _fieldBoundary;
    // Asked as a turn was taken, of the end it leads to: each question, for that end to take when it is asked.
    private readonly List<(TurnRequest Request, PlannerQuestion Question)> _early = new();
    // A pass passed over for one further on (#1084): why its turn was refused, and the question of which setting
    // would have given it. The operator is told when that is answered.
    private (TurnRefusal? Why, PlannerQuestion<TurnHelpFound> Help)? _passedOver;

    public PlannedDrive(ConfigurationStore config, ILogger logger)
    {
        _config = config;
        _logger = logger;
    }

    /// <summary>Where the drive was at the end of the last fix.</summary>
    public PlannedDriveState State { get; private set; }

    /// <summary>What is known of the end kept; null with none.</summary>
    public EndOutcome? End => _end?.Outcome;

    /// <summary>A turn of the drive's is being driven.</summary>
    public bool Turning => _turn is { Driven: true };

    /// <summary>A turn AutoSteer off stopped is kept, to be taken up again (<see cref="TurnStopped"/>).</summary>
    public bool TurnKept => _stopped != null;

    /// <summary>The stretch the turn just driven landed on, while the turn still says where the tractor is and the
    /// way it drives; null once the tractor is on that stretch and aligned with it.</summary>
    public NextStretch? Landed => _landed?.Onto;

    /// <summary>A manual turn has been asked of the planner and its answer has not come.</summary>
    public bool ManualAsked => _manual != null;

    /// <summary>The side the work goes, 0 before the first turn on this track.</summary>
    public int Across => _across;

    // ── What others change ────────────────────────────────────────────────────────────────────────

    /// <summary>Another track (or none): everything kept was the old track's.</summary>
    public void Forget(YouTurnWorkingState turn)
    {
        CallOffManual();
        DropEarly();
        DropPassedOver();
        _end?.CallOff();
        _end = null;
        _turn = null;
        _stopped = null;
        _landed = null;
        _drove = null;
        _leftUntold = null;
        _narrowUntold = null;
        _place = default;
        _across = 0;
        _sideByHand = false;
        _turnsMade = 0;
        Publish(turn);
    }

    /// <summary>The turn was cleared, or a planned one discarded, from outside the drive (AutoSteer off, a lateral
    /// move, a nudge, the skip changed): its end is planned again.</summary>
    public void TurnDropped(YouTurnWorkingState turn)
    {
        if (_turn == null && _stopped == null) return;
        _turn = null;
        _stopped = null;
        DropEarly();
        if (_end is { Outcome: EndOutcome.Turn }) _end = null;
        Publish(turn);
    }

    /// <summary>
    /// AutoSteer went off with the turn being driven (a touch on the wheel, the button, a switch on the module):
    /// the turn stops, and is kept. Engaged again with the tractor still on it, the turn is taken up where the
    /// tractor is and lands on its pass (<see cref="TakeUpStopped"/>). Dropped, the line was the pass the turn left:
    /// AutoSteer engaged again half way round steered back onto that pass and drove it a second time (#1077, T10).
    /// A turn planned and not yet driven is dropped as before: its end is planned again.
    /// </summary>
    public void TurnStopped(YouTurnWorkingState turn)
    {
        if (_turn is not { Driven: true } driven) { TurnDropped(turn); return; }
        driven.Driven = false;
        _stopped = driven;
        _turn = null;
        DropEarly();
        _logger.LogDebug("[YouTurn] Planner turn stopped by AutoSteer off, kept to be taken up again");
        Publish(turn);
    }

    // The turn AutoSteer off stopped, while the tractor is still on it.
    private PlannedTurn? _stopped;

    /// <summary>
    /// The turn stopped by AutoSteer off, this fix. By hand it is kept while the tractor is on it: within the U-turn
    /// radius of what is left of its path (a follower comes back onto a path from a radius away without a loop),
    /// heading along it, and the planner the one that made it. Driven off it, or to its end, by hand, it is dropped:
    /// the operator went their own way. Engaged on it, it is driven from where the tractor is.
    /// </summary>
    private void TakeUpStopped(in YouTurnStateMachine.TickContext ctx, bool engaged, bool tickable, IPlannerView view, ref YouTurnEffects? effects)
    {
        if (_stopped is not { } stopped) return;
        var path = stopped.Path;
        var at = ctx.CurrentPosition;
        int last = Math.Min(path.Count - 1, stopped.Progress + ProgressWindow), best = stopped.Progress;
        double bestD = double.MaxValue;
        for (int i = stopped.Progress; i <= last; i++)
        {
            double dx = path[i].Easting - at.Easting, dy = path[i].Northing - at.Northing, d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        stopped.Progress = best;
        int next = Math.Min(best + 1, path.Count - 1), prev = next - 1;
        double along = Math.Atan2(path[next].Easting - path[prev].Easting, path[next].Northing - path[prev].Northing);
        double reach = _config.Guidance.UTurnRadius;
        bool onIt = tickable && bestD <= reach * reach
            && Math.Abs(Wrap(at.Heading * Math.PI / 180.0 - along)) < Math.PI / 2
            && best < path.Count - 1
            && (view.Planner == null || ReferenceEquals(stopped.MadeBy, view.Planner));
        if (!onIt)
        {
            _logger.LogDebug("[YouTurn] Planner turn stopped by AutoSteer off is dropped: the tractor is {Off:F1}m from it", Math.Sqrt(bestD));
            _stopped = null;
            if (_end is { Outcome: EndOutcome.Turn }) _end = null;
            effects ??= new YouTurnEffects();
            effects.SyncTurnPathToMap = true;
            effects.SyncNextTrackToMap = true;
            return;
        }
        if (!engaged) return;
        _stopped = null;
        stopped.Driven = true;
        _turn = stopped;
        _logger.LogDebug("[YouTurn] Planner turn taken up again, {Off:F1}m from its path", Math.Sqrt(bestD));
        Status(effects ??= new YouTurnEffects(), "YouTurn triggered!");
        effects.SyncTurnPathToMap = true;
        effects.SyncNextTrackToMap = true;
    }

    /// <summary>The U-turn switched off: an end told with no turn is said again when it is switched on.</summary>
    public void SwitchedOff()
    {
        DropEarly();
        DropPassedOver();
        _end?.CallOff();
        _end = null;
    }

    /// <summary>
    /// The guidance ran off the end of the turn's path before <see cref="Tick"/> completed it. Reversing off it
    /// (a planner turn is forward only, whatever turn style the profile holds), the operator backed out: the turn did not happen, and the
    /// tractor stays on its pass (#588).
    /// </summary>
    public YouTurnEffects CompleteFromGuidance(in YouTurnStateMachine.TickContext ctx, GuidanceWorkingState guidance, YouTurnWorkingState turn)
    {
        var effects = new YouTurnEffects();
        if (_turn is not { Driven: true } driven) return effects;
        if (guidance.IsReverse)
        {
            _logger.LogDebug("[YouTurn] Left the turn path in reverse - turn cancelled, staying on path {Cur}", guidance.HowManyPathsAway);
            _turn = null;
            DropEarly();
            if (_end is { Outcome: EndOutcome.Turn }) _end = null;
            YouTurnStateMachine.DiscardPlannedTurn(turn);
            turn.YouTurnCounter = 0;
            effects.SyncTurnPathToMap = true;
            effects.SyncNextTrackToMap = true;
            effects.IsInYouTurnMapFlag = false;
            effects.StatusMessage = "U-turn cancelled: reversed out of the turn";
        }
        else
        {
            _logger.LogDebug("[YouTurn] Guidance reached end of turn path — completing turn");
            Complete(driven, guidance, turn, effects);
        }
        Publish(turn);
        return effects;
    }

    // ── A fix ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// This fix. <paramref name="tickable"/>: a track to turn on (not contour, not a recorded path);
    /// <paramref name="automatic"/>: U-turns on and a turn line. Null when nothing was done or said.
    /// </summary>
    public YouTurnEffects? Tick(in YouTurnStateMachine.TickContext ctx, bool? manualPress, bool engaged, bool tickable, bool automatic,
        GuidanceWorkingState guidance, YouTurnWorkingState turn, IPlannerView view)
    {
        YouTurnEffects? effects = null;
        _workHeadland = ctx.WorkHeadlandLine;
        _fieldBoundary = ctx.Boundary;
        TellDriven(view);
        TakeUpStopped(in ctx, engaged, tickable, view, ref effects);
        // On AutoSteer or by hand: the turns round the tractor are found before they are asked for.
        if (tickable && automatic) view.FillAround(Mode(in ctx), guidance.HowManyPathsAway);
        if (manualPress is { } left && tickable)
            PressManual(left, engaged, in ctx, guidance, turn, view, effects = new YouTurnEffects());
        // A manual turn asked and not answered is no longer wanted without AutoSteer or a track.
        if (!engaged || !tickable) CallOffManual();
        // By hand with U-turns on, the turn at the end ahead is shown and its alarm sounds, as AgOpenGPS plans
        // its turns whether AutoSteer is on or not (#702). It is not triggered: AutoSteer off is how a turn is stopped.
        // Not beside a turn stopped and kept: that one is on the map, and nothing else is planned from half way round it.
        bool shown = tickable && automatic && !engaged && !Turning && _stopped == null;
        if ((!engaged && !shown) || (engaged && _shownByHand))
        {
            // The operator drives. An end told with no turn is asked again when AutoSteer is engaged again, and told
            // again if there is still none (the operator who drove round an obstacle and engaged it again heard
            // nothing on the way to that end).
            // (Shown by hand, the end is kept while the operator drives, so it is not asked on every fix, and nothing
            // was told of it: it is asked and told from the fix AutoSteer is engaged.)
            if (_end is { Outcome: EndOutcome.NoTurn or EndOutcome.FieldDone }) _end = null;
            _place = default;
        }
        _shownByHand = shown;
        // The operator drives, or there is no track: where the tractor is is read again.
        if (!engaged || !tickable) _landed = null;
        // What was asked early was for a landing on AutoSteer with U-turns on.
        if (!engaged || !tickable || !automatic) { DropEarly(); DropPassedOver(); }

        if (!tickable) State = PlannedDriveState.Off;
        else if (!engaged)
        {
            if (shown)
            {
                // Only the look ahead: the way the pass is driven stays the guidance's, and of what the drive would
                // say on AutoSteer the operator, who is driving, gets the turn on the map and its alarm.
                bool sameWay = guidance.IsHeadingSameWay;
                var hand = _handEffects;
                hand.SyncTurnPathToMap = hand.SyncNextTrackToMap = hand.ApproachAlarmSound = false;
                hand.IsInYouTurnMapFlag = null;
                _byHand = true;
                Automatic(in ctx, guidance, turn, view, hand);
                _byHand = false;
                guidance.IsHeadingSameWay = sameWay;
                hand.StatusMessage = hand.OperatorNotice = null;
                hand.TellOperator = hand.TurnCreationFailedSound = hand.TurnCompleted = false;
                if (hand.SyncTurnPathToMap || hand.SyncNextTrackToMap || hand.ApproachAlarmSound || hand.IsInYouTurnMapFlag != null)
                {
                    effects ??= new YouTurnEffects();
                    effects.SyncTurnPathToMap |= hand.SyncTurnPathToMap;
                    effects.SyncNextTrackToMap |= hand.SyncNextTrackToMap;
                    effects.ApproachAlarmSound |= hand.ApproachAlarmSound;
                    effects.IsInYouTurnMapFlag ??= hand.IsInYouTurnMapFlag;
                }
            }
            State = PlannedDriveState.ByHand;
        }
        else if (automatic)
        {
            turn.YouTurnCounter++;
            State = Automatic(in ctx, guidance, turn, view, effects ??= new YouTurnEffects());
            TellPassedOver(effects);
        }
        else if (Turning || _manual != null)
        {
            // The U-turn switched off, or no turn line: the button's turn is still answered and driven (#163).
            effects ??= new YouTurnEffects();
            PollManual(in ctx, ctx.SelectedTrack!, guidance, turn, effects, view);
            DriveTurn(in ctx, guidance, turn, effects, view);
            // With no automatic turns the way is read by the guidance, as on any pass.
            _landed = null;
            State = Turning ? PlannedDriveState.Turning : _manual != null ? PlannedDriveState.ManualAsked : PlannedDriveState.Off;
        }
        else State = PlannedDriveState.Off;

        if (_leftUntold is { } leftUntold && effects?.TellOperator != true)
        {
            _leftUntold = null;
            Notice(effects ??= new YouTurnEffects(), leftUntold);
        }
        if (_narrowUntold is { } narrowUntold && effects?.TellOperator != true)
        {
            _narrowUntold = null;
            Notice(effects ??= new YouTurnEffects(), narrowUntold);
        }
        Publish(turn);
        return effects;
    }

    /// <summary>The turn, as the rest of the cycle reads it.</summary>
    private void Publish(YouTurnWorkingState turn)
    {
        if ((_turn ?? _stopped) is { } t)
        {
            turn.TurnPath = t.Path;
            turn.ArcStart = t.Path[0];
            turn.IsTriggered = turn.IsExecuting = t.Driven;
            turn.IsTurnLeft = t.IsTurnLeft;
            turn.WasHeadingSameWayAtTurnStart = t.WasHeadingSameWay;
            turn.NextTrackTurnOffset = t.NextTrackTurnOffset;
            turn.NextTrack = t.NextTrack;
            turn.ReturnPassTargetPath = t.Onto.Stretch.Pass;
        }
        else
        {
            turn.TurnPath = null;
            turn.IsTriggered = turn.IsExecuting = false;
            turn.NextTrack = null;
            turn.ReturnPassTargetPath = null;
        }
    }

    private static double Wrap(double angle)
    {
        while (angle > Math.PI) angle -= 2 * Math.PI;
        while (angle < -Math.PI) angle += 2 * Math.PI;
        return angle;
    }

    /// <summary>The track's heading where the tractor is: the curve's local heading, or A to B for an AB line.</summary>
    private static double TrackHeadingAt(Models.Track.Track track, Position position) => track.Points.Count > 2
        ? YouTurnStateMachine.LocalCurveHeading(track, position)
        : Math.Atan2(track.Points[1].Easting - track.Points[0].Easting, track.Points[1].Northing - track.Points[0].Northing);

    /// <summary>The mode the operator drives in, as the planner reads it. The skip means the same to both:
    /// the step is the rows skipped plus one, and at least 2 outside the normal mode.</summary>
    private static TurnMode PlannerMode(in YouTurnStateMachine.TickContext ctx) => new(
        ctx.IsSkipWorkedMode ? TurnOrder.Snake : ctx.IsAlternateSkipMode ? TurnOrder.Alternate : TurnOrder.Normal,
        Math.Max(0, ctx.UTurnSkipRows));

    // The mode last read, kept so that a fix with the same mode makes nothing.
    private TurnMode? _mode;

    /// <summary><see cref="PlannerMode"/>, the same object while the mode is the same.</summary>
    private TurnMode Mode(in YouTurnStateMachine.TickContext ctx)
    {
        var order = ctx.IsSkipWorkedMode ? TurnOrder.Snake : ctx.IsAlternateSkipMode ? TurnOrder.Alternate : TurnOrder.Normal;
        int skip = Math.Max(0, ctx.UTurnSkipRows);
        if (_mode == null || _mode.Order != order || _mode.SkipRows != skip) _mode = new TurnMode(order, skip);
        return _mode;
    }

    /// <summary>On AutoSteer with U-turns on: the place looked at and told of, the end ahead asked, the turn
    /// triggered and driven.</summary>
    private PlannedDriveState Automatic(in YouTurnStateMachine.TickContext ctx, GuidanceWorkingState guidance, YouTurnWorkingState turn,
        IPlannerView view, YouTurnEffects effects)
    {
        var track = ctx.SelectedTrack!;
        var position = ctx.CurrentPosition;
        // The turn being driven first: completed this fix, the end it leads to is asked this fix.
        bool drove = Turning;
        if (drove) DriveTurn(in ctx, guidance, turn, effects, view);
        double headingRadians = position.Heading * Math.PI / 180.0;
        double abHeading = TrackHeadingAt(track, position);
        // The place the link found was for the pass and the way before the turn completed.
        var here = drove && !Turning ? null : view.Here;
        int pass = guidance.HowManyPathsAway;
        // Moved to another pass since the turn landed (a lateral move): the turn says nothing of that one.
        if (_landed is { } moved && moved.Onto.Stretch.Pass != pass) _landed = null;
        // Aligned with the pass the tractor is on, as the planner has it: on a curve a pass far from the reference
        // runs another way than the curve's nearest point (G25's tip: 26 degrees on a pass 164 m out), and taken as
        // not aligned the tractor drove out of the field on AutoSteer with nothing asked or told. On a pass with no
        // stretch the track's heading: the planner has no line for a pass far outside the field.
        double passHeading = here is { Kind: not PlaceKind.NoStretch } && view.Planner is { } located
            ? located.PointOn(pass, here.S, Along.WithTrack).Heading
            : abHeading;
        double headingDiff = Wrap(headingRadians - passHeading);
        bool aligned = Math.Abs(headingDiff) < AlignmentTolerance || Math.Abs(headingDiff) > Math.PI - AlignmentTolerance;
        // Just landed: the way the new pass is driven is the turn's, not the heading's (the tractor is still coming
        // round, and read from its heading it drove its new pass the wrong way), and the stretch is the one the turn
        // landed on (located from its position the tractor was put on the next stretch of the pass, and that one's
        // end planned). Until it is on that stretch and aligned with it, or has driven past its end.
        var landed = _landed;
        if (landed is { } on)
        {
            bool with = on.Onto.Way == Along.WithTrack;
            guidance.IsHeadingSameWay = with;
            bool along = with ? Math.Abs(headingDiff) < AlignmentTolerance : Math.Abs(headingDiff) > Math.PI - AlignmentTolerance;
            bool onIt = here is { Kind: PlaceKind.OnStretch, Stretch: { } at } && at == on.Onto.Stretch;
            bool beyond = here != null && view.Planner is { } table && StretchIn(table, on.Onto.Stretch) is { } stretch
                && (here.S - stretch.Exit(on.Onto.Way)) * (int)on.Onto.Way > 0;
            if ((along && onIt) || beyond || view.Planner == null) _landed = null;
            if (beyond || view.Planner == null) landed = null;
        }
        else if (!Turning) guidance.IsHeadingSameWay = Math.Abs(headingDiff) < Math.PI / 2;

        turn.DistanceToHeadland = aligned && here is { Stretch: not null, Kind: PlaceKind.OnStretch or PlaceKind.BeforeStretch }
            ? here.ToEnd : double.MaxValue;
        if (ctx.HeadlandLine != null)
            turn.CurrentZone = Zone(position.Easting, position.Northing, ctx.Boundary, ctx.HeadlandLine);
        turn.DistanceToTrigger = 0;

        // A manual turn asked for: nothing else is planned until it is answered.
        PollManual(in ctx, track, guidance, turn, effects, view);

        // Made for another field, implement or setting than now (#1315): the planner is made again for each change, and the
        // turn waiting to be driven, up to a pass long, was kept and driven as it was. While the planner is being made it
        // waits (Trigger does not start it): inputs that came out the same keep the planner they had, and the turn with it.
        _beingMade = view is { Planner: null, HasInputs: true, Failure: null };
        if (_turn is { Driven: false } waiting && !_beingMade && !ReferenceEquals(waiting.MadeBy, view.Planner))
        {
            _logger.LogInformation("[YouTurn] The field, the implement or a U-turn setting changed since the turn was planned - planning it again");
            DropPlanned(turn);
            effects.SyncTurnPathToMap = true;
            effects.SyncNextTrackToMap = true;
        }

        // The operator's arrow with a turn planned and not yet driven: planned again to that side.
        if (turn.NextUTurnDirectionLeftOverride.HasValue && _turn is { Driven: false })
        {
            DropPlanned(turn);
            effects.SyncTurnPathToMap = true;
            effects.SyncNextTrackToMap = true;
        }

        var way = guidance.IsHeadingSameWay ? Along.WithTrack : Along.AgainstTrack;
        // By hand the operator goes where they like: a turn shown for another pass, or for this one the other way,
        // is not this end's any more.
        if (_byHand && _turn is { Driven: false, From: { } shownFrom } && (shownFrom.Stretch.Pass != pass || (aligned && shownFrom.Way != way)))
        {
            DropPlanned(turn);
            effects.SyncTurnPathToMap = true;
            effects.SyncNextTrackToMap = true;
        }
        var state = Turning ? PlannedDriveState.Turning
            : _manual != null ? PlannedDriveState.ManualAsked
            : view.Planner == null || (here == null && landed == null) ? PlannedDriveState.NoPlanner
            : PlannedDriveState.OnStretch;

        if (!Turning && _manual == null)
        {
            // Driven past the end being asked, on the same pass the same way, with no turn found yet: that end has
            // what was found, so the operator is told (a short stretch can be passed in a fix or two, before every
            // candidate was asked). A move by hand to another pass settles nothing.
            if (_turn == null && landed == null && _end is { Outcome: EndOutcome.Asking } open && pass == open.From.Pass && open.Way == way
                && here is { } past && (past.Kind == PlaceKind.PastLastStretch || (past.Stretch is { } other && other != open.From)))
            {
                open.CallOff();
                var why = open.Why ?? new TurnRefusal(RefusalReason.TooLateToStart);
                // Already past that end, where the pass leaves the field or crosses an obstacle before the next stretch,
                // or past the last: "at the end of this pass" is behind the tractor, and what is ahead is told, as the
                // place is told below (Tapada da Casa: put on a stretch of 0.7 m, told 3 m before an obstacle, and
                // driven onto it).
                bool pastIntoTrouble = past.Kind == PlaceKind.PastLastStretch
                    || (past.Kind == PlaceKind.BeforeStretch && LeavesFieldBefore(open.Planner, open.From.Pass, open.Way, past, ctx.Boundary));
                NoTurn(open, effects, pastIntoTrouble ? PastTheEnd(StretchOf(open.Planner, open.From).EndAhead(open.Way).Cause) : NoTurnAtThisEnd(why));
            }

            if (landed != null) _place = default; // on the stretch the turn landed on
            else if (view.Planner is { } planner && here != null)
                state = LookAtPlace(planner, here, pass, way, ctx.Boundary, effects);

            if (_turn == null && view.Planner is { } asked)
            {
                if (landed is { } to)
                {
                    // Asked as the turn completes, from the landing: no turn leaves the pass before it.
                    int dir = (int)to.Onto.Way;
                    double first = here != null ? here.S + dir * Ahead(in ctx) : to.At;
                    AskEnd(in ctx, track, abHeading, guidance, turn, effects, view, asked, to.Onto.Stretch, to.Onto.Way,
                        (first - to.At) * dir > 0 ? first : to.At);
                }
                else if (aligned && here is { Stretch: { } ahead, Kind: PlaceKind.OnStretch or PlaceKind.BeforeStretch })
                    AskEnd(in ctx, track, abHeading, guidance, turn, effects, view, asked, ahead, way, here.S + (int)way * Ahead(in ctx));
            }
            // What was asked early and not taken by the end asked now is not wanted.
            DropEarly();
        }

        TakeDeeper(in ctx, track, abHeading, guidance, turn, effects, view, here);
        if (_turn is { Driven: false } planned)
        {
            Trigger(position, headingRadians, planned, here, turn, effects);
            if (planned.Driven) SideFollows(planned, PlannerMode(in ctx));
        }
        if (!drove) DriveTurn(in ctx, guidance, turn, effects, view);
        if (_turn is { Driven: true } taken) AskAhead(in ctx, taken, view, effects);
        return Turning ? PlannedDriveState.Turning : state;
    }

    /// <summary>
    /// Where the tractor is on its pass, and the operator told of it when it is another place than the one before.
    /// Past where a stretch of this pass ends, the way it is driven, with nothing told of that end: AutoSteer was
    /// engaged there (after a move by hand), and no end was asked. Past the last stretch, or in a gap that the fence
    /// or an obstacle crosses before the next stretch, the operator is told. A gap the pass stays in the field
    /// through (only nearer the fence or an obstacle than the U-turn distance) is driven on to the stretch ahead,
    /// whose end is asked. The way AutoSteer takes the tractor is enough, aligned or not: engaged coming onto the
    /// pass at an angle (G33's neck, 20 to 23 degrees off), it was out of the field before it was aligned. Before
    /// the pass's first stretch the tractor is driving in from the headland, and is told only if the pass leaves the
    /// field before that stretch (G33's neck: engaged on a pass whose first stretch is beyond the neck). On a pass
    /// with no stretch at all (only in the headland, or outside the field) there is no end to turn at (Quinta Torta:
    /// engaged at the bend, the guidance took such a pass and drove out of the field with nothing said).
    /// </summary>
    private PlannedDriveState LookAtPlace(ITurnPlanner planner, Place here, int pass, Along way, Boundary? boundary, YouTurnEffects effects)
    {
        switch (here.Kind)
        {
            case PlaceKind.OnStretch:
                _place = default;
                return PlannedDriveState.OnStretch;

            case PlaceKind.NoStretch:
            {
                var place = new ToldPlace(ToldKind.NoStretch, pass, 0, way);
                if (place != _place)
                {
                    _place = place;
                    Tell(effects, OperatorText.Say("No U-turn: this pass is not in the field - take over manually."));
                }
                return PlannedDriveState.OnNoStretch;
            }

            default:
                if (StretchBehind(planner, pass, way, here) is { } behind)
                {
                    var place = new ToldPlace(ToldKind.Past, pass, behind.Id.Index, way);
                    if (place != _place)
                    {
                        _place = place;
                        _placeLeaves = here.Kind == PlaceKind.PastLastStretch || LeavesFieldBefore(planner, pass, way, here, boundary);
                        bool told = _end is { Outcome: not EndOutcome.Asking } end && ReferenceEquals(end.Planner, planner)
                            && end.From == behind.Id && end.Way == way;
                        if (!told && _placeLeaves) Tell(effects, PastTheEnd(behind.EndAhead(way).Cause));
                    }
                    return _placeLeaves ? PlannedDriveState.PastEnd : PlannedDriveState.DrivingIn;
                }
                if (here is { Kind: PlaceKind.BeforeStretch, Stretch: { } first })
                {
                    var place = new ToldPlace(ToldKind.Before, pass, first.Index, way);
                    if (place != _place)
                    {
                        _place = place;
                        _placeLeaves = LeavesFieldBefore(planner, pass, way, here, boundary);
                        if (_placeLeaves)
                            Tell(effects, LeavesAhead(StretchOf(planner, first).EndAhead(way == Along.WithTrack ? Along.AgainstTrack : Along.WithTrack).Cause));
                    }
                    return _placeLeaves ? PlannedDriveState.PastEnd : PlannedDriveState.DrivingIn;
                }
                return PlannedDriveState.PastEnd;
        }
    }

    /// <summary>The end of the stretch the tractor is on, or the one ahead of it: its candidates asked all at once,
    /// no turn leaving the pass before <paramref name="notBefore"/> metres along it (ahead of the tractor, or the
    /// landing), and the first in order with a turn taken.</summary>
    private void AskEnd(in YouTurnStateMachine.TickContext ctx, Models.Track.Track track, double abHeading,
        GuidanceWorkingState guidance, YouTurnWorkingState turn, YouTurnEffects effects, IPlannerView view,
        ITurnPlanner planner, StretchId on, Along way, double notBefore)
    {
        if (_end is not { } end || !ReferenceEquals(end.Planner, planner) || end.From != on || end.Way != way)
        {
            _end?.CallOff();
            _end = end = new EndAhead(planner, on, way);
            if (_sideByHand) { _across = 0; _sideByHand = false; }
        }
        // AutoSteer engaged on the end looked at by hand: the work starts here, and its side is the work's (#1276).
        else if (!_byHand) _sideByHand = false;
        if (end.Outcome != EndOutcome.Asking) return;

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
                _sideByHand = false;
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
                _sideByHand = _byHand;
                if (_across == 0)
                {
                    NoTurn(end, effects, OperatorText.Say("No U-turn: there is no ground to work on either side of this pass - take over manually."));
                    return;
                }
            }
            view.IsWorked(on);
            var worked = new HashSet<StretchId>(view.Worked) { on };
            var next = planner.Next(on, way, mode, new DriveState(worked, _across, _turnsMade));
            if (next.Candidates.Count == 0)
            {
                if (next.End == OrderEnd.FieldDone)
                {
                    end.Outcome = EndOutcome.FieldDone;
                    Tell(effects, OperatorText.Say("End of field reached"));
                }
                else NoTurn(end, effects, OperatorText.Say("No U-turn: the next pass in this mode is not in the field - take over manually at the end of this pass."));
                return;
            }
            end.Candidates = next.Candidates;
            end.Questions = new PlannerQuestion?[next.Candidates.Count];
        }

        // Every candidate is put to the worker at once, in order, so none waits a fix for the one before; none after
        // one that already has a turn. The turn leaves the pass ahead of the tractor (before the stretch, anywhere on it).
        var questions = end.Questions!;
        for (int i = end.Index; i < questions.Length; i++)
        {
            if (questions[i] == null)
            {
                var request = new TurnRequest(on, way, end.Candidates[i].Stretch, end.Candidates[i].Way, notBefore);
                questions[i] = TakeEarly(request) ?? view.Ask(request);
            }
            if (questions[i]!.Answer is { Path.Count: > 2 }) break;
        }

        // The first in order with a turn, once every one before it is refused.
        while (end.Index < questions.Length)
        {
            var question = questions[end.Index]!;
            if (!question.IsDone)
            {
                // Searched deeper: it may take seconds, and the tractor does not wait on it while a candidate after it
                // has a turn (a short stretch is driven past meanwhile, and its end lost).
                if (!_deeper.Contains(question)) return;
                if (!end.Deeper.Exists(d => d.Index == end.Index)) end.Deeper.Add((end.Index, question));
                end.Index++;
                continue;
            }
            if (question.Answer is { Path: { Count: > 2 } path } answer)
            {
                end.CallOffFrom(end.Index + 1);
                PassedOver(end, view, notBefore);
                Accept(track, abHeading, guidance, turn, effects, end, end.Candidates[end.Index], answer, path);
                return;
            }
            if (question.IsDropped)
            {
                questions[end.Index] = null; // asked again next fix, of the planner there is then
                return;
            }
            // Refused only because the search's poses ran out: asked again, once, with the deep round's. The time
            // allowed is for an answer the tractor waits on, and a turn the order puts first was left for the next
            // candidate though it fits (#1174's dump; a turn round an obstacle, the planner made again and its table
            // empty, 2026-12-24): the deeper search takes seconds, and the tractor is still on the pass.
            if (AskDeeper(question, view, new TurnRequest(on, way, end.Candidates![end.Index].Stretch, end.Candidates[end.Index].Way, notBefore)) is { } deeper)
            {
                end.FirstRefusal ??= question.Answer?.Refusal;
                questions[end.Index] = deeper;
                continue;
            }
            end.FirstRefusal ??= question.Answer?.Refusal;
            if (question.Answer?.Refusal is { Reason: RefusalReason.LongerThanMaxTurnLength } tooLong
                && (end.TooLong == null || tooLong.Needed < end.TooLong.Needed))
                end.TooLong = tooLong;
            _logger.LogDebug("[YouTurn] Planner: no turn from {From} onto {To}: {Why}", on, end.Candidates[end.Index].Stretch,
                question.Answer?.Refusal?.Sentence());
            end.Index++;
        }
        // No candidate after them has a turn: the ones searched deeper are waited for, and the first with a turn taken.
        foreach (var (index, deep) in end.Deeper)
        {
            if (!deep.IsDone) return;
            if (deep.Answer is not { Path: { Count: > 2 } path } answer) continue;
            end.Index = index;
            end.Deeper.Clear();
            end.CallOffFrom(index + 1);
            PassedOver(end, view, notBefore);
            Accept(track, abHeading, guidance, turn, effects, end, end.Candidates![index], answer, path);
            return;
        }
        NoTurn(end, effects, NoTurnAtThisEnd(end.Why,
            end.Candidates is { Count: > 0 } asked ? view.HelpFor(end.From, end.Way, asked[0].Stretch, asked[0].Way) : null));
    }

    /// <summary>
    /// The end the turn being driven leads to, asked as the turn is taken: the candidates of the stretch it lands
    /// on, as they will be when it has landed (the stretch left and the one landed on worked, a turn more made),
    /// each asked from the landing. Nothing is decided here: <see cref="AskEnd"/> at the landing reads the
    /// candidates again and takes these answers for the ones it asks (<see cref="TakeEarly"/>); a candidate it does
    /// not ask is called off. Each fix after, the candidates behind the first in order with a turn are called off,
    /// as <see cref="AskEnd"/> does.
    /// </summary>
    private void AskAhead(in YouTurnStateMachine.TickContext ctx, PlannedTurn taken, IPlannerView view, YouTurnEffects effects)
    {
        if (taken.NextAsked)
        {
            TellAhead(taken, effects, view);
            for (int i = 0; i < _early.Count && _early[i].Question.IsDone; i++)
            {
                if (_early[i].Question.Answer is not { Path.Count: > 2 }) continue;
                for (int j = _early.Count - 1; j > i; j--)
                {
                    _early[j].Question.CallOff();
                    _early.RemoveAt(j);
                }
                break;
            }
            return;
        }
        taken.NextAsked = true;
        DropEarly();
        _deeper.Clear();
        if (view.Planner is not { } planner || _across == 0 || StretchIn(planner, taken.Onto.Stretch) == null) return;
        var on = taken.Onto.Stretch;
        var worked = new HashSet<StretchId>(view.Worked) { on };
        if (taken.From is { } from) worked.Add(from.Stretch);
        var next = planner.Next(on, taken.Onto.Way, PlannerMode(in ctx), new DriveState(worked, _across, _turnsMade + 1));
        foreach (var candidate in next.Candidates)
        {
            var request = new TurnRequest(on, taken.Onto.Way, candidate.Stretch, candidate.Way, taken.LandsAt);
            _early.Add((request, view.Ask(request)));
        }
        if (next.Candidates.Count == 0 && next.End != OrderEnd.FieldDone)
        {
            taken.NextTold = true;
            Tell(effects, OperatorText.Say("No U-turn at the end of the next pass: the pass after it in this mode is not in the field. Take over manually at the end of the next pass."));
        }
    }

    /// <summary>
    /// The operator told, while the turn is still driven, that the pass it leads to has no turn at its end, and why:
    /// when every candidate asked early is answered and none has a turn. Told at the landing it was a surprise on a
    /// short pass, with no time to read why. The end is told again when the tractor is on it, as every end is.
    /// </summary>
    private void TellAhead(PlannedTurn taken, YouTurnEffects effects, IPlannerView view)
    {
        if (taken.NextTold || _early.Count == 0) return;
        TurnRefusal? why = null;
        foreach (var (_, question) in _early)
        {
            if (question.Answer is not { } answer || answer.Path != null) return;
            why ??= answer.Refusal;
        }
        // One refused for want of poses is asked again with the deep round's first (as AskEnd does), and the operator
        // told only if that has none either.
        bool asked = false;
        for (int i = 0; i < _early.Count; i++)
            if (AskDeeper(_early[i].Question, view, _early[i].Request) is { } deeper)
            {
                _early[i] = (_early[i].Request, deeper);
                asked = true;
            }
        if (asked) return;
        taken.NextTold = true;
        var first = _early[0].Request;
        Tell(effects, WouldHelp(OperatorText.Say("No U-turn at the end of the next pass:").Then(why?.Text() ?? OperatorText.Say("No turn was found.")),
                view.HelpFor(first.From, first.Way, first.To, first.LandWay))
            .ThenSay("Take over manually at the end of the next pass."));
    }

    /// <summary>
    /// The turn planned and not yet begun is for a candidate after one refused for want of poses and searched again
    /// deeper (<see cref="AskEnd"/>): when that one has a turn that still leaves ahead of the tractor, it is taken in
    /// place of the one planned, as the order puts it first. One before it still searched is waited for; the turn
    /// planned is driven if the tractor comes to it first.
    /// </summary>
    private void TakeDeeper(in YouTurnStateMachine.TickContext ctx, Models.Track.Track track, double abHeading,
        GuidanceWorkingState guidance, YouTurnWorkingState turn, YouTurnEffects effects, IPlannerView view, Place? here)
    {
        if (_end is not { Outcome: EndOutcome.Turn, Deeper.Count: > 0 } end) return;
        // The turn planned begun, or the tractor off that stretch: the deeper searches are no longer wanted. Not yet
        // placed (the fix it landed on), it waits.
        if (_turn is not { Driven: false } || here is { } off && off.Stretch != end.From)
        {
            foreach (var (_, deep) in end.Deeper) deep.CallOff();
            end.Deeper.Clear();
            return;
        }
        if (here == null) return;
        double notBefore = here.S + (int)end.Way * Ahead(in ctx);
        foreach (var (index, deep) in end.Deeper)
        {
            if (index >= end.Index) break;
            if (!deep.IsDone) return;
            if (deep.Answer is not { Path: { Count: > 2 } path } answer || (answer.LeavesAt - notBefore) * (int)end.Way < 0) continue;
            _logger.LogDebug("[YouTurn] Planner: the turn onto {To}, searched deeper, takes the place of the one onto {Was}",
                end.Candidates![index].Stretch, end.Candidates[end.Index].Stretch);
            _turn = null;
            YouTurnStateMachine.DiscardPlannedTurn(turn);
            DropPassedOver();
            end.Index = index;
            end.Deeper.Clear();
            PassedOver(end, view, notBefore);
            Accept(track, abHeading, guidance, turn, effects, end, end.Candidates[index], answer, path);
            return;
        }
        end.Deeper.Clear();
    }

    /// <summary>A turn refused because the search's poses ran out, asked again with the deep round's poses
    /// (<see cref="TurnTable.DeepPoses"/>); null when it was refused for another reason, or was that deeper search.</summary>
    private PlannerQuestion? AskDeeper(PlannerQuestion question, IPlannerView view, TurnRequest request)
    {
        if (question.Answer?.Refusal?.Reason != RefusalReason.BudgetSpent || _deeper.Contains(question)) return null;
        var deeper = view.Ask(request with { MaxPoses = TurnTable.DeepPoses });
        _deeper.Add(deeper);
        return deeper;
    }

    // The questions asked again with the deep round's poses (AskDeeper): their answer is the turn's. Cleared as the
    // next end is asked ahead, from a turn being driven: none of those before is wanted after that.
    private readonly HashSet<PlannerQuestion> _deeper = new();

    /// <summary>The question asked early for this request, if one was and it was not dropped since.</summary>
    private PlannerQuestion? TakeEarly(TurnRequest request)
    {
        for (int i = 0; i < _early.Count; i++)
        {
            if (_early[i].Request != request) continue;
            var question = _early[i].Question;
            _early.RemoveAt(i);
            return question.IsDropped || question.IsCalledOff ? null : question;
        }
        return null;
    }

    /// <summary>What was asked early is no longer wanted.</summary>
    private void DropEarly()
    {
        foreach (var early in _early) early.Question.CallOff();
        _early.Clear();
    }

    /// <summary>
    /// The turn taken goes to a pass further on than the one the order asked first, because the turn onto that one
    /// was refused (#1084: behind a pond, the next pass skipped and nothing said). The operator is told, and what
    /// would have given the turn: asked of the planner here (the turn left from a landing, so the table of turns
    /// has no such answer), and told when it is answered (<see cref="TellPassedOver"/>). Not for the rest of the
    /// pass driven, beyond an obstacle: that is a stretch of this pass, not a pass left out.
    /// </summary>
    private void PassedOver(EndAhead end, IPlannerView view, double notBefore)
    {
        if (end.Index == 0 || end.Candidates is not { } candidates) return;
        var first = candidates[0];
        if (first.Stretch.Pass == end.From.Pass || candidates[end.Index].Stretch.Pass == first.Stretch.Pass) return;
        DropPassedOver();
        _passedOver = (end.FirstRefusal, view.AskHelp(new TurnRequest(end.From, end.Way, first.Stretch, first.Way, notBefore)));
    }

    /// <summary>The pass passed over is told once the planner has said which setting would have given its turn; with
    /// no such answer (the planner replaced meanwhile) it is told without. Never over another notice of this fix.</summary>
    private void TellPassedOver(YouTurnEffects effects)
    {
        if (_passedOver is not { Help.IsDone: true } over || effects.TellOperator) return;
        _passedOver = null;
        Tell(effects, WouldHelp(OperatorText.Say("No U-turn onto the next pass:").Then(over.Why?.Text() ?? OperatorText.Say("No turn was found.")),
                over.Help.Answer?.Would)
            .ThenSay("The turn goes to a pass further on."));
    }

    private void DropPassedOver()
    {
        _passedOver?.Help.CallOff();
        _passedOver = null;
    }

    /// <summary>No turn at the end of this pass, and why.</summary>
    private static OperatorText NoTurnAtThisEnd(TurnRefusal? why, TurnHelp? help = null) =>
        WouldHelp(OperatorText.Say("No U-turn:").Then(why?.Text() ?? OperatorText.Say("No turn was found.")), help)
            .ThenSay("Take over manually at the end of this pass.");

    /// <summary>What would give this end a turn, said after why it has none: the operator's own settings, each tried
    /// alone by the planner. Nothing is said when it is not worked out, or when none of them would.</summary>
    private static OperatorText WouldHelp(OperatorText text, TurnHelp? help)
    {
        if (help is not { } would) return text;
        if ((would & TurnHelp.NoExtension) != 0) text = text.ThenSay("With no Settling distance a turn would fit here.");
        if ((would & TurnHelp.HalfDistance) != 0) text = text.ThenSay("With half the distance from boundary a turn would fit here.");
        if ((would & TurnHelp.SoftBoundary) != 0) text = text.ThenSay("With a Soft boundary a turn would fit here.");
        return text;
    }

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

    private static Stretch StretchOf(ITurnPlanner planner, StretchId id) => planner.Stretches(id.Pass).First(s => s.Id == id);

    private static Stretch? StretchIn(ITurnPlanner planner, StretchId id)
    {
        foreach (var s in planner.Stretches(id.Pass)) if (s.Id == id) return s;
        return null;
    }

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

    /// <summary>No turn at this end: the operator is told why, with the sound. Its outcome is set once, so an end
    /// is told once; after a move by hand the next end without a turn is told too.</summary>
    private void NoTurn(EndAhead end, YouTurnEffects effects, OperatorText why)
    {
        end.Outcome = EndOutcome.NoTurn;
        Tell(effects, why);
    }

    /// <summary>The operator told there is no turn, with the sound.</summary>
    private void Tell(YouTurnEffects effects, OperatorText why)
    {
        _logger.LogDebug("[YouTurn] Planner: {Why}", why);
        effects.StatusMessage = why.Wire;
        effects.TurnCreationFailedSound = true;
        effects.TellOperator = true;
    }

    /// <summary>A line for the status, which the operator is not shown: never over one the operator is told this fix.</summary>
    private static void Status(YouTurnEffects effects, string line)
    {
        if (!effects.TellOperator) effects.StatusMessage = line;
    }

    private void Accept(Models.Track.Track track, double abHeading, GuidanceWorkingState guidance, YouTurnWorkingState turn,
        YouTurnEffects effects, EndAhead end, NextStretch onto, TurnAnswer answer, IReadOnlyList<Vec3> path)
    {
        end.Outcome = EndOutcome.Turn;
        _turn = new PlannedTurn(WithLeadOut(end.Planner, path, onto), onto, answer.LeavesAt, answer.LandsAt) { From = (end.From, end.Way), MadeBy = end.Planner };
        _turn.Narrow = NarrowHeadland(path);
        Aim(_turn, track, abHeading, guidance, effects, "Planner");
        turn.YouTurnCounter = 0;
        effects.SyncTurnPathToMap = true;
        effects.StatusMessage ??= $"YouTurn path created ({path.Count} points)";
        _logger.LogDebug("[YouTurn] Planner: pass {From} to {To} ({Way}), {Length:F0} m, leaving at {Leaves:F1} m",
            end.From, onto.Stretch, onto.Way, answer.Length, answer.LeavesAt);
    }

    /// <summary>The turn's side, its width and the next track drawn, for the pass it lands on.</summary>
    private void Aim(PlannedTurn t, Models.Track.Track track, double abHeading, GuidanceWorkingState guidance, YouTurnEffects effects, string mode)
    {
        int nextPath = t.Onto.Stretch.Pass;
        double widthMinusOverlap = _config.ActualToolWidth - _config.Tool.Overlap;
        // The next pass is driven the other way: the tool shift changes sign (#446).
        double toolShift = Models.Track.PassGeometry.ToolShift(_config.Tool.Offset, guidance.IsHeadingSameWay);
        // With the nudge, as the line steered after the turn (#591).
        double nextDistAway = Models.Track.PassGeometry.Offset(track, nextPath, widthMinusOverlap, guidance.NudgeOffset, -toolShift);
        int pathDiff = nextPath - guidance.HowManyPathsAway;
        // A higher pass number lies right of the track's heading.
        bool positiveOffset = pathDiff > 0;
        t.IsTurnLeft = positiveOffset ^ guidance.IsHeadingSameWay;
        t.WasHeadingSameWay = guidance.IsHeadingSameWay;
        t.NextTrackTurnOffset = (pathDiff * widthMinusOverlap + 2 * toolShift) * (positiveOffset ? 1 : -1);

        if (track.Points.Count == 2)
        {
            var refA = track.Points[0];
            var refB = track.Points[track.Points.Count - 1];
            double perpAngle = abHeading + Math.PI / 2;
            double offsetE = Math.Sin(perpAngle) * nextDistAway;
            double offsetN = Math.Cos(perpAngle) * nextDistAway;
            t.NextTrack = Models.Track.Track.FromABLine(
                $"Path {nextPath}",
                new Vec3(refA.Easting + offsetE, refA.Northing + offsetN, abHeading),
                new Vec3(refB.Easting + offsetE, refB.Northing + offsetN, abHeading));
        }
        else
        {
            // Offset, then the ends extended, as the line steered after the turn.
            var offsetPoints = CurveProcessing.ExtendPass(CurveProcessing.CurvePass(track.Points, nextDistAway));
            t.NextTrack = Models.Track.Track.FromCurve($"Path {nextPath}", offsetPoints, track.IsClosed);
        }
        t.NextTrack.IsActive = false;

        _logger.LogDebug("[YouTurn] {Mode}: path {Cur} -> {Next} (diff={Diff}, offset={Off:F1}m, turnLeft={Left})",
            mode, guidance.HowManyPathsAway, nextPath, pathDiff, nextDistAway, t.IsTurnLeft);
        effects.SyncNextTrackToMap = true;
        effects.IsInYouTurnMapFlag = true;
    }

    /// <summary>The turn planned and not yet driven: how far to it, the alarm before it, and the tractor on it or past it.</summary>
    /// <summary>The work goes on to the side the turn now driven goes: once the order has had to turn back (no pass
    /// left to turn onto on the side it was going), it carries on that way, and what is left behind waits until
    /// that side is done. Held to the first side, every unworked pass on it came before the pass beside the
    /// tractor on the other: a 108 m turn into a bay with the next pass 10 m away, and the bay left half worked for
    /// a pass on the first side (the maintainer's drive of 2026-12-11). Only in the normal order: the alternate
    /// and the snake go back and forth by their pattern.</summary>
    private void SideFollows(PlannedTurn driven, TurnMode mode)
    {
        if (mode.Order != TurnOrder.Normal || driven.From is not { } from) return;
        int over = driven.Onto.Stretch.Pass - from.Stretch.Pass;
        if (over != 0) _across = Math.Sign(over);
    }

    private void Trigger(Position position, double headingRadians, PlannedTurn planned, Place? here, YouTurnWorkingState turn, YouTurnEffects effects)
    {
        var path = planned.Path;
        var start = path[0];
        double toStart = Math.Sqrt((position.Easting - start.Easting) * (position.Easting - start.Easting)
            + (position.Northing - start.Northing) * (position.Northing - start.Northing));
        // Along the pass where the planner can say it, as the operator drives it.
        turn.DistanceToTrigger = here != null && planned.From != null ? Math.Abs(planned.LeavesAt - here.S) : toStart;
        if (toStart <= 20.0 && !planned.ApproachAlarmed)
        {
            planned.ApproachAlarmed = true;
            effects.ApproachAlarmSound = true;
            effects.OperatorNotice = TurnSpeed.Notice(position.Speed, _config.Guidance.UTurnRadius)?.Wire;
        }
        if (YouTurnStateMachine.IsOnPath(path, position, headingRadians))
        {
            // By hand the turn stays shown while the operator drives along it; it is not taken (#702).
            // Nor while the planner is being made: it may be for another field, implement or setting than the turn's.
            if (_byHand || _beingMade) return;
            planned.Driven = true;
            // The turn shown by hand is taken on AutoSteer: its side is the work's from here (#1276: left as that
            // end's only, the side was measured again at the next end, and the second turn went back onto the
            // pass just worked).
            _sideByHand = false;
            turn.HeldDirectionLeft = null;
            turn.NextUTurnDirectionLeftOverride = null;
            Status(effects, "YouTurn triggered!");
            _logger.LogDebug("[YouTurn] Planner turn triggered, {Dist:F1}m from its start", toStart);
            TellNarrow(planned);
        }
        else if (YouTurnStateMachine.IsPastStart(path, position) && YouTurnStateMachine.IsHeadingAlong(path, headingRadians)
            && toStart > OnPathLateralMeters)
        {
            // Past where the turn leaves the pass without joining it: planned again from here, and the
            // planner says whether there is still room.
            _logger.LogDebug("[YouTurn] Planner turn passed without joining it, {Dist:F1}m from its start - planned again", toStart);
            DropPlanned(turn);
            effects.SyncTurnPathToMap = true;
            effects.SyncNextTrackToMap = true;
        }
    }

    // A tractor this far from the planned path's start, past it and not on the path, has missed the turn.
    private const double OnPathLateralMeters = 1.5;

    // The planner for the field and the settings as they are now is not made yet.
    private bool _beingMade;

    /// <summary>The turn planned and not driven is dropped, with its end: planned again. The operator's side from
    /// the U-turn arrow goes into the next plan too (#577).</summary>
    private void DropPlanned(YouTurnWorkingState turn)
    {
        _turn = null;
        _end = null;
        YouTurnStateMachine.DiscardPlannedTurn(turn);
    }

    /// <summary>How far ahead of the tractor a turn asked on this fix may first leave its pass: what the tractor
    /// drives at its speed now in the answer time allowed.</summary>
    private static double Ahead(in YouTurnStateMachine.TickContext ctx) => SearchOptions.DrivenInAnswerTime(ctx.CurrentPosition.Speed);

    /// <summary>How far ahead of the last nearest point the next is looked for, in path points (a planner
    /// path has a point every half metre or so: some 20 m, where a fix moves the tractor under 2 m).</summary>
    private const int ProgressWindow = 40;

    /// <summary>Less than this left of a turn's path, metres, and it is complete: the pure-pursuit look-ahead.</summary>
    private const double CompletionArc = 4.0;

    /// <summary>How far the path driven runs on along the pass landed on, metres: a little under
    /// <see cref="CompletionArc"/>, so the turn still completes where it lands (and the end ahead is asked
    /// there), and the follower steers the tractor onto the pass up to that point. The planner's path ends where
    /// it joins the pass, often still in its last bend: completed 4 m before that, the tractor was handed to the
    /// pass in the bend, some 1 m off it and 30 degrees across, and the guidance line stepped across to it (the
    /// maintainer's drive of 2026-12-25, after a way round an obstacle). The pass ahead of a landing is the
    /// planner's landing room, inside the turn line.</summary>
    private const double LeadOut = CompletionArc - LeadOutSpacing;
    private const double LeadOutSpacing = 0.5;

    /// <summary>The planner's path with <see cref="LeadOut"/> of the pass landed on after it, to no further than the
    /// stretch's end.</summary>
    private static List<Vec3> WithLeadOut(ITurnPlanner planner, IReadOnlyList<Vec3> path, NextStretch onto)
    {
        var list = new List<Vec3>(path.Count + (int)(LeadOut / LeadOutSpacing) + 1);
        list.AddRange(path);
        if (path.Count == 0) return list;
        int pass = onto.Stretch.Pass, dir = (int)onto.Way;
        var stretches = planner.Stretches(pass);
        if (onto.Stretch.Index < 0 || onto.Stretch.Index >= stretches.Count) return list;
        var end = path[^1];
        double s0 = planner.Locate(new Vec2(end.Easting, end.Northing), pass, onto.Way).S;
        double room = Math.Min(LeadOut, (stretches[onto.Stretch.Index].Exit(onto.Way) - s0) * dir);
        for (double d = LeadOutSpacing; d <= room + 1e-9; d += LeadOutSpacing)
            list.Add(planner.PointOn(pass, s0 + dir * d, onto.Way));
        return list;
    }

    /// <summary>
    /// The turn being driven completes where it lands: when less than <see cref="CompletionArc"/> is left of its
    /// path (the path ends where it joins the pass landed on, and the follower's look-ahead is on that pass by
    /// then). Measured from the tractor's progress along the path: the nearest point is looked for only a little
    /// ahead of the last one, since a turn's end runs back beside the pass it left, a pass width from its start,
    /// and the nearest point of the whole path would be there within the turn's first metres. From then the pass
    /// is followed, the way and the stretch the turn's (<see cref="Landed"/>).
    /// </summary>
    private void DriveTurn(in YouTurnStateMachine.TickContext ctx, GuidanceWorkingState guidance, YouTurnWorkingState turn,
        YouTurnEffects effects, IPlannerView view)
    {
        if (_turn is not { Driven: true } driven) return;
        var path = driven.Path;
        var at = ctx.CurrentPosition;
        int last = Math.Min(path.Count - 1, driven.Progress + ProgressWindow), best = driven.Progress;
        double bestD = double.MaxValue;
        for (int i = driven.Progress; i <= last; i++)
        {
            double dx = path[i].Easting - at.Easting, dy = path[i].Northing - at.Northing, d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        driven.Progress = best;
        double remaining = 0;
        for (int i = best; i < path.Count - 1; i++)
        {
            double dx = path[i + 1].Easting - path[i].Easting, dy = path[i + 1].Northing - path[i].Northing;
            remaining += Math.Sqrt(dx * dx + dy * dy);
        }
        if (remaining >= CompletionArc) return;
        _logger.LogDebug("[YouTurn] Planner turn completed, {Arc:F1}m of its path left", remaining);
        Complete(driven, guidance, turn, effects);
        TellDriven(view);
    }

    /// <summary>A turn driven to its end: the stretch left and the one landed on are the planner's driving too. A turn
    /// that left its pass early left the end of it unworked (an obstacle at the end of the next pass puts the landing
    /// past it, and the turn begins in the crop): the operator is told which pass and how much, since the headland laps
    /// don't reach it and the stretch counts as worked (#1113).</summary>
    private void TellDriven(IPlannerView view)
    {
        if (_drove is not { } d) return;
        _drove = null;
        double left = view.TurnDriven(d.From, d.Way, d.LeftAt, d.Onto);
        if (left > 0)
            _leftUntold = OperatorText.Say("The U-turn left pass {pass} early: {length} at its end is not worked.",
                OperatorText.Words("pass", AgOpenWeb.Services.Pipeline.GuidanceStep.PassName(d.From.Pass)), OperatorText.Metres("length", left));
    }

    /// <summary>Less than this inside the headland line is the line's own rounding.</summary>
    private const double NarrowHeadlandTolerance = 0.5;

    /// <summary>A turn taken that leaves its pass before the headland line, or comes onto the next pass after it:
    /// the headland is narrower than the turn needs, and the end of the pass is worked with the implement already
    /// turning (the sections go by the headland line). The turn is as designed, a limit and not a fault; the operator
    /// is told by how much and what to change, as the method before the planner told it, when the turn is driven
    /// (<see cref="TellNarrow"/>) and once for a set-up, not at every turn (#1344: a 6 m drill, 8 m radius, 18 m headland, twenty turns and not a word).</summary>
    private OperatorText? NarrowHeadland(IReadOnlyList<Vec3> path)
    {
        if (_workHeadland is not { Count: >= 3 } line || path.Count < 2) return null;
        double leaves = HeadlandShortBy(path[OffThePass(path, fromStart: true)], line);
        double lands = HeadlandShortBy(path[OffThePass(path, fromStart: false)], line);
        if (Math.Max(leaves, lands) <= NarrowHeadlandTolerance) return null;
        return leaves >= lands
            ? OperatorText.Say("Headland too narrow for the U-turns: this one leaves the pass {length} before the headland line, still working. Widen the headland or reduce the U-turn radius.",
                OperatorText.Metres("length", leaves))
            : OperatorText.Say("Headland too narrow for the U-turns: this one comes onto the next pass {length} after the headland line, where the work has begun. Widen the headland or reduce the U-turn radius.",
                OperatorText.Metres("length", lands));
    }

    /// <summary>A path this far beside the pass has left it (or has not come onto it yet).</summary>
    private const double OffThePassMetres = 0.1;

    /// <summary>The last point of a turn's path that is still on the pass it leaves (<paramref name="fromStart"/>), or
    /// the first that is on the pass it lands on: a path begins and ends with a run along its pass, and the implement
    /// is on its line there.</summary>
    private static int OffThePass(IReadOnlyList<Vec3> path, bool fromStart)
    {
        int first = fromStart ? 0 : path.Count - 1, step = fromStart ? 1 : -1;
        var on = path[first];
        double sin = Math.Sin(on.Heading), cos = Math.Cos(on.Heading);
        int last = first;
        for (int i = first + step; i >= 0 && i < path.Count; i += step)
        {
            double beside = (path[i].Easting - on.Easting) * cos - (path[i].Northing - on.Northing) * sin;
            if (Math.Abs(beside) > OffThePassMetres) break;
            last = i;
        }
        return last;
    }

    /// <summary>How far inside the headland line (in the cultivated area) an end of a turn is, when a wider headland
    /// is what it lacks: 0 in the headland, and 0 further in than the headland is wide there. An end that deep is
    /// not at the headland at all (a turn round an obstacle in the field, a pass that ends in the crop): twice the
    /// headland would not hold it, and the pass end it leaves has its own message (#1113).</summary>
    private double HeadlandShortBy(Vec3 end, IReadOnlyList<Vec3> line)
    {
        double inside = YouTurnStateMachine.TurnStartInsideHeadlandLine(end, line);
        if (inside <= NarrowHeadlandTolerance) return 0;
        if (_fieldBoundary?.OuterBoundary is not { IsValid: true } outer) return inside;
        double best = double.MaxValue;
        var pts = outer.Points;
        for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++)
        {
            double px = pts[j].Easting, py = pts[j].Northing, dx = pts[i].Easting - px, dy = pts[i].Northing - py, l2 = dx * dx + dy * dy;
            double t = l2 < 1e-12 ? 0 : Math.Clamp(((end.Easting - px) * dx + (end.Northing - py) * dy) / l2, 0, 1);
            double ex = px + t * dx - end.Easting, ey = py + t * dy - end.Northing;
            best = Math.Min(best, ex * ex + ey * ey);
        }
        double headlandThere = Math.Sqrt(best) - inside;
        return inside <= headlandThere ? inside : 0;
    }

    /// <summary>The turn is being driven: what <see cref="NarrowHeadland"/> found of it is told, the first time for this
    /// headland line, radius and distance from the boundary. (A turn planned and never driven tells nothing.)</summary>
    private void TellNarrow(PlannedTurn t)
    {
        if (t.Narrow is not { } narrow || _workHeadland is not { } line) return;
        var now = (line, _config.Guidance.UTurnRadius, _config.Guidance.UTurnDistanceFromBoundary);
        if (ReferenceEquals(_narrowToldFor.Line, line) && _narrowToldFor.Radius == now.Item2 && _narrowToldFor.FromBoundary == now.Item3) return;
        _narrowToldFor = now;
        _narrowUntold = narrow;
    }

    /// <summary>The operator told something that is not a refusal: no sound of a turn that failed.</summary>
    private void Notice(YouTurnEffects effects, OperatorText what)
    {
        _logger.LogDebug("[YouTurn] Planner: {What}", what);
        effects.StatusMessage = what.Wire;
        effects.TellOperator = true;
    }

    /// <summary>The turn is driven: the guidance is on the pass it landed on. The planner's order is read from
    /// what is worked, so there is no pattern to move on.</summary>
    private void Complete(PlannedTurn driven, GuidanceWorkingState guidance, YouTurnWorkingState turn, YouTurnEffects effects)
    {
        int target = driven.Onto.Stretch.Pass;
        _logger.LogDebug("[YouTurn] Turn complete! Jumping to path {Target} (was {Cur})", target, guidance.HowManyPathsAway);
        guidance.HowManyPathsAway = target;
        // The way the new pass is driven is the turn's.
        guidance.IsHeadingSameWay = driven.Onto.Way == Along.WithTrack;
        _landed = (driven.Onto, driven.LandsAt);
        if (driven.From is { } from) _drove = (from.Stretch, from.Way, driven.LeavesAt, driven.Onto);
        _turn = null;
        _end = null;
        _turnsMade++;

        double widthMinusOverlap = _config.ActualToolWidth - _config.Tool.Overlap;
        turn.LastTurnWasLeft = driven.IsTurnLeft;
        turn.PlannedNextPath = null;
        turn.HeldDirectionLeft = null;
        turn.NextUTurnDirectionLeftOverride = null;
        turn.HasCompletedFirstTurn = true;
        turn.YouTurnCounter = 10;

        effects.SyncTurnPathToMap = true;
        effects.SyncNextTrackToMap = true;
        effects.IsInYouTurnMapFlag = false;
        effects.TurnCompleted = true;
        Status(effects, $"Following path {target} ({widthMinusOverlap * Math.Abs(target):F1}m offset)");
    }

    private TractorZone Zone(double easting, double northing, Boundary? boundary, IReadOnlyList<Vec3> turnLine)
    {
        if (turnLine.Count >= 3 && _headlandIndex.Contains(turnLine, easting, northing)) return TractorZone.InCultivatedArea;
        if (boundary?.OuterBoundary is { IsValid: true } outer && outer.IsPointInside(easting, northing)) return TractorZone.InHeadland;
        return TractorZone.OutsideBoundary;
    }

    // ── The manual turn (2.3c) ────────────────────────────────────────────────────────────────────

    /// <summary>How many times a manual turn is asked again when its answer comes too late to drive, or is dropped.</summary>
    private const int ManualAsksMost = 3;

    /// <summary>
    /// The manual U-turn button (Plans/UTURN_PLANNER_BUILD_PLAN.md, 2.3c): a turn from where the tractor is, to the
    /// side pressed, onto the pass the skip says, asked of the planner on its worker
    /// (<see cref="ITurnPlanner.ManualTurn"/>), and driven as soon as it is answered. Every way out but a turn asked
    /// or started tells the operator why.
    /// </summary>
    private void PressManual(bool turnLeft, bool engaged, in YouTurnStateMachine.TickContext ctx, GuidanceWorkingState guidance,
        YouTurnWorkingState turn, IPlannerView view, YouTurnEffects effects)
    {
        effects.TellOperator = true;
        var track = ctx.SelectedTrack;
        if (!engaged || track == null)
        {
            effects.StatusMessage = OperatorText.Say("Enable autosteer first").Wire;
            return;
        }
        if (Turning)
        {
            effects.StatusMessage = OperatorText.Say("U-turn already in progress").Wire;
            return;
        }
        if (track.Points.Count < 2)
        {
            effects.StatusMessage = OperatorText.Say("Invalid track").Wire;
            return;
        }

        // An automatic turn planned and not yet driven gives way to the button, as in the present method.
        if (_turn != null)
        {
            effects.SyncTurnPathToMap = true;
            effects.SyncNextTrackToMap = true;
        }
        _end?.CallOff();
        DropPlanned(turn);
        CallOffManual();

        var position = ctx.CurrentPosition;
        double headingDiff = Wrap(position.Heading * Math.PI / 180.0 - TrackHeadingAt(track, position));
        // Just landed, the way is the turn's (the tractor may still be coming round).
        if (_landed == null) guidance.IsHeadingSameWay = Math.Abs(headingDiff) < Math.PI / 2;

        var way = guidance.IsHeadingSameWay ? Along.WithTrack : Along.AgainstTrack;
        // Left of the way driven is the lower passes driving with the track, the higher against it.
        _manual = new ManualAsk(turnLeft, guidance.HowManyPathsAway, way, turnLeft == (way == Along.WithTrack) ? -1 : 1);
        _logger.LogDebug("[ManualYouTurn] Asked of the planner: {Dir} from pass {Pass} ({Way})",
            turnLeft ? "left" : "right", _manual.Pass, _manual.Way);
        AskManual(_manual, in ctx, view);
        effects.TellOperator = false;
        // The planner may have answered already (it answers on the asker's thread in the tests).
        PollManual(in ctx, track, guidance, turn, effects, view);
    }

    private static void AskManual(ManualAsk manual, in YouTurnStateMachine.TickContext ctx, IPlannerView view)
    {
        manual.Asks++;
        var p = ctx.CurrentPosition;
        var pose = new Vec3(p.Easting, p.Northing, p.Heading * Math.PI / 180.0);
        manual.Question = view.AskManual(new ManualTurnRequest(pose, manual.Pass, manual.Way, manual.Across, Math.Max(0, ctx.UTurnSkipRows) + 1, Ahead(in ctx)));
    }

    /// <summary>The manual turn asked for is no longer wanted: AutoSteer off, the track gone or changed.</summary>
    private void CallOffManual()
    {
        _manual?.Question?.CallOff();
        _manual = null;
    }

    /// <summary>The manual turn's answer, once it has come: the turn driven, asked again, or the operator told why not.</summary>
    private void PollManual(in YouTurnStateMachine.TickContext ctx, Models.Track.Track track, GuidanceWorkingState guidance,
        YouTurnWorkingState turn, YouTurnEffects effects, IPlannerView view)
    {
        if (_manual is not { Question: { IsDone: true } question } manual) return;
        _manual = null;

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
                if (AskManualAgain(manual, in ctx, view)) return;
                TellManual(effects, OperatorText.Say("No U-turn: the tractor passed where the turn would start before it was found - press again."));
                return;
            }
            var landWay = manual.Way == Along.WithTrack ? Along.AgainstTrack : Along.WithTrack;
            StartManual(manual, track, guidance, turn, effects, view, answer, path, new NextStretch(lands, landWay));
            return;
        }
        if (question.IsDropped)
        {
            // The field, the track or a setting changed while it was searched: asked of the planner made for them.
            if (view.Failure is { } failure)
                TellManual(effects, OperatorText.Say("No U-turn: the turns could not be planned for this field - {why}", OperatorText.Words("why", failure)));
            else if (!AskManualAgain(manual, in ctx, view))
                TellManual(effects, OperatorText.Say("No U-turn: the field or track changed while the turn was searched - press again."));
            return;
        }
        var why = question.Answer?.Refusal;
        _logger.LogDebug("[ManualYouTurn] Planner: no turn: {Why}", why?.Sentence());
        TellManual(effects, OperatorText.Say("No U-turn:").Then(why?.Text() ?? OperatorText.Say("No turn was found.")));
    }

    private bool AskManualAgain(ManualAsk manual, in YouTurnStateMachine.TickContext ctx, IPlannerView view)
    {
        if (manual.Asks >= ManualAsksMost || !view.HasInputs) return false;
        _logger.LogDebug("[ManualYouTurn] Asked of the planner again, from where the tractor is now");
        _manual = manual;
        AskManual(manual, in ctx, view);
        return true;
    }

    private static void TellManual(YouTurnEffects effects, OperatorText why)
    {
        effects.StatusMessage = why.Wire;
        effects.TellOperator = true;
    }

    /// <summary>The planner's manual turn driven from now: aimed at the pass it lands on, as every planner turn, and
    /// started at once, as every manual turn. The work goes on to the side the operator turned.</summary>
    private void StartManual(ManualAsk manual, Models.Track.Track track, GuidanceWorkingState guidance, YouTurnWorkingState turn,
        YouTurnEffects effects, IPlannerView view, TurnAnswer answer, IReadOnlyList<Vec3> path, NextStretch onto)
    {
        _turn = new PlannedTurn(view.Planner is { } planner ? WithLeadOut(planner, path, onto) : path.ToList(), onto, answer.LeavesAt, answer.LandsAt)
        {
            Driven = true,
        };
        Aim(_turn, track, TrackHeadingAt(track, new Position { Easting = path[0].Easting, Northing = path[0].Northing }), guidance, effects, "Manual");
        turn.YouTurnCounter = 0;
        turn.HeldDirectionLeft = null;
        turn.NextUTurnDirectionLeftOverride = null;
        _across = manual.Across;
        effects.SyncTurnPathToMap = true;
        effects.SyncNextTrackToMap = true;
        effects.IsInYouTurnMapFlag = true;
        effects.StatusMessage = $"Manual {(manual.Left ? "left" : "right")} U-turn started";
        effects.TellOperator = false;
        _logger.LogDebug("[ManualYouTurn] Planner: pass {From} to {To}, {Length:F0} m, leaving at {Leaves:F1} m",
            manual.Pass, onto.Stretch, answer.Length, answer.LeavesAt);
    }
}
