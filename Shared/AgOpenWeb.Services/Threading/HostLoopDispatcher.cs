// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Threading;

/// <summary>
/// The headless host's stand-in for the Avalonia UI thread. Owns ONE dedicated
/// background thread that pumps a work queue; everything posted via
/// <see cref="IUiDispatcher"/> and every timer tick from the companion
/// <see cref="IUiTimerFactory"/> runs serialized on that single thread.
///
/// In the windowed app the render-pull timer (30 Hz), the status timer (5 Hz),
/// and the RemoteServer command handler all execute on the Avalonia UI thread,
/// so they never overlap. The headless host has no UI thread, so this class
/// reproduces that exact single-threaded serialization for the VM/services layer.
/// The 100 Hz control loop keeps running on its own thread (as it does in the
/// windowed app); only the UI-thread-equivalent work is funnelled here. The loop
/// thread carries a <see cref="SynchronizationContext"/>, so an <c>await</c> in work
/// started on it resumes on it, as on a UI thread.
///
/// Framework-free (no Avalonia). See Plans/Completed/WEBUI_MIGRATION_PLAN.md Phase 10 and
/// Plans/Completed/CONFIG_STATE_AUDIT.md §11.
/// </summary>
public sealed class HostLoopDispatcher : IUiDispatcher, IUiTimerFactory, IDisposable
{
    private readonly BlockingCollection<Action> _queue = new(new ConcurrentQueue<Action>());
    private readonly Thread _thread;
    private readonly int _threadId;
    private volatile bool _running = true;

    /// <summary>
    /// Optional; set once the host's logging is up (WebBackend.StartAsync). Used to report
    /// work items that hold the loop longer than <see cref="SlowWorkThreshold"/> — the loop
    /// also carries web commands and GPS-result application, so a long item freezes the UI
    /// (#169).
    /// </summary>
    public Microsoft.Extensions.Logging.ILogger? Logger { get; set; }

    /// <summary>Host-loop work longer than this is logged as a warning.</summary>
    public static readonly TimeSpan SlowWorkThreshold = TimeSpan.FromMilliseconds(500);

    public HostLoopDispatcher()
    {
        _thread = new Thread(Pump)
        {
            IsBackground = true,
            Name = "HostLoop",
        };
        // ManagedThreadId is assigned at construction and is stable for the
        // thread's life, so it matches Environment.CurrentManagedThreadId once
        // Pump runs — capture it before Start so CheckAccess is correct immediately.
        _threadId = _thread.ManagedThreadId;
        _thread.Start();
    }

