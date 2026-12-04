// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Pipeline;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// SPIKE (Plans/UTURN_PLANNER_PLAN.md). Not for develop. The search planner behind the app's own turn
/// builder: with AGOPENWEB_UTURN_PLANNER=search, <see cref="YouTurnCreationService.CreateTurnPath"/> asks
/// here for the path, and everything about the operator stays the state machine's (which pass, when,
/// the trigger, the messages, following the turn). The field and the pass table are made once for a
/// track, a boundary and the turn settings, and kept; a turn found is kept until the tractor reaches
/// its start, a turn refused until something changes. Not covered, so today's builder makes those
/// turns: a tool offset, a trailed tool, a closed track or a pivot.
/// </summary>
public sealed class SearchTurnBuilder
{
    public static bool Enabled => Environment.GetEnvironmentVariable("AGOPENWEB_UTURN_PLANNER") == "search";

    static SearchTurnBuilder()
    {
        // The limits the offline walks settled on, unless the run sets its own.
        if (Environment.GetEnvironmentVariable("SPIKE_MAX_POSES") == null) Environment.SetEnvironmentVariable("SPIKE_MAX_POSES", "5000");
    }

    public readonly record struct Built(List<Vec3>? Path, Vec3? ArcStart, string? Reason, bool Unsupported);

    private readonly record struct Key(Models.Track.Track Track, List<Vec3> Points, int Count, Boundary Boundary, int Fence, int Holes,
        bool Hard, double Width, double Nudge, double FromBoundary, double Radius, double Reach);

    private Key _key;
    private TurnPlanning.Field? _field;
    private TurnSearchSpike.Sdf? _sdf;
    private double _aE, _aN, _h;
    private readonly Dictionary<(int K, PassTables.Piece Piece, int Dir, int K2), TurnPlanning.Plan> _plans = new();
    public readonly TurnSearchSpike.Stats Stats = new();
    public double TableMs;

    private double Across(double e, double n) => (e - _aE) * Math.Cos(_h) - (n - _aN) * Math.Sin(_h);
    private double Along(double e, double n) => (e - _aE) * Math.Sin(_h) + (n - _aN) * Math.Cos(_h);
    private (double E, double N) World(double x, double y) =>
        (_aE + x * Math.Cos(_h) + y * Math.Sin(_h), _aN - x * Math.Sin(_h) + y * Math.Cos(_h));

    private int _lastPass;

    /// <summary>
    /// Made ready for this track, boundary and settings (the field and the pass table built when any of them
    /// changed). False when the planner does not cover the set-up: today's code then answers.
    /// </summary>
    public bool Observe(Models.Track.Track track, Boundary? boundary, GuidanceWorkingState guidance, ConfigurationStore config)
    {
        if (!Enabled || boundary?.OuterBoundary is not { IsValid: true } outer || track.Points.Count < 2 || track.IsClosed || track.IsPivot
            || Math.Abs(config.Tool.Offset) > 0.001 || config.Tool.IsToolTrailing)
        { _field = null; _preparing = false; _key = default; return false; }
        double width = config.ActualToolWidth - config.Tool.Overlap;
        var reachSides = PassEnds.RigSides(config, onToolLine: true);
        var key = new Key(track, track.Points, track.Points.Count, boundary, outer.Points.Count, boundary.InnerBoundaries.Sum(b => b.Points.Count),
            outer.IsHard, width, guidance.NudgeOffset, config.Guidance.UTurnDistanceFromBoundary, config.Guidance.UTurnRadius,
            Math.Max(reachSides.Left, reachSides.Right));
        Last = this;
        Drain();
        if (key != _key || _field == null && !_preparing) Prepare(key, track, boundary, outer);
        _lastPass = guidance.HowManyPathsAway;
        return true;
    }

    private bool For(Models.Track.Track track) => _field != null && ReferenceEquals(track, _key.Track);

    // ── Off the GPS cycle ────────────────────────────────────────────────────────────────────────────────────
    // The field's table and every search are made by one worker, one after the other; the cycle only asks and
    // takes what is finished. A search costs tens of milliseconds and now and then a second: the cycle has 100.
    // Until the table is there the pass has no end yet (DistanceToEnd), so no turn is asked for. Before a turn is
    // made at an end, the turns onto the passes either side are asked for (Warm) and the state machine waits for
    // them: its own questions are then answered from what is kept. A question not foreseen is still answered in
    // the cycle (SyncStats counts them).
    private sealed class Job { public Task Task = Task.CompletedTask; public int Gen, AskedTick, Ready = -1; public double Ms; public Action? Apply; public double AvailS = double.MaxValue; public bool Counted; }
    private readonly Queue<Job> _jobs = new();
    private Task _tail = Task.CompletedTask;
    private int _gen, _tick, _chainReady;
    private double _usualJobMs = 100;   // what a job has been taking, as the cycle sees it
    private bool _tickMode, _preparing;
    private readonly HashSet<(int K, PassTables.Piece Piece, int Dir, int K2)> _asked = new();
    private readonly Dictionary<(int K, PassTables.Piece Piece, int Dir, int K2), int> _again = new();
    /// <summary>Searches made in the GPS cycle: a question the state machine asked that was not asked for ahead.</summary>
    public readonly TurnSearchSpike.Stats SyncStats = new();
    /// <summary>SPIKE: how many passes over each of them was (* when the worker was on it).</summary>
    public readonly List<string> SyncAsked = new();
    /// <summary>SPIKE: how many passes over the turns the state machine asked about were (every question counted).</summary>
    public readonly Dictionary<int, int> AskedOffsets = new();
    public double WorkerMs, WorkerMaxMs; public int WorkerJobs, WaitedCycles;
    /// <summary>SPIKE: jobs handed over after the tractor reached the end of the stretch they were for (and the worst, in
    /// seconds late), turns looked for again because the tractor had reached their start, and ends refused for that.</summary>
    public int LateJobs, Retries, NoRoomLeft; public double WorstLateS, MinAvailS = double.MaxValue;

