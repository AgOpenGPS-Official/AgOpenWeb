// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Threading;

namespace AgOpenWeb.Services.Fields;

/// <summary>
/// Writes a field's files (and the settings file, <see cref="SettingsService"/>) off the host loop (#1245). On an SD card a write can take from 100 ms to
/// over a second while the card erases, and the host loop did nothing else meanwhile: the page's
/// frames stopped (past 2.5 s it dropped its link) and its commands waited, AutoSteer off included.
///
/// <para>Thread: one worker thread of its own runs the writes, one at a time, in the order they were
/// given. <see cref="Write"/> and <see cref="Flush"/> may be called from any thread; a lock guards
/// the queue, and nothing else is shared. A write is handed everything it writes (a snapshot, or data
/// the caller no longer touches), so the worker never reads the caller's live state. A write given a
/// key replaces one with the same key still waiting (only the newest content of a file matters); a
/// write without one (an append) is always kept. A write that throws is the write's own business:
/// the callers catch and log, and the queue goes on.</para>
///
/// <para>Lifetime: the worker holds no write once it has run, and ends after <see cref="IdleEnd"/>
/// with nothing to write (the next write starts another). A write is a closure over its caller, the
/// view model among them: a thread kept waiting with the last one kept the whole backend on the
/// heap after shut-down (43 MB in the working-day harness; on Android the process outlives the
/// backend).</para>
/// </summary>
public sealed class FieldFileWriter
{
    private readonly object _lock = new();
    private readonly LinkedList<(string? Key, Action Write)> _queue = new();
    private bool _busy;
    private Thread? _worker;

    /// <summary>How long the worker waits with nothing to write before it ends.</summary>
    public TimeSpan IdleEnd { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Queue <paramref name="write"/>; returns at once.</summary>
    public void Write(string? key, Action write)
    {
        ArgumentNullException.ThrowIfNull(write);
        lock (_lock)
        {
            if (key != null)
                for (var n = _queue.First; n != null; n = n.Next)
                    if (n.Value.Key == key) { n.Value = (key, write); return; }
            _queue.AddLast((key, write));
            if (_worker == null)
            {
                _worker = new Thread(Run) { IsBackground = true, Name = "FieldFileWriter" };
                // Not the caller's execution context: a web command starts it inside its SettingSource
                // scope, whose callback reaches the wiring and the view model, and Start would keep that
                // for the thread's life: past shut-down, the whole backend (working-day harness, 68 MB).
                _worker.UnsafeStart();
            }
            Monitor.PulseAll(_lock);
        }
    }

    /// <summary>Wait until every write given so far is done (a field closing, the app stopping).
    /// False when <paramref name="timeout"/> ran out first.</summary>
    public bool Flush(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        lock (_lock)
        {
            while (_queue.Count > 0 || _busy)
            {
                var left = until - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || !Monitor.Wait(_lock, left)) return _queue.Count == 0 && !_busy;
            }
            return true;
        }
    }

    private void Run()
    {
        while (RunNext()) { }
    }

    // One write, in a frame of its own: nothing of it is left on the worker's stack while it waits for
    // the next (a local cleared by hand is not enough: the JIT may keep a copy of the delegate).
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private bool RunNext()
    {
        Action write;
        lock (_lock)
        {
            while (_queue.Count == 0)
                if (!Monitor.Wait(_lock, IdleEnd) && _queue.Count == 0) { _worker = null; return false; }
            write = _queue.First!.Value.Write;
            _queue.RemoveFirst();
            _busy = true;
        }
        try { write(); }
        catch { /* the write logs its own failure */ }
        lock (_lock)
        {
            _busy = false;
            Monitor.PulseAll(_lock);
        }
        return true;
    }
}
