// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using AgOpenWeb.Services.YouTurn.Planner;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>
/// The U-turn planner in the app (Plans/UTURN_PLANNER_BUILD_PLAN.md, 2.1): it makes a planner for
/// the field, track, rig and settings it is given (<see cref="Use"/>, from
/// <see cref="PlannerInputsFromApp"/>) and searches for turns on a worker of its own, so that no
/// search runs in the GPS cycle. It keeps nothing of a drive: what is worked is asked with each
/// question.
/// <para><b>The turns are kept</b> (<see cref="TurnTable"/>, the planner's): a turn asked for is looked up first
/// and answered at once, on the asker's thread, when the table has it; else it is searched on the worker and
/// kept. While nothing is asked the worker fills the table ahead for the mode and the pass it is told
/// (<see cref="FillAround"/>), one search at a time; a question put meanwhile stops the search under way, which is
/// made again later.</para>
/// <para><b>Thread.</b> Its worker (one thread, made when the first work is posted) makes the
/// planners and runs every search, one at a time, in the order asked; a help question
/// (<see cref="AskHelp(TurnRequest)"/>) after every turn asked, as the filling is. <see cref="Use"/>,
/// <see cref="AskTurn"/>, <see cref="AskManualTurn"/>, <see cref="Planner"/> and
/// <see cref="Failure"/> may be called from any thread (in the app, the GPS cycle's worker). A
/// question crosses to the worker as a post to its queue; an answer comes back on the question
/// itself (<see cref="PlannerQuestion"/>), set once by the worker and read with a volatile read; a
/// planner made is published the same way. Each <see cref="Use"/> with other inputs begins a new
/// generation: what was asked of the one before is called off, and an answer that still comes for
/// it is dropped, never given.</para>
/// </summary>
public sealed class TurnPlannerService : IDisposable
{
    private readonly ILogger _logger;
    private readonly Channel<Action> _queue =
        Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
    // The help questions: advice for the operator, searched when no turn is asked. Each says whether it is done
    // (false: stopped for a question, to be searched again). Put from any thread, taken by the worker.
    private readonly ConcurrentQueue<Func<CancellationToken, bool>> _later = new();
    // The help question's search under way, for a question to stop.
    private CancellationTokenSource? _laterStop;
    private readonly object _gate = new();
    private Task? _worker;
    private Generation _current = new(0, null);
    private bool _disposed;
    // Tests hold the worker between two pieces of work, to put questions and inputs in a known order.
    private readonly ManualResetEventSlim _go = new(true);
    // Tests: the pieces of work posted and not yet done.
    private int _pending;

    // The worker's: the last planner made, so that a new one keeps what the field's shape alone decides.
    private TurnPlanner? _lastMade;
    // The worker's: the planner in use before the last, kept for inputs that come back to it (a nudge and a nudge back,
    // the headland off and on): that planner is used again, with its table of turns.
    private TurnPlanner? _madeBefore;

    /// <summary>The planner made last, which the next is made from (the field's distances are kept where its shape
    /// has not changed): none once the planner is let go.</summary>
    internal TurnPlanner? KeptForTheNext => Volatile.Read(ref _lastMade);

    public TurnPlannerService(ILogger<TurnPlannerService> logger) => _logger = logger;

    /// <summary>Tests that walk a field through the pipeline: every piece of work is done on the
    /// asker's thread as it is posted, so a walk has the same answers at the same fixes every run.</summary>
    internal TurnPlannerService(ILogger<TurnPlannerService> logger, bool inline) : this(logger) => _inline = inline;

    private readonly bool _inline;

    /// <summary>Tests that walk a field inline: how many fixes an answer takes to come, as on the hardware it would
    /// be searched on (from its pose count). Null: on the fix it was asked, as before.
    /// <para>The questions are then answered as the one worker answers them: in the order asked, each search begun
    /// when the one before is done, and one called off before its turn costs nothing.</para></summary>
    internal Func<object, int>? FixesToAnswer { get; set; }