    /// <summary>SPIKE_SEARCH_SLOW: in a walk, a job that took t ms here is handed over as if it took this many times t
    /// (a cab tablet against the machine the walk runs on).</summary>
    private static readonly double Slow = double.TryParse(Environment.GetEnvironmentVariable("SPIKE_SEARCH_SLOW"),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : 1;

    /// <summary>A search is given 0.7 of the time the tractor needs to reach the end of the stretch it is for, less what
    /// it waited behind other jobs; then it hands over the best turn it has (SPIKE_BUDGET=share; 0: no limit). On a
    /// device 40 times slower than a desktop 31 answers of 51,000 came after the tractor had reached the end, none
    /// with this. With AutoSteer switched on 8 to 25 m before the end, shares of 0.5, 0.7 and 1 could not be told
    /// apart from no limit.</summary>
    private static readonly double Budget = double.TryParse(Environment.GetEnvironmentVariable("SPIKE_BUDGET"),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double bv) ? bv : 0.7;
    private double _workerEndMs;   // a walk's clock, on the worker: when its last job ended

    private void Enqueue(Func<Func<double, bool>?, Action> work, double availS = double.MaxValue)
    {
        var job = new Job { Gen = _gen, AskedTick = _tick, AvailS = availS };
        long asked = System.Diagnostics.Stopwatch.GetTimestamp();
        job.Task = _tail = _tail.ContinueWith(_ =>
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            // In a walk the clock is the cycles': a job starts when the one before ended, or when it was asked for.
            double askedMs = job.AskedTick * 100.0, slow = _tickMode ? Slow : 1;
            double waited = _tickMode ? Math.Max(0, _workerEndMs - askedMs) : System.Diagnostics.Stopwatch.GetElapsedTime(asked, t0).TotalMilliseconds;
            Func<double, bool>? timeUp = null;
            if (Budget > 0 && availS < 1e9) { double left = availS * 1000 * Budget - waited; timeUp = ms => ms * slow > left; }
            job.Apply = work(timeUp);
            job.Ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            _workerEndMs = Math.Max(_workerEndMs, askedMs) + job.Ms * slow;
        }, TaskScheduler.Default);
        _jobs.Enqueue(job);
    }

    /// <summary>What the worker finished is taken, in the order asked. On the cycle's thread.</summary>
    private void Drain()
    {
        while (_jobs.Count > 0 && _jobs.Peek().Task.IsCompleted)
        {
            var j = _jobs.Peek();
            if (j.Task.IsFaulted) throw j.Task.Exception!;
            if (_tickMode)
            {
                // A walk runs its cycles as fast as it can: the job's time is counted in cycles of 100 ms.
                if (j.Ready < 0) j.Ready = _chainReady = Math.Max(_chainReady, j.AskedTick) + (int)Math.Ceiling(j.Ms * Slow / 100);
                if (j.AvailS < 1e9 && !j.Counted)
                {
                    j.Counted = true; MinAvailS = Math.Min(MinAvailS, j.AvailS);
                    double late = (j.Ready - j.AskedTick) * 0.1 - j.AvailS;
                    if (late > 0) { LateJobs++; WorstLateS = Math.Max(WorstLateS, late); }
                }
                if (_tick < j.Ready) break;
            }
            _jobs.Dequeue();
            WorkerJobs++; WorkerMs += j.Ms; WorkerMaxMs = Math.Max(WorkerMaxMs, j.Ms);
            _usualJobMs += (j.Ms * (_tickMode ? Slow : 1) - _usualJobMs) / 8;
            if (j.Gen == _gen) j.Apply!();
        }
    }

    /// <summary>SPIKE: a walk's clock. Called once after every cycle: the worker's jobs are waited for here (outside the
    /// cycle's own time) and handed over the number of cycles later they would have taken.</summary>
    public void SpikeTick() { _tickMode = true; _tick++; _tail.Wait(); }

    private static bool Stale(TurnPlanning.Plan plan, double s, int dir) => plan.Found && (plan.StartS - s) * dir < 1;

    /// <summary>The turn order in use, as far as it says which passes a turn may go to.</summary>
    public enum Order { Skip, Alternate, Snake }

    /// <summary>
    /// Before a turn is made at the end ahead: are the turns onto the passes the order can choose known? Those not
    /// yet asked for are asked for now. False: wait, and ask again next cycle.
    /// snakeNext: the snake order's next pass not yet worked, when it has one.
    /// </summary>
    public bool Warm(Models.Track.Track track, Position p, int k, bool sameWay, int skipRows, Order order, int? snakeNext = null)
    {
        if (!For(track)) return true;
        int dir = sameWay ? 1 : -1;
        var (piece, s) = On(p, k);
        if (piece == null || _field!.Lines.Get(k) == null) return true;
        _skipRows = skipRows; _order = order;
        bool ready = WarmAt(k, piece, dir, s, p.Speed, Onto(k, piece, dir, snakeNext, atTheEnd: true), lead: true);
        if (!ready) WaitedCycles++;
        return ready;
    }

    private int _skipRows; private Order _order;

