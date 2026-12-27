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
