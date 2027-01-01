// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// Which ground did a U-turn carry the implement past? A turn takes the implement off its pass where
/// the turn starts and puts it on a pass where the turn ends; between the two, along the line, it is
/// on neither. On the pass it left that is from the start to as far along as the turn went; on the
/// pass it landed on, from there back to where the turn ended and the implement was still coming onto
/// its line (<see cref="JobRun.SettlingM"/>).
/// The planner's turns leave such ground by design (Plans/UTURN_PLANNER_BUILD_PLAN.md): a pass ends
/// where the tractor comes within the U-turn distance of an obstacle and the way round comes back to
/// the pass after it, a wedge either side of the obstacle; a turn at a slanted or stepped end leaves
/// its pass early or lands past the headland line. With sprayed ground either side such a wedge was
/// counted as a strip between passes (MISSED-STRIPS in 11 jobs of the nightly of 2027-01-01, the passes
/// meeting within 0.07 m in every one, #1077). It is said apart, by turn.
/// </summary>
public sealed class TurnGround
{
    public sealed class Span
    {
        public int Turn, PassLeft, PassLanded;
        /// <summary>The implement's centre along the line as the turn started and ended, and the
        /// furthest it went the way it was travelling when the turn started.</summary>
        public double VStart, VFar, VEnd;
        /// <summary>+1 when the implement travelled up the line as the turn started, -1 down it.</summary>
        public int Travel = 1;

        public bool Covers(int pass, double v, double settlingM)
        {
            if (pass == PassLeft && Between(v, VStart, VFar)) return true;
            if (pass != PassLanded) return false;
            // Back down the line after a turn onto another pass; on along it after a way round onto the same one.
            int on = PassLanded == PassLeft ? Travel : -Travel;
            return Between(v, VFar, VEnd + on * settlingM);
        }

        private static bool Between(double v, double a, double b) => v >= Math.Min(a, b) && v <= Math.Max(a, b);
    }

    private readonly List<Span> _spans = new();
    private Span? _cur;

    public IReadOnlyList<Span> Spans => _spans;

    /// <summary>A turn starts: the pass the implement is on, where along the line, and which way it travels.</summary>
    public void Start(int turn, int pass, double v, bool upTheLine) =>
        _cur = new Span { Turn = turn, PassLeft = pass, PassLanded = pass, VStart = v, VFar = v, VEnd = v, Travel = upTheLine ? 1 : -1 };

    /// <summary>The implement's centre along the line, each fix of the turn.</summary>
    public void Fix(double v)
    {
        if (_cur is not { } s) return;
        if ((v - s.VFar) * s.Travel > 0) s.VFar = v;
        s.VEnd = v;
    }

    /// <summary>The turn ended, the implement on this pass.</summary>
    public Span? End(int passLanded)
    {
        if (_cur is not { } s) return null;
        s.PassLanded = passLanded;
        _spans.Add(s);
        _cur = null;
        return s;
    }

    /// <summary>The turn that carried the implement past this point of a pass, or 0.</summary>
    public int TurnPast(int pass, double v, double settlingM)
    {
        foreach (var s in _spans)
            if (s.Covers(pass, v, settlingM)) return s.Turn;
        return 0;
    }
}