    /// <summary>
    /// The passes a turn from pass k may go to, as the state machine's orders choose them (read from its questions
    /// over 3,800 turns): the next pass but skip, either side; alternate, also the pass one nearer; the snake, its
    /// order's next pass, and when that one is refused (or there is no order yet) the passes within four, where it
    /// looks for the nearest open one. A pass not listed is still answered, in the cycle.
    /// </summary>
    private List<int> Onto(int k, PassTables.Piece piece, int dir, int? snakeNext, bool atTheEnd)
    {
        int n = _skipRows + 1; var onto = new List<int>(8);
        if (_order == Order.Snake)
        {
            // Asked while the turn before is still driven, all of the passes within four: where the order's pass is
            // refused, or the order is at its end, eight searches that mostly find nothing are too many to wait for on
            // arrival (a short stretch was driven to its end first, with nothing said).
            if (snakeNext is { } next) onto.Add(next);
            // The operator's arrow may send this turn to the other side: the pass the skip gives there, and here.
            if (atTheEnd) { if (!onto.Contains(k + n)) onto.Add(k + n); if (!onto.Contains(k - n)) onto.Add(k - n); }
            if (!atTheEnd || snakeNext is not { } t || _plans.TryGetValue((k, piece, dir, t), out var plan) && !plan.Found
                || _field!.Lines.Get(t) == null || !_field.Table.Pieces.ContainsKey(t))
                for (int j = 1; j <= 4; j++) { onto.Add(k + j); onto.Add(k - j); }
            return onto;
        }
        onto.Add(k + n); onto.Add(k - n);
        if (_order == Order.Alternate && n > 1) { onto.Add(k + n - 1); onto.Add(k - (n - 1)); }
        return onto;
    }

    /// <summary>The turns from a stretch of pass, driven this way from s on, onto the passes either side: asked for where
    /// not known. Also called for the pass a turn lands on as soon as that turn is made: the worker then has the
    /// whole turn and the pass to find the next ones.</summary>
    private bool WarmAt(int k, PassTables.Piece piece, int dir, double s, double speed, List<int> onto, bool lead = false, double extraM = 0)
    {
        if (Environment.GetEnvironmentVariable("SPIKE_SEARCH_SYNC") != null) return true;   // every search in the cycle, as before
        var f = _field!; var sdf = _sdf!;
        bool ready = true;
        bool bySnakePiece = ByPiece && _order == Order.Snake;
        var doneNow = bySnakePiece ? new HashSet<(int, PassTables.Piece)>(_done) : null;
            foreach (int k2 in onto)
            {
                if (f.Lines.Get(k2) == null || !f.Table.Pieces.ContainsKey(k2)) continue;
                var key = (k, piece, dir, k2);
                bool have = _plans.TryGetValue(key, out var plan);
                // A turn found onto a stretch worked since is looked for again (the snake: never onto worked ground).
                bool landsOnWorked = have && bySnakePiece && plan!.Found && plan.To != null && _done.Contains((k2, plan.To));
                if (have && !Stale(plan!, s, dir) && !landsOnWorked) continue;
                ready = false;
                if (!_asked.Add(key)) continue;
                // A turn whose start the tractor has reached is looked for again from further on: where the tractor
                // will be when the answer comes. Three times, then there is no room left on this pass.
                int again = have && !landsOnWorked ? _again[key] = _again.GetValueOrDefault(key) + 1 : 0;
                if (again > 0) Retries++;
                if (again > 3) { NoRoomLeft++; _plans[key] = new TurnPlanning.Plan { Miss = "no room left on this pass to start the turn" }; _asked.Remove(key); continue; }
                // Looked for from where the tractor will be when the answer comes: its speed times twice what a search
                // has been taking; on a search made again, further on each time. (Asked while the turn before is driven,
                // s is already where the tractor comes off that turn.)
                double from = s + dir * (lead ? Math.Max(0, speed) * 2 * _usualJobMs / 1000 * (again + 1) + (have ? 2 : 0) : 0);
                Enqueue(timeUp =>
                {
                    var found = TurnSearchSpike.Search(f, sdf, k, piece, dir, k2, from, Stats, timeUp: timeUp, taken: doneNow != null ? to => doneNow.Contains((k2, to)) : null);
                    return () => { _plans[key] = found; _asked.Remove(key); };
                }, speed > 0.1 ? (extraM + Math.Max(0, (piece.End(dir) - s) * dir)) / speed : double.MaxValue);
            }
        return ready;
    }


    /// <summary>The piece of pass k the point is on, and how far along the pass.</summary>
    private (PassTables.Piece? Piece, double S) On(Position p, int k)
    {
        if (_field!.Lines.Get(k) == null) return (null, 0);
        double s = _field.Lines.Nearest(k, Across(p.Easting, p.Northing), Along(p.Easting, p.Northing)).S;
        return (_field.Table.Pieces.GetValueOrDefault(k)?.FirstOrDefault(q => s >= q.From - 5 && s <= q.To + 5), s);
    }

    /// <summary>The pass table's answer to "how far to the end of this pass": to the end of the piece the tractor is on;
    /// <see cref="double.MaxValue"/> past it or on no piece. Null: the planner is not in use for this track.</summary>
    public double? DistanceToEnd(Models.Track.Track track, Position p, int k, bool sameWay)
    {
        if (_preparing && ReferenceEquals(track, _key.Track)) { Ahead = null; return double.MaxValue; }   // no end known yet
        if (!For(track)) return null;
        var (piece, s) = On(p, k);
        int dir = sameWay ? 1 : -1;
        if (piece == null) { Ahead = null; return double.MaxValue; }
        double d = (piece.End(dir) - s) * dir;
        if (s >= piece.From && s <= piece.To) _done.Add((k, piece));
        if (_aheadOf != (k, piece, dir)) { _aheadOf = (k, piece, dir); _aheadCause = CauseOfEnd(k, piece, dir); }
        Ahead = d >= 0 ? new PassEnd(k, d, piece.To - piece.From, _aheadCause) : null;
        return d >= 0 ? d : double.MaxValue;
    }

