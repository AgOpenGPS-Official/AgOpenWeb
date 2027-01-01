// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// When, in a U-turn, was the tractor on the pass the turn lands on? Fix by fix through the turn:
/// the tractor is "on a pass" when it is on a pass line other than the one it left, facing the
/// other way, inside the cultivated area. The turn has landed from the start of the last run of
/// such fixes on one pass that lasts until AgOpenWeb ends the turn.
/// The planner's turn is not always a loop from one pass to the next. At a slanted or stepped end
/// it loops, then runs along the turn line to where the next pass starts (J1 on Olival, turn 10:
/// 116 m, pass 3 to pass 4). At the top of the loop the tractor is for a second on the line of a
/// pass two over, straight, in the crop; the first such fix was taken for the landing, and the 36 s
/// along the turn line after it were reported as a turn kept going (TURN-ENDS-LATE, 30 jobs, #1077).
/// </summary>
public sealed class LandedOnPassWatch
{
    /// <summary>On the line within this of it, and within this heading, to start a run.</summary>
    public const double OnLineM = 0.3, AlignedDeg = 5;
    /// <summary>A run ends when the tractor is this far off the line or the heading: AutoSteer coming
    /// onto the line swings a few decimetres either side of it.</summary>
    public const double OffLineM = 1.0, NotAlignedDeg = 15;

    private int _pass;
    private double _since = -1;

    /// <summary>Seconds into the turn since when the tractor has been on the pass it is on now; -1
    /// when it is on none.</summary>
    public double Since => _since;

    /// <param name="seconds">Seconds into the turn.</param>
    /// <param name="passesOver">How many passes from the one the turn left (signed, rounded).</param>
    /// <param name="offLineM">How far from that pass's line.</param>
    /// <param name="headingOffDeg">The heading against the way back along the passes.</param>
    /// <param name="inCultivatedArea">The tractor is inside the cultivated area.</param>
    public void Fix(double seconds, int passesOver, double offLineM, double headingOffDeg, bool inCultivatedArea)
    {
        bool running = _since >= 0;
        if (passesOver == 0 || !inCultivatedArea) { _since = -1; return; }
        if (running && passesOver == _pass && offLineM < OffLineM && headingOffDeg < NotAlignedDeg) return;
        if (offLineM < OnLineM && headingOffDeg < AlignedDeg) { _pass = passesOver; _since = seconds; }
        else _since = -1;
    }
}
