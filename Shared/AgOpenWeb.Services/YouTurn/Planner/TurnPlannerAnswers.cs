// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.YouTurn.Planner;

// ── Question 1: the passes ──────────────────────────────────────────────────────────────────────

/// <summary>One stretch of a pass: <paramref name="Index"/> counts the pass's stretches from 0 the
/// way the track runs.</summary>
public readonly record struct StretchId(int Pass, int Index)
{
    public override string ToString() => Index > 0
        ? FormattableString.Invariant($"pass {Pass} stretch {Index + 1}")
        : FormattableString.Invariant($"pass {Pass}");
}

/// <summary>What ends a stretch of pass.</summary>
public enum EndCause
{
    /// <summary>The fence, less the U-turn distance.</summary>
    Fence,
    /// <summary>An obstacle, less the U-turn distance.</summary>
    Obstacle,
    /// <summary>The track itself ends here (a curve's end).</summary>
    LineEnd,
    /// <summary>Nothing: the pass is a ring that lies in the field all the way round (a closed track,
    /// a pivot's circle). It is driven round and round, and no turn is made from it.</summary>
    NoEnd,
}

/// <summary>One end of a stretch.</summary>
/// <param name="Cause">What ends the stretch here.</param>
/// <param name="CanLand">Whether a turn may land at this end, to drive the stretch from here.</param>
/// <param name="WhyNot">When it may not: the reason. Null when it may.</param>
public sealed record StretchEnd(EndCause Cause, bool CanLand, TurnRefusal? WhyNot = null);

/// <summary>
/// A part of a pass that can be worked: the tractor on it is in the field, the U-turn distance from
/// the fence and from every obstacle, and where the fence is hard the implement fits. A pass that
/// leaves the field and comes back, or meets an obstacle, has more than one.
/// </summary>
/// <param name="From">Where it starts, metres along the pass the way the track runs
/// (<see cref="ITurnPlanner.PointOn"/> gives the point).</param>
/// <param name="To">Where it ends; more than <paramref name="From"/>.</param>
/// <param name="Low">Its end at <paramref name="From"/>.</param>
/// <param name="High">Its end at <paramref name="To"/>.</param>
/// <param name="Only">The one way it may be driven; null when it is the same stretch both ways.</param>
public sealed record Stretch(StretchId Id, double From, double To, StretchEnd Low, StretchEnd High, Along? Only = null)
{
    public double Length => To - From;

    /// <summary>Whether the stretch may be driven <paramref name="way"/>. With a tool to one side the
    /// tractor drives a pass on one side of it going and the other coming back, so beside a fence or
    /// an obstacle a pass can have stretches for one way only (<see cref="Only"/>); they lie over
    /// the stretches of the other way, and ground worked on one is worked on the others.</summary>
    public bool Allows(Along way) => Only == null || Only == way;

    /// <summary>The end reached driving <paramref name="way"/>.</summary>
    public StretchEnd EndAhead(Along way) => way == Along.WithTrack ? High : Low;

    /// <summary>Where along the pass the stretch is entered when driven <paramref name="way"/>.</summary>
    public double Entry(Along way) => way == Along.WithTrack ? From : To;

    /// <summary>Where along the pass it is left when driven <paramref name="way"/>.</summary>
    public double Exit(Along way) => way == Along.WithTrack ? To : From;

    /// <summary>
    /// Whether a turn may land on this stretch to drive it <paramref name="landWay"/>, coming off
    /// <paramref name="from"/> driven <paramref name="fromWay"/>: with the landing room at the end
    /// it is entered at, or, in a corner that widens, with less when that is still more than the
    /// run the tractor is on has at the end it leaves by (the work goes on into the longer passes;
    /// where the corner narrows there is no landing).
    /// </summary>
    public bool CanBeLandedOn(Along landWay, Stretch? from = null, Along fromWay = Along.WithTrack)
    {
        var entry = landWay == Along.WithTrack ? Low : High;
        if (entry.CanLand) return true;
        return from?.EndAhead(fromWay) is { CanLand: false, WhyNot: { Reason: RefusalReason.NoRoomToLand } driven }
            && entry.WhyNot is { Reason: RefusalReason.NoRoomToLand } here && here.Have > driven.Have;
    }
}

