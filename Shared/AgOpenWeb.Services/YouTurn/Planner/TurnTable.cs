// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>A setting of the operator's that, changed, would give an end with no turn a turn (each tried alone).</summary>
[Flags]
public enum TurnHelp
{
    None = 0,
    /// <summary>The fence soft: the implement may swing over it in a turn.</summary>
    SoftBoundary = 1,
    /// <summary>Half the U-turn distance from the boundary.</summary>
    HalfDistance = 2,
    /// <summary>No Settling distance (the setting <c>UTurnExtension</c>): no straight run asked for on the pass landed on.</summary>
    NoExtension = 4,
}

/// <summary>The settings that would give one turn asked for (<see cref="TurnTable.HelpFor(TurnRequest, CancellationToken)"/>).</summary>
public sealed record TurnHelpFound(TurnHelp Would);

/// <summary>What the table of turns is filled for: the mode driven, and the pass the tractor is on (the ends
/// nearest it are filled first).</summary>
public sealed record FillHint(TurnMode Mode, int Pass);

/// <summary>
/// The turns of one planner's stretch ends, kept as they are found (Plans/UTURN_PLANNER_WIRING_PLAN.md, "The table
/// of turns"). A turn belongs to the end of a stretch, not to where the tractor is or what is worked
/// (<see cref="TurnPlanner.Turn(TurnRequest, CancellationToken)"/>), so once found it is the answer for as long as
/// the planner lives, and a turn asked for is looked up (<see cref="Lookup"/>) before it is searched. A search
/// costs up to a second or two on the hardware supported: found only when the tractor came onto a stretch, a turn
/// that must leave the pass a few metres on was answered after the tractor had passed it.
/// <para><b>Filled ahead</b> (<see cref="FillStep"/>, one search a call, on the planner's worker while it has
/// nothing asked of it), for the ends a mode can ask about, round the tractor first and then the rest of the field nearest first, each in two rounds. The
/// quick round searches each end with <see cref="QuickPoses"/> poses: over the corpus that finds a turn for nine
/// ends in ten that have one, a whole field in a second or so on the Pi 4B where the whole search takes up to
/// minutes. The whole round then gives every end the search's own answer: the best turn, or that there is none.
/// A quick turn is a turn that fits, only not always the best; the best one takes its place in the table when it
/// is found, and a turn already given to an asker is the asker's to keep. Last, the deep round: an end the search
/// refused only because its poses ran out (the answer time allowed is for a tractor waiting on the answer) is
/// searched with <see cref="DeepPoses"/>, since nothing waits on the filling. And when all that is done, the ends
/// left with no turn are asked again of planners made with one of the operator's settings changed
/// (<see cref="TurnHelp"/>), so that the operator can be told what would give a turn there
/// (<see cref="HelpFor"/>).</para>
/// <para><b>The ends filled</b> are those of a field with nothing worked: from each stretch, each way and to each
/// side, the pass a step over (the mode's step, and for the alternate and the snake the passes they fill in on),
/// the candidates in order to the first with a turn, and the rest of the same pass beyond an obstacle. What the
/// drive asks that is not there (the order depends on what is worked) is searched as it was, and kept.</para>
/// <para><b>Thread.</b> The answers are read from any thread (<see cref="Lookup"/>; in the app the GPS cycle's
/// worker) and written by the one thread that searches (<see cref="Search"/>, <see cref="FillStep"/>: the planner
/// service's worker): a concurrent map of answers that never change once made. The filling's own state (which end
/// comes next) is that one thread's.</para>
/// </summary>
public sealed class TurnTable
{
    /// <summary>The poses a quick search may expand. Walked over the corpus (2026-12-08, 370,813 ends): 50 finds a
    /// turn for 91 % of the ends that have one, 100 for 93 %, 300 for 96 %, at 0.3 / 0.5 / 1.2 s for the median
    /// field on the Pi 4B.</summary>
    public const int QuickPoses = 100;

    /// <summary>The poses of the deep round: ten times what an asked search may expand. Measured on a quarter of the
    /// corpus (2026-12-09, 81,336 ends of fields with nothing worked): of the 4,828 ends with no turn, 9 % have one
    /// at this budget.</summary>
    public const int DeepPoses = 10 * SearchOptions.DefaultMaxPoses;

    /// <summary>How many stretches of the pass a step over are filled from one end: with stretches worked the
    /// nearest is not always the one asked.</summary>
    private const int StretchesAPass = 3;

    private readonly record struct Key(StretchId From, Along Way, StretchId To, Along LandWay);