    // Inline with FixesToAnswer: the questions asked and not yet answered, in order (the asker's thread).
    private sealed class Held(long asked, Func<int?> search, Action give, Func<bool> calledOff, Action drop, bool later)
    {
        public long Asked { get; } = asked;
        /// <summary>A help question: after every turn asked.</summary>
        public bool Later { get; } = later;
        /// <summary>Searches; the fixes the answer takes, or null when the question was dropped.</summary>
        public Func<int?> Search { get; } = search;
        public Action Give { get; } = give;
        public Func<bool> CalledOff { get; } = calledOff;
        public Action Drop { get; } = drop;
        /// <summary>The fix the answer is given at; -1 before the search has begun.</summary>
        public long At = -1;
    }
    private readonly List<Held> _held = new();
    private long _fix, _free;

    /// <summary>Tests that walk a field inline: a fix has come; the answers due are given.</summary>
    internal void NextFix()
    {
        _fix++;
        while (_held.Count > 0)
        {
            var h = _held[0];
            // A help question waits for the turns asked, and one being searched gives way to them: it is searched
            // again when they are answered (the worker was free for the turn from when it was asked).
            if (h.Later && _held.FindIndex(static q => !q.Later) is var turn and > 0 && (h.At < 0 || _held[turn].Asked < h.At))
            {
                h.At = -1;
                h = _held[turn];
                _held.RemoveAt(turn);
                _held.Insert(0, h);
            }
            if (h.At < 0)
            {
                // Its turn: called off while it waited, it is not searched.
                if (h.CalledOff()) { h.Drop(); _held.RemoveAt(0); continue; }
                if (h.Search() is not { } fixes) { _held.RemoveAt(0); continue; }
                h.At = Math.Max(_free, h.Asked) + Math.Max(1, fixes);
            }
            // Called off while it was searched: the worker is free from now.
            if (h.CalledOff()) { h.Drop(); _free = Math.Max(_free, _fix); _held.RemoveAt(0); continue; }
            if (h.At > _fix) break;
            h.Give();
            _free = h.At;
            _held.RemoveAt(0);
        }
        // The worker with nothing asked of it fills the table of turns, as many poses as a fix has time for.
        if (FillPosesPerFix <= 0 || _held.Count > 0 || _free > _fix) return;
        _fillPoses = Math.Min(_fillPoses + FillPosesPerFix, FillPosesPerFix);
        while (_fillPoses > 0 && FillOne(out int poses)) _fillPoses -= Math.Max(1, poses);
    }

    /// <summary>What the planner is made, or being made, for; null when there is nothing to plan in.</summary>
    public PlannerInputs? Inputs => Volatile.Read(ref _current).Inputs;

    /// <summary>The planner for <see cref="Inputs"/>, once made; null while it is being made, when it
    /// could not be (<see cref="Failure"/>), or with no inputs. Its lookups (the passes, where a
    /// stretch ends, which stretch comes next) are quick and may be asked on any thread.</summary>
    public ITurnPlanner? Planner => Volatile.Read(ref _current).Planner;

    /// <summary>Why no planner could be made for <see cref="Inputs"/>; null when one was, or is being made.</summary>
    public string? Failure => Volatile.Read(ref _current).Failure;

    /// <summary>
    /// The inputs to plan in from now on; null to let the planner go (the field closed, no track).
    /// The same object again changes nothing. Others call off what was asked before and make a new
    /// planner on the worker.
    /// </summary>
    public void Use(PlannerInputs? inputs, string? why = null)
    {
        Generation next;
        lock (_gate)
        {
            if (_disposed || ReferenceEquals(inputs, _current.Inputs)) return;
            _current.Cancel.Cancel();
            next = new Generation(_current.Number + 1, inputs, why);
            Volatile.Write(ref _current, next);
        }
        if (inputs != null) Post(() => Make(next));
        // Let go (the field closed, no track): the planner kept to make the next from goes too, on the worker
        // whose it is, unless a field came meanwhile.
        else Post(() => { if (IsCurrent(next)) _lastMade = _madeBefore = null; });
    }