    /// <summary>Is the tractor past the end of a stretch of pass k, the way it drives, and on no stretch: between the
    /// turn line and the fence, or beside an obstacle. Within 30 m of that end. Null: the planner is not in use for
    /// this track.</summary>
    public bool? PastEnd(Models.Track.Track track, Position p, int k, bool sameWay)
    {
        if (_preparing && ReferenceEquals(track, _key.Track)) return false;
        if (!For(track)) return null;
        if (_field!.Lines.Get(k) == null || !_field.Table.Pieces.TryGetValue(k, out var pieces)) return false;
        double s = _field.Lines.Nearest(k, Across(p.Easting, p.Northing), Along(p.Easting, p.Northing)).S;
        int dir = sameWay ? 1 : -1; bool behind = false;
        foreach (var q in pieces)
        {
            if (s >= q.From && s <= q.To) return false;
            double past = (s - q.End(dir)) * dir;
            if (past > 0 && past <= 30) behind = true;
        }
        return behind;
    }

    // ── Worked, by stretch ───────────────────────────────────────────────────────────────────────────────────
    // A pass in pieces (a neck, a bay, an obstacle) is worked piece by piece. By its number a pass counted as worked
    // after one of its stretches, and the others were never gone back to.
    private readonly HashSet<(int K, PassTables.Piece Piece)> _done = new();
    /// <summary>SPIKE_BOOK=pass: a pass counts as worked by its number, as before.</summary>
    public static bool ByPiece => Enabled && Environment.GetEnvironmentVariable("SPIKE_BOOK") != "pass";

    // ── Going back ───────────────────────────────────────────────────────────────────────────────────────────
    // The snake's order ends with the stretches it could not get onto when it was beside them (an edge pass in a
    // corner, the other side of a neck or a bay). A far one is driven to when the turn is no longer than the ground it
    // opens: the stretch it lands on and the stretches still to do beside it, pass after pass. Not 400 m across the
    // field for 30 m of pass in a corner; the other side of a neck, yes. SPIKE_GOBACK=all: every stretch, as before.
    public static bool GoBackAll => Environment.GetEnvironmentVariable("SPIKE_GOBACK") == "all";
    private readonly HashSet<(int K, int K2)> _notWorth = new();   // from pass K, the turn found onto K2 was longer than the ground it opens
    public int NotWorthCount;
    private readonly Dictionary<(int K2, PassTables.Piece Piece), double> _opens = new();
    private int _opensAtDone = -1;

    /// <summary>The length of pass still to do that a landing on this stretch opens: the stretch and those beside it
    /// (one or two passes over, alongside), and those beside them.</summary>
    private double Opens(int k2, PassTables.Piece piece)
    {
        if (_opensAtDone != _done.Count) { _opens.Clear(); _opensAtDone = _done.Count; }
        if (_opens.TryGetValue((k2, piece), out double sum)) return sum;
        var pieces = _field!.Table.Pieces;
        var seen = new HashSet<(int, PassTables.Piece)> { (k2, piece) };
        var todo = new Stack<(int K, PassTables.Piece P)>(); todo.Push((k2, piece));
        while (todo.Count > 0)
        {
            var (k, q) = todo.Pop();
            sum += q.To - q.From;
            for (int d = -2; d <= 2; d++)
            {
                if (d == 0 || !pieces.TryGetValue(k + d, out var beside)) continue;
                foreach (var n in beside)
                    if (n.From < q.To && n.To > q.From && !_done.Contains((k + d, n)) && seen.Add((k + d, n))) todo.Push((k + d, n));
            }
        }
        foreach (var m in seen) _opens[m] = sum;
        return sum;
    }

    // ── Looking a turn ahead ─────────────────────────────────────────────────────────────────────────────────
    // SPIKE_AHEAD. The middle ground between one turn at a time and the whole field planned: when the mode's pass has
    // no turn, the walk does not end there. Every pass still to do within three, either side (the mode's side first),
    // is looked at, and the first that has a turn and a further turn from where that one lands (onto a pass within
    // three of it still to do) is taken; with none, the first that has a turn at all. Offline this worked a third more
    // ground. Asked for only at an end where the mode's pass is refused: the turns onto those passes, then from each
    // one found the turns on from it.
    // Only onto passes the mode works: with rows skipped, the passes that many apart from the tractor's (three of
    // them either side). The passes skipped are the operator's decision (ground not to be worked), never turned onto.
    public static bool LookAhead => Enabled && Environment.GetEnvironmentVariable("SPIKE_AHEAD") != null;
    public int AheadTaken, AheadDeadEnd;