// ── Question 2: where this stretch ends ─────────────────────────────────────────────────────────

/// <summary>Where a point on a pass is, of the pass's stretches.</summary>
public enum PlaceKind
{
    /// <summary>On a stretch.</summary>
    OnStretch,
    /// <summary>On none, with one ahead: before the first stretch (driving in from the fence), or
    /// between two (a notch in the fence, beside an obstacle).</summary>
    BeforeStretch,
    /// <summary>On none and none ahead: past the pass's last stretch the way it is driven.</summary>
    PastLastStretch,
    /// <summary>The pass has no stretch at all.</summary>
    NoStretch,
}

/// <summary>The answer to "where is the tractor on this pass, and where does the pass end ahead".
/// The warnings before the end of a pass read this.</summary>
/// <param name="Stretch">The stretch the point is on, or the one ahead of it; null when there is none.</param>
/// <param name="S">The point, metres along the pass the way the track runs.</param>
/// <param name="ToEnd">Metres to the end ahead of <paramref name="Stretch"/>, the way driven; 0 when
/// there is no stretch.</param>
/// <param name="ToStretch">Metres to the start of <paramref name="Stretch"/>; 0 when on it.</param>
public sealed record Place(PlaceKind Kind, StretchId? Stretch, double S, double ToEnd, double ToStretch, EndCause? EndAhead);

// ── Question 3: which stretch comes next ────────────────────────────────────────────────────────

/// <summary>The order the passes are worked in.</summary>
public enum TurnOrder
{
    /// <summary>The next pass each time, <see cref="TurnMode.SkipRows"/> passes left out between.</summary>
    Normal,
    /// <summary>Alternate skip: out by the skip, back to fill in.</summary>
    Alternate,
    /// <summary>The snake: every pass, nearest unworked first, never onto worked ground.</summary>
    Snake,
}

/// <summary>The mode the operator drives in. In <see cref="TurnOrder.Normal"/> with rows skipped the
/// passes left out are the operator's choice: no answer of the planner ever lands on one.</summary>
public sealed record TurnMode(TurnOrder Order, int SkipRows = 0);

/// <summary>
/// What of a drive the planner must be told, since it keeps none of it: the stretches worked, and
/// which way over the passes the work goes.
/// </summary>
/// <param name="Worked">The stretches driven so far, the one the tractor is on included.</param>
/// <param name="Across">+1 when the work goes to higher pass numbers (to the right of A to B), -1 to
/// lower: the first turn's side, or the operator's arrow.</param>
/// <param name="TurnsMade">How many turns have been driven.</param>
public sealed record DriveState(IReadOnlySet<StretchId> Worked, int Across, int TurnsMade = 0);

/// <summary>A stretch to turn onto, and the way it is then driven.</summary>
public readonly record struct NextStretch(StretchId Stretch, Along Way);

/// <summary>Why the order has nothing more.</summary>
public enum OrderEnd
{
    /// <summary>There is more: <see cref="NextAnswer.Candidates"/> is not empty.</summary>
    None,
    /// <summary>The order has no stretch more to turn onto.</summary>
    FieldDone,
    /// <summary>The stretch asked from is not one of the planner's.</summary>
    NoPassThatWay,
}

/// <summary>The answer to "which stretch next": the stretches to try, the mode's choice first. The
/// caller asks for a turn onto each in order and takes the first that is found.</summary>
public sealed record NextAnswer(IReadOnlyList<NextStretch> Candidates, OrderEnd End = OrderEnd.None);

/// <summary>The answer to "which side does the first turn go": the side with ground to work.</summary>
/// <param name="Across">+1 or -1 as <see cref="DriveState.Across"/>; 0 when neither side has ground.</param>
/// <param name="GroundHigher">Metres of the mode's next pass at this end on the +1 side that lie in
/// the work area; <paramref name="GroundLower"/> the same on the -1 side.</param>
public sealed record FirstSide(int Across, double GroundHigher, double GroundLower);