    /// <summary>A turn from one stretch onto another: answered at once when the planner's table of turns has it,
    /// else searched on the worker (and kept there).</summary>
    public PlannerQuestion AskTurn(TurnRequest request)
    {
        var generation = Volatile.Read(ref _current);
        if (generation.Planner is { } made && made.Turns.Lookup(request) is { } known)
        {
            var question = new PlannerQuestion(generation.Number, generation.Cancel.Token);
            question.Give(known);
            return question;
        }
        return Ask((planner, cancel) => planner.Turns.Search(request, cancel));
    }

    /// <summary>For an end with no turn: which of the operator's settings would give it one, when the planner's table
    /// has worked that out (<see cref="TurnTable.HelpFor"/>). From any thread.</summary>
    public TurnHelp? HelpFor(StretchId from, Along way, StretchId to, Along landWay) =>
        Volatile.Read(ref _current).Planner?.Turns.HelpFor(from, way, to, landWay);

    /// <summary>For one turn asked and refused: which of the operator's settings would give it, searched on the
    /// worker (<see cref="TurnTable.HelpFor(TurnRequest, CancellationToken)"/>).
    /// <para>Advice, and three searches long: it waits for every turn asked, and a turn asked while it is searched
    /// stops it, to be searched again after (#1085: asked as a turn to a pass further on is chosen, it was searched
    /// before the questions for the end that turn leads to, and the tractor could be past that end unanswered).</para></summary>
    public PlannerQuestion<TurnHelpFound> AskHelp(TurnRequest request) =>
        AskHelp((planner, cancel) => planner.Turns.HelpFor(request, cancel));

    /// <summary>Tests: a help question with a search of the test's own.</summary>
    internal PlannerQuestion<TurnHelpFound> AskHelp(Func<TurnPlanner, CancellationToken, TurnHelpFound> search) =>
        Ask((n, c) => new PlannerQuestion<TurnHelpFound>(n, c), search, later: true);

    private FillHint? _fill;
    // The fill's search under way, for a question to stop.
    private CancellationTokenSource? _fillStop;

    /// <summary>What the table of turns is filled for from now: the mode driven and the pass the tractor is on.
    /// From any thread (in the app the GPS cycle's worker, each fix: nothing is made while neither changes).</summary>
    public void FillAround(TurnMode mode, int pass)
    {
        var had = Volatile.Read(ref _fill);
        if (had != null && had.Pass == pass && had.Mode == mode) return;
        Volatile.Write(ref _fill, new FillHint(mode, pass));
        // Another mode has other ends to fill: a worker with nothing left to do is woken.
        if (!_inline && (had == null || had.Mode != mode)) Post(static () => { }, wake: true);
    }

    /// <summary>One search of the fill, when there is a planner, something to fill for and nothing asked. The
    /// worker's (inline: the asker's, from <see cref="NextFix"/>).</summary>
    private bool FillOne(out int poses)
    {
        poses = 0;
        var generation = Volatile.Read(ref _current);
        if (generation.Planner is not { } planner || Volatile.Read(ref _fill) is not { } hint) return false;
        if (planner.Turns.Filled && ReferenceEquals(hint.Mode, _filledFor)) return false;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(generation.Cancel.Token);
        Volatile.Write(ref _fillStop, stop);
        try
        {
            // A question put before the search could be stopped for it.
            if (Volatile.Read(ref _pending) > 0) return false;
            bool searched = planner.Turns.FillStep(hint, stop.Token, out poses);
            if (!searched && planner.Turns.Filled) _filledFor = hint.Mode;
            return searched;
        }
        finally { NoLongerStopped(ref _fillStop); }
    }

    // The worker's: the mode the table was last found filled for (the same hint object's mode is not looked at again).
    private TurnMode? _filledFor;