    /// <summary>The pass to turn onto instead; Waiting while its turns are still looked for.</summary>
    public (int? Pass, bool Waiting) PassAhead(Models.Track.Track track, Position p, int k, bool sameWay, int side, Func<int, bool> isWorked, int step)
    {
        if (!For(track)) return (null, false);
        var (piece, s) = On(p, k); int dir = sameWay ? 1 : -1;
        if (piece == null) return (null, false);
        var f = _field!;
        bool Known(int from, PassTables.Piece q, int d, int to, out TurnPlanning.Plan? plan)
        {
            plan = null;
            if (f.Lines.Get(to) == null || !f.Table.Pieces.ContainsKey(to)) return true;   // no such pass: known, and no turn
            return _plans.TryGetValue((from, q, d, to), out plan) && !(from == k && Stale(plan, s, dir));
        }
        bool waiting = false; int? withOnward = null, any = null;
        foreach (int sgn in new[] { side, -side })
            for (int j = 1; j <= 3; j++)
            {
                int c = k + sgn * j * step;
                if (f.Lines.Get(c) == null || !f.Table.Pieces.ContainsKey(c) || isWorked(c)) continue;
                if (!Known(k, piece, dir, c, out var plan)) { WarmAt(k, piece, dir, s, p.Speed, new List<int> { c }, lead: true); waiting = true; continue; }
                if (plan is not { Found: true, To: { } to } || _done.Contains((c, to))) continue;
                any ??= c;
                bool onward = false; var ask = new List<int>();
                foreach (int s2 in new[] { 1, -1 })
                    for (int j2 = 1; j2 <= 3; j2++)
                    {
                        int c2 = c + s2 * j2 * step;
                        if (c2 != k && isWorked(c2)) continue;
                        if (!Known(c, to, -dir, c2, out var next)) { ask.Add(c2); continue; }
                        if (next is { Found: true, To: { } to2 } && !_done.Contains((c2, to2)) && !(c2 == k && ReferenceEquals(to2, piece))) onward = true;
                    }
                if (onward) { withOnward ??= c; continue; }
                if (ask.Count > 0) { WarmAt(c, to, -dir, plan.EndS - dir * 8, p.Speed, ask, extraM: plan.Length + Math.Max(0, (piece.End(dir) - s) * dir)); waiting = true; }
            }
        // The first with an onward turn is taken as soon as it is known; a dead end only when nothing is still looked for.
        if (withOnward is { } w) { AheadTaken++; return (w, false); }
        if (waiting) return (null, true);
        if (any is { } a) { AheadTaken++; AheadDeadEnd++; return (a, false); }
        return (null, false);
    }

    // ── The snake, turns ahead ───────────────────────────────────────────────────────────────────────────────
    // SPIKE_SNAKE_AHEAD=n. The order's pass is played on for n more turns by the snake's own rule (its order's next pass
    // still to do, else the nearest within four that has a turn), on a copy of what is worked. When that play runs out
    // of turns with passes left, the nearest passes still to do are played the same way and the first that does not
    // run out is turned onto. A guard against driving into a corner; it does not choose the cheaper route (tried
    // offline: choosing by the cost of turning over a few turns loses ground at every depth). The turns it needs are
    // asked of the worker and waited for; most are the turns the walk needs next anyway.
    public static readonly int SnakeDepth = int.TryParse(Environment.GetEnvironmentVariable("SPIKE_SNAKE_AHEAD"), out int sd) ? sd : 0;
    public int SnakePlays, SnakeRanOut, SnakeAheadTaken;

    /// <summary>The pass to turn onto in place of the order's; Waiting while turns are still looked for.</summary>
    public (int? Pass, bool Waiting) SnakeAhead(Models.Track.Track track, Position p, int k, bool sameWay, int target,
        List<int> seq, IReadOnlyList<int> others, Func<int, bool> isWorked)
    {
        if (!For(track)) return (null, false);
        var (piece, s) = On(p, k); int dir = sameWay ? 1 : -1;
        if (piece == null) return (null, false);
        var f = _field!;
        bool Exists(int q) => f.Lines.Get(q) != null && f.Table.Pieces.ContainsKey(q);
        // 0: turns all the way; 1: runs out; 2: no turn onto this pass at all; -1: not yet known (asked for).
        int Play(int c0)
        {
            if (!Exists(c0)) return 2;
            if (!_plans.TryGetValue((k, piece, dir, c0), out var plan0) || Stale(plan0, s, dir))
            { WarmAt(k, piece, dir, s, p.Speed, new List<int> { c0 }, lead: true); return -1; }
            if (plan0 is not { Found: true, To: { } to0 } || _done.Contains((c0, to0))) return 2;
            var sim = new HashSet<(int, PassTables.Piece)>(_done) { (k, piece), (c0, to0) };
            bool SimWorked(int q) => !f.Table.Pieces.TryGetValue(q, out var ps) || isWorked(q) || ps.All(pc => sim.Contains((q, pc)));
            int ck = c0, cd = -dir; var cp = to0;
            for (int d = 0; d < SnakeDepth; d++)
            {
                int ia = seq.IndexOf(ck); int? o = null;
                for (int q = ia + 1; q < seq.Count && o == null; q++) if (!SimWorked(seq[q])) o = seq[q];
                for (int q = 0; q < seq.Count && o == null; q++) if (seq[q] != ck && !SimWorked(seq[q])) o = seq[q];
                if (o is not { } on) return 0;   // the field is done
                var tries = new List<int> { on };
                foreach (int sgn in new[] { Math.Sign(on - ck), -Math.Sign(on - ck) })
                {
                    if (sgn == 0) continue;
                    int looked = 0;
                    foreach (int q in seq.Distinct().Where(q => q != on && Math.Sign(q - ck) == sgn && Math.Abs(q - ck) <= 4)
                                 .OrderBy(q => Math.Abs(q - ck) < 2 ? 1 : 0).ThenBy(q => Math.Abs(q - ck)))
                    {
                        if (SimWorked(q)) continue;
                        if (++looked > 2) break;
                        tries.Add(q);
                    }
                }
                TurnPlanning.Plan? next = null; int nk = on;
                foreach (int q in tries)
                {
                    if (!Exists(q)) continue;
                    if (!_plans.TryGetValue((ck, cp, cd, q), out var t))
                    { WarmAt(ck, cp, cd, cd > 0 ? cp.From : cp.To, p.Speed, new List<int> { q }, extraM: 1e4); return -1; }
                    if (t is { Found: true, To: { } tto } && !sim.Contains((q, tto))) { next = t; nk = q; break; }
                }
                if (next == null) return 1;
                ck = nk; cp = next.To!; cd = -cd; sim.Add((ck, cp));
            }
            return 0;
        }
        int order = Play(target);
        if (order == -1) return (null, true);
        if (order == 0) return (null, false);
        SnakePlays++; if (order == 1) SnakeRanOut++;
        foreach (int c in others)
        {
            int r = Play(c);
            if (r == -1) return (null, true);
            if (r == 0) { SnakeAheadTaken++; return (c, false); }
        }
        return (null, false);
    }