    private void Pump()
    {
        // The UI thread the VM was written for brings its awaits back to itself; a bare
        // thread does not. Without this, after `await Task.Delay(50)` in a field open the
        // rest of the open ran on a thread-pool thread, setting IsFieldOpen, CurrentBoundary,
        // SelectedTrack and much more while the GPS cycle and the web server read them. With
        // the context an await started on the loop resumes on the loop (ConfigureAwait(false)
        // still leaves it, and Task.Run still runs its work elsewhere).
        SynchronizationContext.SetSynchronizationContext(new LoopSynchronizationContext(this));
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try { work(); }
            catch (Exception ex)
            {
                // A single bad callback must never tear down the host loop —
                // log and keep pumping (mirrors the UI thread surviving an
                // unhandled handler exception in a debugger-less run). Logged, not only
                // written to the debugger: a continuation after an await is a work item
                // too, and its failure must show up in a field log.
                System.Diagnostics.Debug.WriteLine($"[HostLoop] callback threw: {ex}");
                if (Logger is { } errLog)
                    Microsoft.Extensions.Logging.LoggerExtensions.LogError(errLog, ex,
                        "[HostLoop] Work item threw ({Method})", work.Method.DeclaringType?.Name + "." + work.Method.Name);
            }
            var took = System.Diagnostics.Stopwatch.GetElapsedTime(t0);
            if (took > SlowWorkThreshold && Logger is { } log)
                Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(log,
                    "[HostLoop] Work item held the loop for {Ms:F0} ms ({Method}); {Queued} queued behind it",
                    took.TotalMilliseconds, work.Method.DeclaringType?.Name + "." + work.Method.Name, _queue.Count);
        }
    }

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _threadId;

    public void Post(Action action, UiDispatcherPriority priority = UiDispatcherPriority.Default)
    {
        // Priority is ignored: the host loop is FIFO. The VM only uses priority
        // to yield until a frame paints (Render) or to defer bookkeeping
        // (Background); with no renderer those degrade harmlessly to "run next".
        TryEnqueue(action);
    }

    /// <summary>
    /// Queue work for the loop; false, and the work dropped, once the loop is disposed. The
    /// running check alone is not enough: work comes from other threads (a timer's callback, the
    /// GPS cycle's result), and <see cref="Dispose"/> can close the queue between the check and the
    /// add. The add then throws, and on a thread-pool thread that ends the process.
    /// </summary>
    private bool TryEnqueue(Action work)
    {
        if (!_running) return false;
        try
        {
            _queue.Add(work);
            return true;
        }
        catch (InvalidOperationException) when (_queue.IsAddingCompleted)
        {
            return false; // disposed meanwhile: dropped, as after the dispose
        }
    }

    public Task InvokeAsync(Action action, UiDispatcherPriority priority = UiDispatcherPriority.Default)
    {
        if (CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryEnqueue(() =>
            {
                try { action(); tcs.SetResult(); }
                catch (Exception ex) { tcs.SetException(ex); }
            }))
            tcs.SetCanceled(); // the loop is disposed: cancelled, not thrown at the caller
        return tcs.Task;
    }

    /// <summary>The loop thread's <see cref="SynchronizationContext"/>: continuations are
    /// posted to the queue (dropped once the loop is disposed, as <see cref="Post"/> drops
    /// work), and <see cref="Send"/> runs inline on the loop or waits for its turn.</summary>
    private sealed class LoopSynchronizationContext(HostLoopDispatcher loop) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => loop.Post(() => d(state));

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (loop.CheckAccess()) { d(state); return; }
            loop.InvokeAsync(() => d(state)).GetAwaiter().GetResult();
        }

        public override SynchronizationContext CreateCopy() => this;
    }

    // --- IUiTimerFactory: timers that marshal their Tick onto this same loop ---
    // Every timer made on this loop, stopped with it: a System.Threading.Timer outlives the loop
    // otherwise, and its Tick handlers (MainViewModel's) kept the stopped backend alive (the
    // working day harness's BACKEND-NOT-FREED-AFTER-EXIT).
    private readonly List<HostLoopTimer> _timers = new();
    private bool _disposed;

    public IUiTimer Create()
    {
        var t = new HostLoopTimer(this);
        lock (_timers)
        {
            if (_disposed) t.Dispose();
            else _timers.Add(t);
        }
        return t;
    }

    public void Dispose()
    {
        _running = false;
        _queue.CompleteAdding();
        lock (_timers)
        {
            _disposed = true;
            foreach (var t in _timers) t.Dispose();
            _timers.Clear();
        }
    }

    /// <summary>
    /// Periodic timer backed by <see cref="System.Threading.Timer"/> whose Tick
    /// is posted onto the owning <see cref="HostLoopDispatcher"/>, so handlers run
    /// on the single host-loop thread (matching DispatcherTimer semantics). A
    /// pending-guard coalesces ticks if the loop falls behind, so a slow handler
    /// can never build an unbounded backlog (DispatcherTimer can't re-enter either).
    /// </summary>
    private sealed class HostLoopTimer : IUiTimer, IDisposable
    {
        private readonly HostLoopDispatcher _dispatcher;
        private readonly Timer _timer;
        private TimeSpan _interval = TimeSpan.FromSeconds(1);
        private int _pending; // 0 = none queued, 1 = a tick is already in flight

        public HostLoopTimer(HostLoopDispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            _timer = new Timer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        private void OnTimer()
        {
            // Already a tick queued/running on the loop? Skip — don't pile up.
            if (Interlocked.Exchange(ref _pending, 1) == 1) return;
            _dispatcher.Post(() =>
            {
                Interlocked.Exchange(ref _pending, 0);
                Tick?.Invoke(this, EventArgs.Empty);
            });
        }

        public TimeSpan Interval
        {
            get => _interval;
            set { _interval = value; if (IsEnabled) _timer.Change(value, value); }
        }

        public bool IsEnabled { get; private set; }
        public event EventHandler? Tick;

        public void Start() { IsEnabled = true; _timer.Change(_interval, _interval); }
        public void Stop() { IsEnabled = false; _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); }
        public void Dispose() { IsEnabled = false; Tick = null; _timer.Dispose(); }
    }
}