    /// <summary>Tests that walk a field inline: how many poses of the fill a fix has time for, when nothing is asked
    /// (as the worker's speed on the hardware walked for). 0: the table is not filled ahead.</summary>
    internal double FillPosesPerFix { get; set; }
    private double _fillPoses;

    /// <summary>A manual turn from where the tractor is, searched on the worker.</summary>
    public PlannerQuestion AskManualTurn(ManualTurnRequest request) =>
        Ask((planner, cancel) => planner.ManualTurn(request, cancel));

    /// <summary>The first turn's side from a stretch, on the worker: it measures the ground on each side in
    /// the work area, too much for the GPS cycle (some hundreds of thousands of polygon edges).</summary>
    public PlannerQuestion<FirstSide> AskFirstSide(StretchId on, Along way, TurnMode mode) =>
        Ask((n, c) => new PlannerQuestion<FirstSide>(n, c), (planner, _) => planner.FirstTurnSide(on, way, mode));

    private PlannerQuestion Ask(Func<TurnPlanner, CancellationToken, TurnAnswer> search) =>
        Ask((n, c) => new PlannerQuestion(n, c), search);

    private TQuestion Ask<TQuestion, TAnswer>(Func<int, CancellationToken, TQuestion> make, Func<TurnPlanner, CancellationToken, TAnswer> search, bool later = false)
        where TQuestion : PlannerQuestion<TAnswer> where TAnswer : class
    {
        var generation = Volatile.Read(ref _current);
        var question = make(generation.Number, generation.Cancel.Token);
        if (generation.Inputs == null)
        {
            question.Drop();
            return question;
        }
        if (later && !_inline)
        {
            // The worker's, when no turn is asked: stopped for one, it says so and is searched again.
            if (!PostLater(stop =>
            {
                if (!IsCurrent(generation) || question.IsCalledOff || generation.Planner is not { } planner)
                {
                    question.Drop();
                    return true;
                }
                using var either = CancellationTokenSource.CreateLinkedTokenSource(question.Cancel, stop);
                var answer = search(planner, either.Token);
                if (!IsCurrent(generation) || question.IsCalledOff) question.Drop();
                else if (stop.IsCancellationRequested) return false;
                else question.Give(answer);
                return true;
            })) question.Drop(); // the service is gone
            return question;
        }
        bool posted = Post(() =>
        {
            if (_inline && FixesToAnswer is { } fixes)
            {
                // The walk's worker: searched when its turn comes (NextFix), the answer given the fixes it takes.
                TAnswer? found = null;
                _held.Add(new Held(_fix,
                    () =>
                    {
                        if (!IsCurrent(generation) || generation.Planner is not { } made) { question.Drop(); return null; }
                        found = search(made, question.Cancel);
                        return fixes(found);
                    },
                    () => { if (IsCurrent(generation) && found != null) question.Give(found); else question.Drop(); },
                    () => question.IsCalledOff, question.Drop, later));
                return;
            }
            // Made before this question was taken from the queue, or not at all.
            if (!IsCurrent(generation) || question.IsCalledOff || generation.Planner is not { } planner)
            {
                question.Drop();
                return;
            }
            var answer = search(planner, question.Cancel);
            // Asked of a planner that has since been replaced: the answer is for another field, track or setting.
            if (!IsCurrent(generation) || question.IsCalledOff) question.Drop();
            else question.Give(answer);
        });
        if (!posted) question.Drop(); // the service is gone
        return question;
    }

    private bool IsCurrent(Generation g) => ReferenceEquals(Volatile.Read(ref _current), g);