    /// <summary>The end's own turn (asked with no <see cref="TurnRequest.NotBefore"/>), and the round it is from
    /// (<see cref="Quick"/>, <see cref="Whole"/>, <see cref="Deep"/>); a search that did not run out of its poses
    /// answers for every round. A quick turn fits; a quick refusal says nothing.</summary>
    private sealed record Entry(TurnAnswer OfTheEnd, int Round)
    {
        public bool Final => Round >= Whole;
    }

    private const int Quick = 0, Whole = 1, Deep = 2, Advise = 3;
    private static int? PosesOf(int round) => round == Quick ? QuickPoses : round == Deep ? DeepPoses : null;

    private readonly TurnPlanner _planner;
    private readonly ConcurrentDictionary<Key, Entry> _turns = new();
    private readonly ConcurrentDictionary<Key, TurnHelp> _help = new();
    private long _hits, _misses, _notThere, _quickFoundNone, _later;

    internal TurnTable(TurnPlanner planner) => _planner = planner;

    /// <summary>Turns asked for that the table answered, and that had to be searched.</summary>
    public long Hits => Interlocked.Read(ref _hits);
    /// <inheritdoc cref="Hits"/>
    public long Misses => Interlocked.Read(ref _misses);

    /// <summary>Of <see cref="Misses"/>: the end was not in the table; the quick search had found nothing for it and
    /// the whole one had not come to it; the end's turn leaves before the tractor could take it (or the tractor is
    /// past the end), so a later one is searched.</summary>
    public (long NotThere, long QuickFoundNone, long Later) Missed =>
        (Interlocked.Read(ref _notThere), Interlocked.Read(ref _quickFoundNone), Interlocked.Read(ref _later));

    /// <summary>The ends the table has an answer for.</summary>
    public int Count => _turns.Count;

    /// <summary>For an end the table has no turn for (asked by its first candidate): which of the operator's settings
    /// would give it one; null when that is not worked out (yet), <see cref="TurnHelp.None"/> when none would.</summary>
    public TurnHelp? HelpFor(StretchId from, Along way, StretchId to, Along landWay) =>
        _help.TryGetValue(new Key(from, way, to, landWay), out var help) ? help : null;

    // ── Asked ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The answer to <paramref name="request"/> if the table has it; null when it must be searched
    /// (<see cref="Search"/>): an end not in the table, one the quick search found nothing for, a turn that must
    /// leave later than the end's own, or a question with a budget of its own.</summary>
    public TurnAnswer? Lookup(TurnRequest request)
    {
        TurnAnswer? known = null;
        if (request.MaxPoses != null || !_turns.TryGetValue(KeyOf(request), out var entry)) Interlocked.Increment(ref _notThere);
        else if (!entry.Final && entry.OfTheEnd.Path == null) Interlocked.Increment(ref _quickFoundNone);
        else if ((known = _planner.Known(request, entry.OfTheEnd)) == null) Interlocked.Increment(ref _later);
        if (known != null) Interlocked.Increment(ref _hits); else Interlocked.Increment(ref _misses);
        return known;
    }

    /// <summary>The turn searched, with what the table has of its end, and the end's own turn kept.</summary>
    public TurnAnswer Search(TurnRequest request, CancellationToken cancel = default)
    {
        // Asked again with the deep round's poses, after the time allowed ran out (PlannedDrive): searched as the deep
        // round searches, and kept as its answer. Another budget of its own is that question's alone.
        int round = request.MaxPoses == DeepPoses ? Deep : Whole;
        if (request.MaxPoses != null && round != Deep) return _planner.Turn(request, cancel);
        var key = KeyOf(request);
        if (_turns.TryGetValue(key, out var entry) && entry.Round >= round) return _planner.Turn(request, entry.OfTheEnd, cancel);
        // The tractor waits on this one: a way round follows the line of the pass beside it only where that is known
        // already, and is the end's own only then. The filling settles the rest.
        var ofTheEnd = _planner.Turn(request with { NotBefore = null, KnownLinesOnly = true }, cancel);
        if (ofTheEnd.Report.Stop == SearchStop.Cancelled) return ofTheEnd;
        Keep(key, ofTheEnd, round, _planner.Settled(request));
        var answer = _planner.Turn(request, ofTheEnd, cancel);
        return ReferenceEquals(answer, ofTheEnd) ? answer
            : answer with { Report = answer.Report with { Poses = answer.Report.Poses + ofTheEnd.Report.Poses } };
    }