// ── Question 4: a turn ──────────────────────────────────────────────────────────────────────────

/// <summary>A turn asked for: from the end of one stretch onto another. The turn belongs to the end, not to
/// where the tractor is: the same end has the same turn whoever asks and from where
/// (<see cref="TurnPlanner.Turn"/>).</summary>
/// <param name="From">The stretch driven.</param>
/// <param name="Way">The way it is driven.</param>
/// <param name="To">The stretch to land on.</param>
/// <param name="LandWay">The way that stretch is then driven. The same pass and the same way is a
/// turn round an obstacle.</param>
/// <param name="NotBefore">The turn leaves the pass no earlier than this many metres along it: ahead of the
/// tractor by what it needs. Null: anywhere on the stretch.</param>
/// <param name="MaxPoses">This question's budget, when not <see cref="SearchOptions.MaxPoses"/>.</param>
/// <param name="KnownLinesOnly">A tractor waits on the answer: a way round an obstacle follows the line of the
/// pass beside it only where that line is known already, and no other pass is searched for it.</param>
public sealed record TurnRequest(StretchId From, Along Way, StretchId To, Along LandWay, double? NotBefore = null, int? MaxPoses = null, bool KnownLinesOnly = false);

/// <summary>A manual turn asked for: from where the tractor is now, to one side.</summary>
/// <param name="Pass">The pass the tractor is on.</param>
/// <param name="Across">+1 to turn towards higher pass numbers, -1 towards lower.</param>
/// <param name="PassesOver">How many passes over the turn lands (the skip + 1).</param>
/// <param name="Ahead">How far ahead of the tractor the turn leaves the pass, metres: what the tractor drives in
/// the answer time allowed (<see cref="SearchOptions.DrivenInAnswerTime"/>).</param>
public sealed record ManualTurnRequest(Vec3 Pose, int Pass, Along Way, int Across, int PassesOver, double Ahead, int? MaxPoses = null);

/// <summary>Why there is no turn.</summary>
public enum RefusalReason
{
    /// <summary>The pass has less than the landing room at this end.</summary>
    NoRoomToLand,
    /// <summary>The pass is not in the field at all.</summary>
    PassNotInField,
    /// <summary>The landing is in ground the rig cannot get to from here.</summary>
    NotReachable,
    /// <summary>The shortest turn found is longer than Max Turn Length.</summary>
    LongerThanMaxTurnLength,
    /// <summary>Every turn tried leaves the allowed ground or is tighter than the radius.</summary>
    NoTurnFits,
    /// <summary>The only turns that fit are ones no driver makes: they come round over the pass left, the pass
    /// landed on or themselves, or swing far out one way and back the other.</summary>
    NoTurnADriverMakes,
    /// <summary>The turn would have to begin behind the tractor.</summary>
    TooLateToStart,
    /// <summary>A manual turn asked for where the rig may not be in a turn: nearer the fence or an
    /// obstacle than the U-turn distance.</summary>
    NoRoomToTurnHere,
    /// <summary>The search's budget ran out with no turn found: not known whether there is one.</summary>
    BudgetSpent,
    /// <summary>The question was called off.</summary>
    Cancelled,
}

/// <summary>No turn, and why. <paramref name="Have"/> and <paramref name="Needed"/> are metres where
/// the reason has an amount (room to land, the turn's length).</summary>
public sealed record TurnRefusal(RefusalReason Reason, double Have = 0, double Needed = 0)
{
    /// <summary>The reason as a whole sentence for the operator, in English.</summary>
    public string Sentence() => Text().ToString();