    private void Make(Generation g)
    {
        if (!IsCurrent(g)) return;
        var clock = Stopwatch.StartNew();
        // Inputs the same as a planner had, point for point (built again in new lists, or changed and changed back): that
        // planner is the one for them, and its table of turns is kept. Made again, the table was empty, and a turn the
        // old one had found with the deep round's poses was refused for want of them (a bug report of 2026-12-24).
        if (g.Inputs!.SameAs(_lastMade?.Inputs) || g.Inputs.SameAs(_madeBefore?.Inputs))
        {
            var kept = g.Inputs.SameAs(_lastMade?.Inputs) ? _lastMade! : _madeBefore!;
            if (!ReferenceEquals(kept, _lastMade)) (_madeBefore, _lastMade) = (_lastMade, kept);
            g.Planner = kept;
            _logger.LogInformation("[YouTurn] Planner kept, the inputs as it had them: {Why}", g.Why ?? "inputs given");
            return;
        }
        try
        {
            var made = TurnPlanner.Make(g.Inputs!, _lastMade);
            _madeBefore = _lastMade;
            _lastMade = made;
            g.Planner = made;
            _logger.LogInformation("[YouTurn] Planner made in {Ms} ms: passes {Range}, {Obstacles} obstacles, {Fence} fence; {Why}",
                clock.ElapsedMilliseconds, made.PassRange is { } r ? $"{r.Lowest} to {r.Highest}" : "none",
                g.Inputs!.Field.Obstacles.Count, g.Inputs.Field.FenceIsHard ? "hard" : "soft", g.Why ?? "inputs given");
        }
        catch (Exception ex)
        {
            // Bad input is reported, not worked round: no planner, and the reason kept for the operator.
            g.Failure = ex.Message;
            _logger.LogError(ex, "[YouTurn] No planner could be made for this field, track and settings");
        }
    }

    /// <summary>Work for the worker, in the order posted. <paramref name="wake"/>: nothing asked, the worker is only
    /// to look again at what it has to do (a help question's search under way is not stopped for it).</summary>
    private bool Post(Action work, bool wake = false)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (_inline)
            {
                try { work(); }
                catch (Exception ex) { _logger.LogError(ex, "[YouTurn] A planner question failed"); }
                return true;
            }
            Interlocked.Increment(ref _pending);
            _queue.Writer.TryWrite(work);
            // What is asked comes before the filling of the table and before a help question: the search under way stops.
            Volatile.Read(ref _fillStop)?.Cancel();
            if (!wake) Volatile.Read(ref _laterStop)?.Cancel();
            _worker ??= Task.Factory.StartNew(Run, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return true;
        }
    }

    /// <summary>A help question for the worker, for when no turn is asked.</summary>
    private bool PostLater(Func<CancellationToken, bool> work)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            Interlocked.Increment(ref _pending);
            _later.Enqueue(work);
        }
        return Post(static () => { }, wake: true);
    }

    /// <summary>The worker's search is over: its source is let go before it is disposed. Under the gate, as
    /// <see cref="Post"/> stops it there: a question put as the search ended stopped a source already disposed, and
    /// the GPS cycle that asked failed.</summary>
    private void NoLongerStopped(ref CancellationTokenSource? stop)
    {
        lock (_gate) Volatile.Write(ref stop, null);
    }

    private void Run()
    {
        var reader = _queue.Reader;
        while (true)
        {
            while (reader.TryRead(out var work))
            {
                _go.Wait();
                try { work(); }
                catch (Exception ex) { _logger.LogError(ex, "[YouTurn] A planner question failed"); }
                finally { Interlocked.Decrement(ref _pending); }
            }
            // No turn asked: a help question. One stopped for a question stays first and is searched again after it.
            if (_later.TryPeek(out var later))
            {
                _go.Wait();
                bool done = true;
                using (var stop = new CancellationTokenSource())
                {
                    Volatile.Write(ref _laterStop, stop);
                    try
                    {
                        // A question put before the search could be stopped for it.
                        done = !reader.TryPeek(out _) && later(stop.Token);
                    }
                    catch (Exception ex) { _logger.LogError(ex, "[YouTurn] A planner help question failed"); }
                    finally { NoLongerStopped(ref _laterStop); }
                }
                if (done)
                {
                    _later.TryDequeue(out _);
                    Interlocked.Decrement(ref _pending);
                }
                continue;
            }
            // Nothing asked: the table of turns is filled, a search at a time, until something is.
            try { if (_go.IsSet && FillOne(out _)) continue; }
            catch (Exception ex) { _logger.LogError(ex, "[YouTurn] Filling the table of turns failed"); }
            if (!reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult()) return;
        }
    }

    /// <summary>Tests: the worker waits before its next piece of work until <see cref="ReleaseWorker"/>.</summary>
    internal void HoldWorker() => _go.Reset();

    /// <summary>Tests: the worker goes on.</summary>
    internal void ReleaseWorker() => _go.Set();

    /// <summary>Tests: waits until every piece of work posted is done (the worker held stays held: not for then).</summary>
    internal void WaitIdle()
    {
        var limit = Stopwatch.StartNew();
        while (Volatile.Read(ref _pending) > 0)
        {
            if (limit.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException("the planner's worker is still busy");
            Thread.Sleep(1);
        }
    }

    /// <summary>Calls off what is asked and stops the worker.</summary>
    public void Dispose()
    {
        Task? worker;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _current.Cancel.Cancel();
            _queue.Writer.TryComplete();
            _go.Set();
            worker = _worker;
        }
        worker?.Wait(TimeSpan.FromSeconds(5));
    }

    /// <summary>One set of inputs and what was made for it.</summary>
    private sealed class Generation(int number, PlannerInputs? inputs, string? why = null)
    {
        /// <summary>What changed from the inputs before, for the log.</summary>
        public string? Why { get; } = why;
        private TurnPlanner? _planner;
        private string? _failure;

        public int Number { get; } = number;
        public PlannerInputs? Inputs { get; } = inputs;
        public CancellationTokenSource Cancel { get; } = new();
        public TurnPlanner? Planner { get => Volatile.Read(ref _planner); set => Volatile.Write(ref _planner, value); }
        public string? Failure { get => Volatile.Read(ref _failure); set => Volatile.Write(ref _failure, value); }
    }
}