    private static Key KeyOf(TurnRequest r) => new(r.From, r.Way, r.To, r.LandWay);

    /// <summary>An answer is replaced only by one of a later round; one that did not run out of its poses is the
    /// answer of every round.</summary>
    private void Keep(Key key, TurnAnswer ofTheEnd, int round, bool settled = true)
    {
        // A way round not yet settled is a turn that fits, as a quick one is: the whole round asks it again.
        var entry = new Entry(ofTheEnd, !settled ? Quick : ofTheEnd.Report.Stop == SearchStop.Budget ? round : Deep);
        _turns.AddOrUpdate(key, entry, (_, had) => had.Round > entry.Round || (had.Round == entry.Round && settled) ? had : entry);
    }

    // ── Filled ahead (the searching thread only) ─────────────────────────────────────────────────

    /// <summary>One end to fill: a stretch driven one way, and the stretches a turn from it may go onto, in order.</summary>
    private sealed class End(Key[] candidates, Stretch stretch, Along way, int across, int over)
    {
        public readonly Key[] Candidates = candidates;
        public readonly Stretch Stretch = stretch;
        public readonly Along Way = way;
        public readonly int Across = across, Over = over;
        /// <summary>The first candidate not yet settled, in each round.</summary>
        public readonly int[] At = new int[4];
    }

    private TurnMode? _mode;
    // The ends by pass, from the lowest pass; and how many are still to fill in each round.
    private List<End>[] _ends = Array.Empty<List<End>>();
    private int _lowest;
    private readonly int[] _left = new int[4];

    /// <summary>Nothing is left to fill for the mode last filled for.</summary>
    public bool Filled => _mode != null && _left[Quick] == 0 && _left[Whole] == 0 && _left[Deep] == 0 && _left[Advise] == 0;

    /// <summary>
    /// One search of the filling. Round the tractor first (the passes within two turns of <paramref name="hint"/>'s
    /// pass): the quick round, then the whole one, so the turns about to be asked are the search's own. Then the
    /// rest of the field, nearest first: the quick round, the deep one round the tractor, the whole one, the deep
    /// one. False when nothing was searched (all
    /// is filled, or the search was called off). <paramref name="poses"/>: what the search cost.
    /// </summary>
    public bool FillStep(FillHint hint, CancellationToken cancel, out int poses)
    {
        poses = 0;
        if (hint.Mode != _mode) List(hint.Mode);
        if (Filled) return false;
        int at = Math.Clamp(hint.Pass - _lowest, 0, Math.Max(0, _ends.Length - 1));
        int near = 2 * PassOrder.Step(hint.Mode);
        int all = _ends.Length;
        return Round(at, near, Quick, cancel, out poses) || Round(at, near, Whole, cancel, out poses)
            || Round(at, all, Quick, cancel, out poses) || Round(at, near, Deep, cancel, out poses)
            || Round(at, all, Whole, cancel, out poses) || Round(at, all, Deep, cancel, out poses)
            || Round(at, all, Advise, cancel, out poses);
    }

    /// <summary>One search for the end nearest pass <paramref name="at"/>, within <paramref name="reach"/> passes
    /// of it, that still wants one in this round.</summary>
    private bool Round(int at, int reach, int round, CancellationToken cancel, out int poses)
    {
        poses = 0;
        if (_left[round] == 0 || cancel.IsCancellationRequested) return false;
        for (int d = 0; d <= reach && d < _ends.Length; d++)
            for (int side = d == 0 ? 1 : -1; side <= 1; side += 2)
            {
                int i = at + side * d;
                if (i < 0 || i >= _ends.Length) continue;
                foreach (var end in _ends[i])
                {
                    if (end.At[round] >= end.Candidates.Length) continue;
                    if (round == Advise ? Help(end, cancel, out poses) : Advance(end, round, cancel, out poses)) return true;
                    if (cancel.IsCancellationRequested) return false;
                }
            }
        return false;
    }

    /// <summary>The end's candidates in order to the first with a turn: one of them searched (true), or the end
    /// found settled with nothing to search.</summary>
    private bool Advance(End end, int round, CancellationToken cancel, out int poses)
    {
        poses = 0;
        ref int at = ref end.At[round];
        while (at < end.Candidates.Length)
        {
            var key = end.Candidates[at];
            bool has = _turns.TryGetValue(key, out var entry);
            // A turn found is not searched deeper: the deep round is for the ends refused for want of poses.
            if (!has || entry!.Round < round && (round != Deep || entry.OfTheEnd.Path == null))
            {
                var answer = _planner.Turn(new TurnRequest(key.From, key.Way, key.To, key.LandWay, null, PosesOf(round)), cancel);
                poses = answer.Report.Poses;
                if (answer.Report.Stop == SearchStop.Cancelled) return false;
                Keep(key, answer, round);
                return true;
            }
            if (entry!.OfTheEnd.Path != null) break; // the first with a turn: the ones after it are not asked
            at++;
        }
        at = end.Candidates.Length;
        _left[round]--;
        return false;
    }

