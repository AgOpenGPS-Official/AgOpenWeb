// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// The U-turn planner (Plans/UTURN_PLANNER_BUILD_PLAN.md): one component that answers questions
/// about a field and never acts. It is made for one <see cref="PlannerInputs"/> (field, track, rig,
/// the operator's settings) and answers four questions: the passes, where this stretch ends, which
/// stretch comes next, and a turn.
/// <para>It keeps nothing of a drive: what is worked and which way the work goes are passed in
/// (<see cref="DriveState"/>). It knows nothing of the state machine, the GPS cycle or the
/// follower.</para>
/// <para><b>Thread.</b> A planner does not change once made, so any thread may ask it anything, and
/// two may ask at once. The same question has the same answer whenever and wherever it is asked.
/// <see cref="Turn"/> and <see cref="ManualTurn"/> search and may take seconds: they are asked off
/// the GPS cycle, with a cancellation. The other questions are lookups.</para>
/// </summary>
public interface ITurnPlanner
{
    /// <summary>What this planner was made for.</summary>
    PlannerInputs Inputs { get; }

    // ── 1. The passes ───────────────────────────────────────────────────────────────────────────

    /// <summary>The lowest and highest pass with a stretch in the field; null when no pass has one.</summary>
    (int Lowest, int Highest)? PassRange { get; }

    /// <summary>The stretches of a pass, the way the track runs; empty when it has none. With a tool to one
    /// side a pass can have stretches for one way only, which lie over those of the other way
    /// (<see cref="Stretch.Allows"/>): ground worked on one is worked on the others.</summary>
    IReadOnlyList<Stretch> Stretches(int pass);

    /// <summary>The point <paramref name="s"/> metres along a pass, on the line the tractor steers
    /// when driving it <paramref name="way"/> (beside the pass, with a tool to one side), heading
    /// that way.</summary>
    Vec3 PointOn(int pass, double s, Along way);

    /// <summary>The part of a stretch that is ground to work, in metres along its pass: from where the tool's line
    /// first lies inside the work area (the operator's headland line) to where it last does, to 5 m. A pass runs
    /// on to the turn line, through the headland. All of the stretch with no headland, and for a stretch with
    /// none of it inside (a pass in the headland band, which turns like any other).</summary>
    (double From, double To) WorkedPart(Stretch stretch);

    // ── 2. Where this stretch ends ──────────────────────────────────────────────────────────────

    /// <summary>Where a point is on a pass driven <paramref name="way"/>, and where the pass ends
    /// ahead of it.</summary>
    Place Locate(Vec2 position, int pass, Along way);

    // ── 3. Which stretch comes next ─────────────────────────────────────────────────────────────

    /// <summary>The side the first turn goes from a stretch driven <paramref name="way"/>: the side
    /// whose next pass has ground in the work area at the end ahead.</summary>
    FirstSide FirstTurnSide(StretchId on, Along way, TurnMode mode);

    /// <summary>The stretches to turn onto from the end ahead of <paramref name="from"/>, the mode's
    /// choice first. A stretch that ends at an obstacle with more of its pass beyond is followed by
    /// the rest of that pass, in every mode.</summary>
    NextAnswer Next(StretchId from, Along way, TurnMode mode, DriveState drive);

    // ── 4. A turn ───────────────────────────────────────────────────────────────────────────────

    /// <summary>A turn from the tractor on one stretch onto another, or the reason there is none.</summary>
    TurnAnswer Turn(TurnRequest request, CancellationToken cancel = default);

    /// <summary>A manual turn from where the tractor is now, or the reason there is none.</summary>
    TurnAnswer ManualTurn(ManualTurnRequest request, CancellationToken cancel = default);
}
