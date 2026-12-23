// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// Did the implement go back over ground it had worked? Fix by fix, outside the U-turns, the real
/// implement's pass and where it is along the line, in 1 m bins: a visit is the run of fixes on one
/// pass, and its re-driven metres are the bins it drove over that an earlier visit to the pass had
/// sprayed. Driven, not sprayed: section control shuts the valves over worked ground, so a re-drive
/// sprays nothing and only shows in the driving.
/// A pass is not one piece of work. The planner works a pass in stretches (a bay or an obstacle cuts
/// it), and comes back to a pass for a stretch it has not worked (#1077: W1 on Baetas went to pass 5
/// three times, each on its own piece of the line, and was reported as turning onto a worked pass).
/// </summary>
public sealed class WorkedGroundTally
{
    /// <summary>Re-driven metres a visit may have: where two stretches of a pass meet, and the
    /// implement settling onto its line, overlap a few metres. Above it the visit is reported.</summary>
    public const int AllowedM = 10;

    public sealed class Visit
    {
        public int Pass;
        /// <summary>The U-turns started before the visit: the turn that brought the implement here.</summary>
        public int AfterTurn;
        public double StartSeconds;
        public readonly HashSet<int> Driven = new();
        /// <summary>Bins driven that an earlier visit to the pass sprayed.</summary>
        public readonly HashSet<int> Redriven = new();
        internal readonly HashSet<int> SprayedNow = new();
        public int RedrivenM => Redriven.Count;
    }

    private readonly Dictionary<int, HashSet<int>> _sprayed = new();
    private Visit? _cur;

    public readonly List<Visit> Visits = new();

    /// <param name="pass">The real implement's pass; <see cref="int.MinValue"/> when not known.</param>
    /// <param name="alongM">Where the implement is along the line, in metres.</param>
    public void Fix(int pass, double alongM, bool inTurn, bool spraying, int turnsStarted, double seconds)
    {
        if (inTurn || pass == int.MinValue || double.IsNaN(alongM)) { End(); return; }
        if (_cur == null || _cur.Pass != pass)
        {
            End();
            _cur = new Visit { Pass = pass, AfterTurn = turnsStarted, StartSeconds = seconds };
        }
        int bin = (int)Math.Floor(alongM);
        _cur.Driven.Add(bin);
        if (!_cur.SprayedNow.Contains(bin) && _sprayed.TryGetValue(pass, out var before) && before.Contains(bin))
            _cur.Redriven.Add(bin);
        if (spraying) _cur.SprayedNow.Add(bin);
    }

    /// <summary>Ends the visit under way (the job's end).</summary>
    public void End()
    {
        if (_cur == null) return;
        if (!_sprayed.TryGetValue(_cur.Pass, out var s)) _sprayed[_cur.Pass] = s = new();
        s.UnionWith(_cur.SprayedNow);
        Visits.Add(_cur);
        _cur = null;
    }

    /// <summary>The visits that went back over more worked ground than <see cref="AllowedM"/>.</summary>
    public IEnumerable<Visit> Redrives => Visits.Where(v => v.RedrivenM > AllowedM);
}