    // The planners with one setting changed, each made when first wanted, in the order of TurnHelp's bits; null where
    // the change is none (a fence already soft) and until it is made.
    private TurnPlanner?[]? _changed;
    private readonly bool[] _changedMade = new bool[3];

    /// <summary>The planners made with one setting changed, for <see cref="HelpFor"/> (none until an end has no turn).</summary>
    internal IEnumerable<TurnPlanner> ChangedPlanners => (_changed ?? Array.Empty<TurnPlanner?>()).Where(p => p != null)!;

    /// <summary>The planner with the setting of <see cref="TurnHelp"/>'s bit <paramref name="i"/> changed, made when
    /// first wanted (the searching thread's); null where the change is none.</summary>
    private TurnPlanner? Changed(int i)
    {
        _changed ??= new TurnPlanner?[_changedMade.Length];
        if (_changedMade[i]) return _changed[i];
        var inputs = _planner.Inputs;
        // Made from this planner: the field is the same, so its distances to the fence and the obstacles (the
        // largest thing a planner has) are shared, not worked out and kept three times more.
        _changed[i] = i switch
        {
            0 => inputs.Field.FenceIsHard ? TurnPlanner.Make(inputs with { Field = inputs.Field with { FenceIsHard = false } }, _planner) : null,
            1 => inputs.Settings.DistanceFromBoundary > 0 ? TurnPlanner.Make(inputs with { Settings = inputs.Settings with { DistanceFromBoundary = inputs.Settings.DistanceFromBoundary / 2 } }, _planner) : null,
            _ => inputs.Settings.LandingRoom > 0 ? TurnPlanner.Make(inputs with { Settings = inputs.Settings with { LandingRoom = 0 } }, _planner) : null,
        };
        _changedMade[i] = true;
        return _changed[i];
    }

    /// <summary>Every planner with one setting changed, made.</summary>
    private TurnPlanner?[] MakeChanged()
    {
        for (int i = 0; i < _changedMade.Length; i++) Changed(i);
        return _changed!;
    }

    /// <summary>
    /// For one turn that was asked and refused: which of the operator's settings, each changed alone, would give it
    /// (#1084). The same turn is asked of each changed planner, leaving no earlier than the one refused. Not kept:
    /// the turn depends on where it had to leave (a landing behind an obstacle), which no end of the table has.
    /// On the thread that searches, as <see cref="Search"/>.
    /// </summary>
    public TurnHelpFound HelpFor(TurnRequest request, CancellationToken cancel)
    {
        var help = TurnHelp.None;
        // Each planner made as its turn comes: asked to stop, the search is not kept waiting for three of them.
        for (int i = 0; i < _changedMade.Length && !cancel.IsCancellationRequested; i++)
        {
            if (Changed(i) is not { } planner) continue;
            if (Same(planner, request.From, request.Way) is not { } from || Same(planner, request.To, request.LandWay) is not { } to) continue;
            if (planner.Turn(request with { From = from.Id, To = to.Id }, cancel).Path != null) help |= (TurnHelp)(1 << i);
        }
        return new TurnHelpFound(help);
    }

    /// <summary>A stretch of this planner in one with a setting changed: with another turn line it is longer or
    /// shorter, and may be numbered otherwise. The one that overlaps it and ends nearest where it ends.</summary>
    private Stretch? Same(TurnPlanner changed, StretchId id, Along way)
    {
        Stretch? mine = null;
        foreach (var s in _planner.Stretches(id.Pass))
            if (s.Id == id) mine = s;
        if (mine == null || changed.PassRange is not { } range || id.Pass < range.Lowest || id.Pass > range.Highest) return null;
        Stretch? same = null;
        foreach (var s in changed.Stretches(id.Pass))
            if (s.Allows(way) && s.From < mine.To && s.To > mine.From && (same == null
                || Math.Abs(s.Exit(way) - mine.Exit(way)) < Math.Abs(same.Exit(way) - mine.Exit(way)))) same = s;
        return same;
    }