    // ── The pass next door ───────────────────────────────────────────────────────────────────────────────────
    // SPIKE_NEAR=m. The snake takes its order's pass whenever a turn onto it exists, and looks at the nearest pass still
    // to do only when none does. The search finds turns today's method did not, so "exists" came to mean a turn of
    // 290 m with one of 46 m next door. With the turn onto the order's pass more than m metres longer than the plain
    // turn that far over, the shortest turn already found onto one of the passes given is taken when it is shorter.
    // Tried on all 1,632 snake walks and left off: it loses ground at every m (150: 818 pieces of 83,397; 100: 1,647;
    // 50: 2,359; 25: 4,844). The long turn onto the order's pass is more often right than the short one next door.
    public static readonly double? Near = double.TryParse(Environment.GetEnvironmentVariable("SPIKE_NEAR"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double nv) ? nv : null;
    public int NearTaken;

    public int? PassNextDoor(Models.Track.Track track, Position p, int k, bool sameWay, int k2, IEnumerable<int> others)
    {
        if (!For(track)) return null;
        var (piece, s) = On(p, k); int dir = sameWay ? 1 : -1;
        if (piece == null || !_plans.TryGetValue((k, piece, dir, k2), out var order) || !order.Found) return null;
        double Plain(int to) => Math.PI * _key.Radius + Math.Abs(to - k) * _key.Width;
        double over = order.Length - Plain(k2);
        int? best = null; double bestLen = order.Length;
        foreach (int c in others)
            if (_plans.TryGetValue((k, piece, dir, c), out var alt) && alt.Found && !Stale(alt, s, dir) && alt.To != null && !_done.Contains((c, alt.To)) && alt.Length < bestLen)
            { best = c; bestLen = alt.Length; }
        if (Environment.GetEnvironmentVariable("SPIKE_NEARLOG") is { } log)
            lock (_plans) File.AppendAllText(log, FormattableString.Invariant($"{_key.Width},{_key.Radius},{k},{k2},{order.Length:F0},{over:F0},{best ?? 0},{(best == null ? 0 : bestLen):F0},{(best is { } b ? bestLen - Plain(b) : 0):F0}\n"));
        if (Near is not { } m || over <= m || best == null) return null;
        NearTaken++;
        return best;
    }

    /// <summary>Pass k has a stretch that can be worked and is not yet.</summary>
    public bool HasStretchToDo(int k)
    {
        if (_field == null || !_field.Table.Pieces.TryGetValue(k, out var pieces)) return false;
        foreach (var q in pieces) if (!_done.Contains((k, q))) return true;
        return false;
    }

    /// <summary>Before any search: the way across to pass k2 alone is longer than the ground its stretches open, or
    /// the turn found from this pass was (<see cref="NotWorth"/>).</summary>
    public bool WorthGoingBack(int k2)
    {
        if (GoBackAll || _field == null || !_field.Table.Pieces.TryGetValue(k2, out var pieces)) return true;
        if (_notWorth.Contains((_lastPass, k2))) return false;
        if (Math.Abs(k2 - _lastPass) <= 3) return true;
        double most = 0; bool any = false;
        foreach (var q in pieces) if (!_done.Contains((k2, q))) { any = true; most = Math.Max(most, Opens(k2, q)); }
        return !any || Math.Abs(k2 - _lastPass) * _key.Width <= most;
    }

    /// <summary>The turn found onto pass k2 is longer than the ground it opens: remembered for this pass.</summary>
    public bool NotWorth(Models.Track.Track track, Position p, int k, bool sameWay, int k2)
    {
        if (GoBackAll || !For(track)) return false;
        var plan = PlanFor(p, k, sameWay, k2);
        if (!plan.Found || plan.To == null || plan.Length <= Opens(k2, plan.To)) return false;
        if (_notWorth.Add((k, k2))) NotWorthCount++;
        return true;
    }

    /// <summary>Is every stretch of pass k worked: driven by the tractor since the field's table was made, or covered
    /// on the job's map at its middle. Null: the planner is not in use for this track, or the pass has no stretch.</summary>
    public bool? PassDone(Models.Track.Track track, int k, Func<double, double, bool>? covered)
    {
        if (!ByPiece || !For(track) || !_field!.Table.Pieces.TryGetValue(k, out var pieces)) return null;
        foreach (var q in pieces)
        {
            if (_done.Contains((k, q))) continue;
            if (covered == null) return false;
            var mid = _field.Lines.Pose(k, (q.From + q.To) / 2); var (e, n) = World(mid.X, mid.Y);
            if (!covered(e, n)) return false;
            _done.Add((k, q));
        }
        return true;
    }

    /// <summary>The way pass k runs where the tractor is (towards the track's last point), as a compass heading in
    /// radians. A pass far from a curved track does not run the way the track does at its nearest point. Null: the
    /// planner is not in use for this track, or there is no such pass.</summary>
    public double? PassHeading(Models.Track.Track track, Position p, int k)
    {
        if (!For(track) || _field!.Lines.Get(k) == null) return null;
        double s = _field.Lines.Nearest(k, Across(p.Easting, p.Northing), Along(p.Easting, p.Northing)).S;
        double th = _field.Lines.Pose(k, s).Th, c = Math.Cos(th), sn = Math.Sin(th);
        return Math.Atan2(c * Math.Cos(_h) + sn * Math.Sin(_h), -c * Math.Sin(_h) + sn * Math.Cos(_h));
    }

    /// <summary>What ends a stretch of pass.</summary>
    public enum EndCause { Boundary, Obstacle, EndOfLine }

    /// <summary>The end ahead of the tractor on the pass it drives: the data a warning needs. How far it is, how long
    /// the stretch of pass is (so a share of it left can be told), and what ends it.</summary>
    public readonly record struct PassEnd(int Pass, double Distance, double Length, EndCause Cause)
    {
        public double ShareLeft => Length > 0 ? Math.Clamp(Distance / Length, 0, 1) : 0;
    }

    /// <summary>The end ahead, from the last <see cref="DistanceToEnd"/> (every GPS cycle on a pass); null on no stretch of pass.</summary>
    public PassEnd? Ahead { get; private set; }
    /// <summary>SPIKE: the builder in use, for the walker to read <see cref="Ahead"/>.</summary>
    public static SearchTurnBuilder? Last;
    private (int, PassTables.Piece?, int) _aheadOf; private EndCause _aheadCause;
    /// <summary>The end the tractor is driving to, or has just passed: the stretch of pass and the way it is driven.
    /// One value per end, to say a thing once per end.</summary>
    public object? EndKey => _aheadOf.Item2 == null ? null : _aheadOf;

    private EndCause CauseOfEnd(int k, PassTables.Piece piece, int dir)
    {
        var f = _field!; var line = f.Lines.Get(k)!;
        // Just past the end: an obstacle nearer than the U-turn distance to the tractor or the implement, the line's own
        // end, or else the boundary (its turn line, or a hard fence the implement would reach over).
        for (double a = 0.25; a <= 1; a += 0.25)
        {
            double at = piece.End(dir) + dir * a;
            if (at < line.Lo || at > line.Hi) return EndCause.EndOfLine;
            var q = f.Lines.Pose(k, at);
            if (_sdf!.Holes != null && TurnSearchSpike.ObstacleBlocks(f, _sdf, q.X, q.Y, q.Th)) return EndCause.Obstacle;
        }
        return EndCause.Boundary;
    }


    public bool? HasPass(Models.Track.Track track, int k) => For(track) ? _field!.Table.Pieces.ContainsKey(k) : null;

    /// <summary>The turn from where the tractor is on pass k onto pass k2: kept until the tractor reaches its start;
    /// a turn refused stays refused at this end.</summary>
    private TurnPlanning.Plan PlanFor(Position p, int k, bool sameWay, int k2)
    {
        var f = _field!; int dir = sameWay ? 1 : -1;
        if (f.Lines.Get(k) == null || f.Lines.Get(k2) == null || !f.Table.Pieces.ContainsKey(k2)) return new TurnPlanning.Plan { Miss = "there is no pass there" };
        var (piece, s) = On(p, k);
        if (piece == null) return new TurnPlanning.Plan { Miss = "the tractor is not on a stretch of pass that can be worked" };
        AskedOffsets[k2 - k] = AskedOffsets.GetValueOrDefault(k2 - k) + 1;
        // Asked for ahead (Warm), it is kept; a question not foreseen is answered here, in the cycle.
        bool bySnakePiece = ByPiece && _order == Order.Snake;
        if (!_plans.TryGetValue((k, piece, dir, k2), out var plan) || Stale(plan, s, dir)
            || bySnakePiece && plan.Found && plan.To != null && _done.Contains((k2, plan.To)))
        {
            string why = plan == null ? "new" : Stale(plan, s, dir) ? "stale" : "worked";
            _plans[(k, piece, dir, k2)] = plan = TurnSearchSpike.Search(f, _sdf!, k, piece, dir, k2, s, SyncStats, taken: bySnakePiece ? to => _done.Contains((k2, to)) : null);
            SyncAsked.Add($"[{why} k{k} d{dir} toEnd{(piece.End(dir) - s) * dir:F0} {(plan.Found ? "found" : plan.Miss)}]");
            SyncAsked.Add(_asked.Contains((k, piece, dir, k2)) ? $"{k2 - k}*" : $"{k2 - k}");
        }
        return plan;
    }

    /// <summary>Can a turn at the end ahead land on pass k2: a turn is found. One answer for the state machine's
    /// question and for the turn itself. Null: the planner is not in use for this track.</summary>
    public bool? Landable(Models.Track.Track track, Position p, int? fromPass, bool sameWay, int k2) =>
        For(track) ? PlanFor(p, fromPass ?? _lastPass, sameWay, k2).Found : null;

    /// <summary>Why not, in the planner's words.</summary>
    public string? WhyNot(Models.Track.Track track, Position p, int? fromPass, bool sameWay, int k2) =>
        For(track) ? PlanFor(p, fromPass ?? _lastPass, sameWay, k2).Miss : null;

    public Built Build(Position position, Models.Track.Track track, Boundary? boundary, GuidanceWorkingState guidance,
        YouTurnWorkingState turn, ConfigurationStore config)
    {
        if ((turn.ReturnPassTargetPath ?? turn.PlannedNextPath) is not { } k2 || !Observe(track, boundary, guidance, config))
            return new Built(null, null, null, Unsupported: true);
        if (_field == null) return new Built(null, null, null, false);   // the table is being made: no turn yet, and not today's
        var lines = _field!.Lines;
        int k = guidance.HowManyPathsAway, dir = guidance.IsHeadingSameWay ? 1 : -1;
        var plan = PlanFor(position, k, guidance.IsHeadingSameWay, k2);
        if (!plan.Found) return new Built(null, null, plan.Miss, false);

        // The path the state machine takes: a leg on the pass driven, the turn, a leg on the next pass.
        var pts = new List<(double X, double Y)>();
        for (double a = 4; a > 0.2; a -= 0.4) { var q = lines.Pose(k, plan.StartS - dir * a); pts.Add((q.X, q.Y)); }
        int arcAt = pts.Count;
        pts.AddRange(plan.Path!);
        for (double a = 0.4; a <= 12; a += 0.4) { var q = lines.Pose(k2, plan.EndS - dir * a); pts.Add((q.X, q.Y)); }
        var path = new List<Vec3>(pts.Count);
        for (int i = 0; i < pts.Count; i++)
        {
            int j = i + 1 < pts.Count ? i + 1 : i, i0 = j == i ? i - 1 : i;
            var (e, n) = World(pts[i].X, pts[i].Y); var (e0, n0) = World(pts[i0].X, pts[i0].Y); var (e1, n1) = World(pts[j].X, pts[j].Y);
            path.Add(new Vec3(e, n, Math.Atan2(e1 - e0, n1 - n0)));
        }
        // The end after this turn: asked for now.
        // From where the tractor comes off this turn: the state machine takes the turn as done 4 m before the end of
        // its 12 m on the next pass.
        if (plan.To is { } landsOn)
        {
            var next = Onto(k2, landsOn, -dir, null, atTheEnd: false);
            // The snake's order says where it goes after the pass this turn lands on: the passes after it in the order
            // (the next two: which are worked by then is not known here). Where the order turns back at the edge of the
            // field that is not the pass two over, and on a short stretch there is no time to find it on arrival.
            if (_order == Order.Snake && turn.SnakeSequence is { } seq)
            {
                int at = seq.IndexOf(k2, Math.Max(turn.SnakeIndex, 0));
                for (int i = at + 1, n = 0; at >= 0 && i < seq.Count && n < 2; i++)
                    if (seq[i] != k && seq[i] != k2 && !next.Contains(seq[i])) { next.Add(seq[i]); n++; }
            }
            WarmAt(k2, landsOn, -dir, plan.EndS - dir * 8, position.Speed, next, extraM: plan.Length + Math.Max(0, (plan.StartS - lines.Nearest(k, Across(position.Easting, position.Northing), Along(position.Easting, position.Northing)).S) * dir));
        }
        return new Built(path, path[arcAt], null, false);
    }

    private void Prepare(Key key, Models.Track.Track track, Boundary boundary, BoundaryPolygon outer)
    {
        // On the cycle's thread: the frame, and copies of the boundary's and the track's points. The grid of distances
        // and the pass table are the worker's; until they are handed over there is no field (_preparing).
        _key = key; _plans.Clear(); _asked.Clear(); _again.Clear(); _done.Clear(); _notWorth.Clear(); _opens.Clear(); _opensAtDone = -1; _gen++; _field = null; _sdf = null; _preparing = true; Ahead = null;
        var a = track.Points[0]; var b = track.Points[^1];
        double aE = _aE = a.Easting, aN = _aN = a.Northing, h = _h = Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing);
        var points = track.Points.ToList(); bool straight = points.Count == 2;
        double edge = Models.Track.PassGeometry.Offset(track, 0, key.Width, key.Nudge);
        var f = new TurnPlanning.Field
        {
            Fence = outer.Points.Select(p => (Across(p.Easting, p.Northing), Along(p.Easting, p.Northing))).ToList(),
            Holes = boundary.InnerBoundaries.Where(h => h.IsValid && !h.IsDriveThrough)
                .Select(h => h.Points.Select(p => (Across(p.Easting, p.Northing), Along(p.Easting, p.Northing))).ToList()).ToList(),
            FromBoundary = key.FromBoundary, Width = key.Width, Radius = key.Radius, Hard = key.Hard, Edge = edge,
        };
        f.Lines = straight ? PassLines.Straight(key.Width, edge) : new PassLines(k =>
        {
            var pass = CurveProcessing.CurvePass(points, Models.Track.PassGeometry.Offset(track, k, key.Width, key.Nudge), false, key.Radius);
            return pass.Points.Count < 2 ? null
                : CurveProcessing.ExtendPass(pass).Select(q => ((q.Easting - aE) * Math.Cos(h) - (q.Northing - aN) * Math.Sin(h),
                    (q.Easting - aE) * Math.Sin(h) + (q.Northing - aN) * Math.Cos(h))).ToList();
        });
        Enqueue(_ =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var sdf = TurnSearchSpike.BuildSdf(f);
            int lo = int.MaxValue, hi = int.MinValue;
            foreach (var p in f.Fence)
            {
                int k = straight ? (int)Math.Floor((p.X - edge) / key.Width + 0.5) : f.Lines.NearestPass(p.X, p.Y, key.Width);
                lo = Math.Min(lo, k); hi = Math.Max(hi, k);
            }
            f.Table = TurnSearchSpike.TableFor(f, sdf, lo - 3, hi + 3, key.Reach);
            double ms = sw.Elapsed.TotalMilliseconds;
            return () => { _field = f; _sdf = sdf; _preparing = false; TableMs = ms; };
        });
    }
}