    /// <summary>The reason as a sentence for the operator, translated by the page (each template a key of en.json).</summary>
    public OperatorText Text() => Reason switch
    {
        RefusalReason.NoRoomToLand => OperatorText.Say("The next pass has only {have} in the field at this end; {needed} is needed to turn onto it.",
            OperatorText.Metres("have", Have), OperatorText.Metres("needed", Needed)),
        RefusalReason.PassNotInField => OperatorText.Say("The next pass is not in the field."),
        RefusalReason.NotReachable => OperatorText.Say("The next pass cannot be reached from here."),
        RefusalReason.LongerThanMaxTurnLength => OperatorText.Say("The turn would be {needed} long; Max Turn Length is {have}.",
            OperatorText.Metres("needed", Needed), OperatorText.Metres("have", Have)),
        RefusalReason.NoTurnFits => OperatorText.Say("No turn fits between here and the next pass."),
        RefusalReason.NoTurnADriverMakes => OperatorText.Say("The only turn onto the next pass here swings far out and back or loops over the pass. Skipping passes gives room to turn."),
        RefusalReason.TooLateToStart => OperatorText.Say("The tractor is too near the end of the pass to start the turn."),
        RefusalReason.NoRoomToTurnHere => OperatorText.Say("There is no room to turn here: the tractor is too near the boundary or an obstacle."),
        RefusalReason.BudgetSpent => OperatorText.Say("No turn was found in the time allowed."),
        RefusalReason.Cancelled => OperatorText.Say("The turn was no longer needed."),
        _ => OperatorText.Say("No turn."),
    };
}

/// <summary>What ended a search.</summary>
public enum SearchStop
{
    /// <summary>Nothing was searched: the answer was known before (no room to land, not reachable, too far).</summary>
    NotSearched,
    /// <summary>The turn found is the cheapest there is: nothing left to look at could better it.</summary>
    BestProven,
    /// <summary>A turn was found and <see cref="SearchOptions.StopAfterNoGain"/> poses did not better it.</summary>
    NoGain,
    /// <summary>The budget of poses ran out.</summary>
    Budget,
    /// <summary>Every pose the rig can get to was looked at.</summary>
    NothingLeft,
    /// <summary>Asked backwards from the landing, no pose arrives at it: the turn's last bend does not fit.</summary>
    NothingArrives,
    /// <summary>The question was called off.</summary>
    Cancelled,
}

/// <summary>What a search did, for the cost figures and for finding out why.</summary>
/// <param name="Poses">Poses expanded.</param>
/// <param name="FoundAt">The pose at which the turn that was taken was found; 0 with no turn.</param>
/// <param name="Landings">How many places on the stretch the search could land at.</param>
/// <param name="Stop">What ended it.</param>
public sealed record SearchReport(int Poses, int FoundAt = 0, int Landings = 0, SearchStop Stop = SearchStop.NotSearched);

/// <summary>
/// The answer to "a turn": a path, or none and the reason. True of every path: forward only, no bend
/// tighter than the radius, the tractor the U-turn distance from fence and obstacles, beside a hard
/// fence or an obstacle the whole implement too, ending on the pass along it with the landing room
/// ahead.
/// </summary>
/// <param name="Path">The line the tractor drives, a point's heading in radians clockwise from
/// north. It begins on the pass driven, at or ahead of the tractor, and ends on the pass landed on.
/// Made new for every answer and never changed afterwards. Null when refused.</param>
/// <param name="Refusal">Null when there is a path.</param>
/// <param name="Lands">The stretch landed on.</param>
/// <param name="LeavesAt">Where the path leaves the pass driven, metres along that pass.</param>
/// <param name="LandsAt">Where it joins the pass landed on, metres along that pass.</param>
/// <param name="Length">The path's length from <paramref name="LeavesAt"/> to <paramref name="LandsAt"/>.</param>
/// <param name="PlainLength">The length of the plain turn between two passes this far apart, with no
/// field in the way: what <paramref name="Length"/> is judged against.</param>
public sealed record TurnAnswer(
    IReadOnlyList<Vec3>? Path,
    TurnRefusal? Refusal,
    StretchId? Lands,
    double LeavesAt,
    double LandsAt,
    double Length,
    double PlainLength,
    SearchReport Report)
{
    public static TurnAnswer Refused(TurnRefusal why, SearchReport? report = null) =>
        new(null, why, null, 0, 0, 0, 0, report ?? new SearchReport(0));
}
