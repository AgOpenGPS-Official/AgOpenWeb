// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.Fields;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The field files' writer (#1245): the host loop hands it a write and goes on; the writes run on its
/// own thread, in order, the newest of a file replacing one still waiting, every append kept.
/// </summary>
[TestFixture]
public class FieldFileWriterTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    // The working-day harness: 43 MB of the backend stayed on the heap after shut-down, held by the
    // worker's last write (a closure over the view model) while the thread waited for the next one.
    [Test]
    public void A_write_done_is_not_kept_its_caller_can_be_freed()
    {
        var w = new FieldFileWriter { IdleEnd = TimeSpan.FromMinutes(1) }; // still waiting, as after shut-down
        var caller = QueueAWriteFrom(w);
        Assert.That(w.Flush(Wait), Is.True);

        for (int i = 0; i < 3 && caller.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); Thread.Sleep(50); }
        Assert.That(caller.IsAlive, Is.False, "the worker still holds the last write, and with it its caller");
    }

    // The working-day harness: 68 MB stayed after shut-down, held by the worker thread's execution context.
    // A web command started the worker inside its SettingSource scope (an AsyncLocal whose callback reaches
    // the wiring and the view model); a thread started the usual way carries that context for its whole life.
    [Test]
    public void The_worker_does_not_keep_the_context_of_the_caller_that_started_it()
    {
        var w = new FieldFileWriter { IdleEnd = TimeSpan.FromMinutes(1) }; // still waiting, as after shut-down
        var scoped = StartTheWorkerInAScope(w);
        Assert.That(w.Flush(Wait), Is.True);

        for (int i = 0; i < 3 && scoped.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); Thread.Sleep(50); }
        Assert.That(scoped.IsAlive, Is.False, "the worker thread holds the async context of the command that started it");
    }

    private static readonly AsyncLocal<object?> Scope = new();

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference StartTheWorkerInAScope(FieldFileWriter w)
    {
        WeakReference? scoped = null;
        // As a web command's SettingSource scope: set for the command, gone after it.
        ExecutionContext.Run(ExecutionContext.Capture()!, _ =>
        {
            var value = new byte[1 << 20];
            Scope.Value = value;
            scoped = new WeakReference(value);
            w.Write(null, () => { });
        }, null);
        return scoped!;
    }

    [Test]
    public void The_worker_ends_when_idle_and_a_later_write_starts_another()
    {
        var w = new FieldFileWriter { IdleEnd = TimeSpan.FromMilliseconds(100) };
        Thread? first = null, second = null;
        w.Write(null, () => first = Thread.CurrentThread);
        Assert.That(w.Flush(Wait), Is.True);
        Assert.That(first!.Join(Wait), Is.True, "the worker ends once nothing is left to write");

        w.Write(null, () => second = Thread.CurrentThread);
        Assert.That(w.Flush(Wait), Is.True);
        Assert.That(second, Is.Not.Null.And.Not.SameAs(first));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference QueueAWriteFrom(FieldFileWriter w)
    {
        var caller = new byte[1 << 20];
        w.Write(null, () => GC.KeepAlive(caller));
        return new WeakReference(caller);
    }

    [Test]
    public void Write_ReturnsAtOnce_WhileAnEarlierWriteIsStillRunning()
    {
        var w = new FieldFileWriter();
        using var release = new ManualResetEventSlim();
        w.Write(null, () => release.Wait(Wait)); // a write held, as an SD card erasing

        var t = System.Diagnostics.Stopwatch.StartNew();
        w.Write("a", () => { });
        Assert.That(t.Elapsed, Is.LessThan(TimeSpan.FromMilliseconds(500)), "the caller never waits on the disk");

        release.Set();
        Assert.That(w.Flush(Wait), Is.True);
    }

    [Test]
    public void Writes_RunInOrder_OnAThreadOfTheirOwn()
    {
        var w = new FieldFileWriter();
        var done = new List<int>();
        int caller = Environment.CurrentManagedThreadId, writer = caller;
        for (int i = 0; i < 20; i++) { int n = i; w.Write(null, () => { lock (done) done.Add(n); writer = Environment.CurrentManagedThreadId; }); }

        Assert.That(w.Flush(Wait), Is.True);
        Assert.That(done, Is.EqualTo(Enumerable.Range(0, 20)));
        Assert.That(writer, Is.Not.EqualTo(caller));
    }

    [Test]
    public void ANewerWriteOfTheSameFile_ReplacesOneStillWaiting_AppendsAreAllKept()
    {
        var w = new FieldFileWriter();
        using var release = new ManualResetEventSlim();
        var done = new List<string>();
        w.Write(null, () => release.Wait(Wait));
        w.Write("ActiveTrack.txt", () => done.Add("AB 1"));
        w.Write(null, () => done.Add("strip 1"));
        w.Write("ActiveTrack.txt", () => done.Add("AB 2"));
        w.Write(null, () => done.Add("strip 2"));

        release.Set();
        Assert.That(w.Flush(Wait), Is.True);
        Assert.That(done, Is.EqualTo(new[] { "AB 2", "strip 1", "strip 2" }),
            "the file's newest content, in the place of the one it replaced; both appends");
    }

    [Test]
    public void AWriteThatThrows_DoesNotStopTheOthers()
    {
        var w = new FieldFileWriter();
        bool after = false;
        w.Write(null, () => throw new IOException("disk full"));
        w.Write(null, () => after = true);

        Assert.That(w.Flush(Wait), Is.True);
        Assert.That(after, Is.True);
    }

    [Test]
    public void Flush_WaitsForTheWriteRunning_AndSaysWhenItRanOut()
    {
        var w = new FieldFileWriter();
        using var release = new ManualResetEventSlim();
        w.Write(null, () => release.Wait(Wait));

        Assert.That(w.Flush(TimeSpan.FromMilliseconds(100)), Is.False, "still writing");
        release.Set();
        Assert.That(w.Flush(Wait), Is.True);
        Assert.That(new FieldFileWriter().Flush(TimeSpan.Zero), Is.True, "nothing given, nothing to wait for");
    }
}