/// <summary>
/// A question put to the <see cref="TurnPlannerService"/>: answered, dropped or still waiting.
/// <para><b>Thread.</b> The service's worker sets it once; the asker reads it from its own thread
/// (volatile reads) and may call it off.</para>
/// </summary>
public class PlannerQuestion<TAnswer> where TAnswer : class
{
    private const int Waiting = 0, Answered = 1, Dropped = 2;
    private readonly CancellationTokenSource _callOff;
    private TAnswer? _answer;
    private int _state;

    internal PlannerQuestion(int generation, CancellationToken generationCancel)
    {
        Generation = generation;
        _callOff = CancellationTokenSource.CreateLinkedTokenSource(generationCancel);
    }

    /// <summary>The service's generation it was asked of.</summary>
    public int Generation { get; }

    /// <summary>The answer, once given; null while waiting, and when dropped.</summary>
    public TAnswer? Answer => Volatile.Read(ref _state) == Answered ? _answer : null;

    /// <summary>Answered, or dropped: nothing more will come.</summary>
    public bool IsDone => Volatile.Read(ref _state) != Waiting;

    /// <summary>Not answered and never will be: the inputs changed, no planner could be made, or it was called off.</summary>
    public bool IsDropped => Volatile.Read(ref _state) == Dropped;

    /// <summary>The asker no longer wants it: a search under way stops, and its answer is dropped.</summary>
    public void CallOff() => _callOff.Cancel();

    internal bool IsCalledOff => _callOff.IsCancellationRequested;
    internal CancellationToken Cancel => _callOff.Token;

    internal void Give(TAnswer answer)
    {
        _answer = answer;
        Volatile.Write(ref _state, Answered);
    }

    internal void Drop() => Volatile.Write(ref _state, Dropped);
}

/// <summary>A turn asked of the planner (<see cref="TurnPlannerService.AskTurn"/>, <see cref="TurnPlannerService.AskManualTurn"/>).</summary>
public sealed class PlannerQuestion : PlannerQuestion<TurnAnswer>
{
    internal PlannerQuestion(int generation, CancellationToken generationCancel) : base(generation, generationCancel) { }
}
