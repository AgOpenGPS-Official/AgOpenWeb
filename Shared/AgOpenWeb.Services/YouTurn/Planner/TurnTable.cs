// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace AgOpenWeb.Services.YouTurn.Planner;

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
/// is found, and a turn already given to an asker is the asker's to keep.</para>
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

    /// <summary>How many stretches of the pass a step over are filled from one end: with stretches worked the
    /// nearest is not always the one asked.</summary>
    private const int StretchesAPass = 3;

    private readonly record struct Key(StretchId From, Along Way, StretchId To, Along LandWay);

    /// <summary>The end's own turn (asked with no <see cref="TurnRequest.NotBefore"/>). Not <see cref="Final"/>: found
    /// by the quick search, which ran out of its poses; a turn so found fits, a refusal says nothing.</summary>
    private sealed record Entry(TurnAnswer OfTheEnd, bool Final);

    private readonly TurnPlanner _planner;
    private readonly ConcurrentDictionary<Key, Entry> _turns = new();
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
        if (request.MaxPoses != null) return _planner.Turn(request, cancel);
        var key = KeyOf(request);
        if (_turns.TryGetValue(key, out var entry) && entry.Final) return _planner.Turn(request, entry.OfTheEnd, cancel);
        var ofTheEnd = _planner.Turn(request with { NotBefore = null }, cancel);
        if (ofTheEnd.Report.Stop == SearchStop.Cancelled) return ofTheEnd;
        Keep(key, ofTheEnd, final: true);
        var answer = _planner.Turn(request, ofTheEnd, cancel);
        return ReferenceEquals(answer, ofTheEnd) ? answer
            : answer with { Report = answer.Report with { Poses = answer.Report.Poses + ofTheEnd.Report.Poses } };
    }

    private static Key KeyOf(TurnRequest r) => new(r.From, r.Way, r.To, r.LandWay);

    /// <summary>A search's own answer is never replaced, and a quick one only by it.</summary>
    private void Keep(Key key, TurnAnswer ofTheEnd, bool final) =>
        _turns.AddOrUpdate(key, new Entry(ofTheEnd, final), (_, had) => had.Final || !final ? had : new Entry(ofTheEnd, true));

    // ── Filled ahead (the searching thread only) ─────────────────────────────────────────────────

    /// <summary>One end to fill: a stretch driven one way, and the stretches a turn from it may go onto, in order.</summary>
    private sealed class End(Key[] candidates)
    {
        public readonly Key[] Candidates = candidates;
        /// <summary>The first candidate not yet settled, in the quick round and in the whole one.</summary>
        public int Quick, Whole;
    }

    private TurnMode? _mode;
    // The ends by pass, from the lowest pass; and how many are still to fill in each round.
    private List<End>[] _ends = Array.Empty<List<End>>();
    private int _lowest, _quickLeft, _wholeLeft;

    /// <summary>Nothing is left to fill for the mode last filled for.</summary>
    public bool Filled => _mode != null && _quickLeft == 0 && _wholeLeft == 0;

    /// <summary>
    /// One search of the filling. Round the tractor first (the passes within two turns of <paramref name="hint"/>'s
    /// pass): the quick round, then the whole one, so the turns about to be asked are the search's own. Then the
    /// rest of the field, nearest first: the quick round, then the whole one. False when nothing was searched (all
    /// is filled, or the search was called off). <paramref name="poses"/>: what the search cost.
    /// </summary>
    public bool FillStep(FillHint hint, CancellationToken cancel, out int poses)
    {
        poses = 0;
        if (hint.Mode != _mode) List(hint.Mode);
        if (_quickLeft == 0 && _wholeLeft == 0) return false;
        int at = Math.Clamp(hint.Pass - _lowest, 0, Math.Max(0, _ends.Length - 1));
        int near = 2 * PassOrder.Step(hint.Mode);
        return Round(at, near, quick: true, cancel, out poses) || Round(at, near, quick: false, cancel, out poses)
            || Round(at, _ends.Length, quick: true, cancel, out poses) || Round(at, _ends.Length, quick: false, cancel, out poses);
    }

    /// <summary>One search for the end nearest pass <paramref name="at"/>, within <paramref name="reach"/> passes
    /// of it, that still wants one in this round.</summary>
    private bool Round(int at, int reach, bool quick, CancellationToken cancel, out int poses)
    {
        poses = 0;
        if ((quick ? _quickLeft : _wholeLeft) == 0 || cancel.IsCancellationRequested) return false;
        for (int d = 0; d <= reach && d < _ends.Length; d++)
            for (int side = d == 0 ? 1 : -1; side <= 1; side += 2)
            {
                int i = at + side * d;
                if (i < 0 || i >= _ends.Length) continue;
                foreach (var end in _ends[i])
                {
                    if ((quick ? end.Quick : end.Whole) >= end.Candidates.Length) continue;
                    if (Advance(end, quick, cancel, out poses)) return true;
                    if (cancel.IsCancellationRequested) return false;
                }
            }
        return false;
    }

    /// <summary>The end's candidates in order to the first with a turn: one of them searched (true), or the end
    /// found settled with nothing to search.</summary>
    private bool Advance(End end, bool quick, CancellationToken cancel, out int poses)
    {
        poses = 0;
        ref int at = ref quick ? ref end.Quick : ref end.Whole;
        while (at < end.Candidates.Length)
        {
            var key = end.Candidates[at];
            bool has = _turns.TryGetValue(key, out var entry);
            if (!has || (!quick && !entry!.Final))
            {
                var answer = _planner.Turn(new TurnRequest(key.From, key.Way, key.To, key.LandWay, null, quick ? QuickPoses : null), cancel);
                poses = answer.Report.Poses;
                if (answer.Report.Stop == SearchStop.Cancelled) return false;
                // The quick search that did not run out of its poses is the search's own answer.
                Keep(key, answer, final: !quick || answer.Report.Stop != SearchStop.Budget);
                return true;
            }
            if (entry!.OfTheEnd.Path != null) break; // the first with a turn: the ones after it are not asked
            at++;
        }
        at = end.Candidates.Length;
        if (quick) _quickLeft--; else _wholeLeft--;
        return false;
    }

    /// <summary>The ends a mode can ask about, on a field with nothing worked.</summary>
    private void List(TurnMode mode)
    {
        _mode = mode;
        _quickLeft = _wholeLeft = 0;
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
                            ends.Add(new End(keys.ToArray()));
                            _quickLeft++;
                            _wholeLeft++;
                        }
                }
        }
    }
}