    /// <summary>For an end left with no turn: whether a planner with one setting changed has one there. True when
    /// something was searched.</summary>
    private bool Help(End end, CancellationToken cancel, out int poses)
    {
        poses = 0;
        foreach (var key in end.Candidates)
            if (_turns.TryGetValue(key, out var entry) && entry.OfTheEnd.Path != null) { Done(); return false; }
        MakeChanged();
        var help = TurnHelp.None;
        var only = new HashSet<StretchId>();
        for (int i = 0; i < _changed.Length; i++)
        {
            if (_changed[i] is not { PassRange: { } range } changed || end.Stretch.Id.Pass < range.Lowest || end.Stretch.Id.Pass > range.Highest) continue;
            // The same stretch there: with another turn line it is longer or shorter, and may be numbered otherwise.
            Stretch? same = null;
            foreach (var s in changed.Stretches(end.Stretch.Id.Pass))
                if (s.Allows(end.Way) && s.From < end.Stretch.To && s.To > end.Stretch.From && (same == null
                    || Math.Abs(s.Exit(end.Way) - end.Stretch.Exit(end.Way)) < Math.Abs(same.Exit(end.Way) - end.Stretch.Exit(end.Way)))) same = s;
            if (same == null) continue;
            only.Clear();
            only.Add(same.Id);
            int onPass = 0;
            foreach (var candidate in changed.Next(same.Id, end.Way, new TurnMode(TurnOrder.Normal, end.Over - 1), new DriveState(only, end.Across, 1)).Candidates)
            {
                bool samePass = candidate.Stretch.Pass == same.Id.Pass;
                if (!samePass && (candidate.Stretch.Pass != same.Id.Pass + end.Across * end.Over || ++onPass > StretchesAPass)) continue;
                var answer = changed.Turn(new TurnRequest(same.Id, end.Way, candidate.Stretch, candidate.Way), cancel);
                poses += answer.Report.Poses;
                if (answer.Report.Stop == SearchStop.Cancelled) return false; // begun again when next come to
                if (answer.Path == null) continue;
                help |= (TurnHelp)(1 << i);
                break;
            }
        }
        _help[end.Candidates[0]] = help;
        Done();
        return true;

        void Done() { end.At[Advise] = end.Candidates.Length; _left[Advise]--; }
    }

    /// <summary>The ends a mode can ask about, on a field with nothing worked.</summary>
    private void List(TurnMode mode)
    {
        _mode = mode;
        Array.Clear(_left);
        if (_planner.PassRange is not { } range) { _ends = Array.Empty<List<End>>(); return; }
        _lowest = range.Lowest;
        _ends = new List<End>[range.Highest - range.Lowest + 1];
        // The passes over a turn can go: the mode's step, and for the alternate (back by one less) and the snake
        // (the passes between, on the way back) the ones they fill in on.
        int step = PassOrder.Step(mode);
        var over = new List<int> { step };
        if (mode.Order != TurnOrder.Normal)
        {
            if (step > 1 && !over.Contains(step - 1)) over.Add(step - 1);
            if (!over.Contains(1)) over.Add(1);
        }
        var only = new HashSet<StretchId>();
        var keys = new List<Key>();
        for (int pass = range.Lowest; pass <= range.Highest; pass++)
        {
            var ends = _ends[pass - range.Lowest] = new List<End>();
            foreach (var stretch in _planner.Stretches(pass))
                foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                {
                    if (!stretch.Allows(way)) continue;
                    only.Clear();
                    only.Add(stretch.Id);
                    foreach (int across in new[] { 1, -1 })
                        foreach (int k in over)
                        {
                            // The normal order with that step names the stretches of the pass k over, nearest first,
                            // each the way it is driven; and first the rest of this pass beyond an obstacle.
                            var next = _planner.Next(stretch.Id, way, new TurnMode(TurnOrder.Normal, k - 1), new DriveState(only, across, 1));
                            keys.Clear();
                            int onPass = 0;
                            foreach (var candidate in next.Candidates)
                            {
                                bool same = candidate.Stretch.Pass == pass;
                                if (!same && (candidate.Stretch.Pass != pass + across * k || ++onPass > StretchesAPass)) continue;
                                keys.Add(new Key(stretch.Id, way, candidate.Stretch, candidate.Way));
                            }
                            if (keys.Count == 0) continue;
                            ends.Add(new End(keys.ToArray(), stretch, way, across, k));
                            for (int round = Quick; round <= Advise; round++) _left[round]++;
                        }
                }
        }
    }
}
