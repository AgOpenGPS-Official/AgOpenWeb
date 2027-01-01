// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Coverage;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The section control (100 Hz) and the GPS cycle's U-turn step ask the coverage map what is painted
/// with no lock. Painting within 50 m of the grid's edge, or an edit of the boundary, makes a larger
/// grid, and its origin, size and bits were put in place one after the other: a read in between found
/// ground painted before as not painted (a section in Auto told on over it), or ran past the end of the
/// bits and the GPS cycle was lost (IndexOutOfRangeException in the U-turn step).
/// </summary>
[TestFixture, NonParallelizable]
public class CoverageReadWhileGrowingTests
{
    [SetUp]
    public void SetUp() => ConfigurationStore.SetInstance(new ConfigurationStore());

    private static CoverageMapService Painted()
    {
        var svc = new CoverageMapService(ConfigurationStore.Instance);
        svc.SetFieldBounds(-100, 100, -100, 100);
        svc.MarkRectangleCovered(-20, 20, -20, 20);
        return svc;
    }

    [Test]
    public void Ground_painted_before_reads_as_painted_all_the_while_the_grid_grows()
    {
        const int rounds = 12;
        int wrong = 0;
        long reads = 0;
        Exception? thrown = null;

        for (int round = 0; round < rounds && thrown == null && wrong == 0; round++)
        {
            var svc = Painted();
            using var reading = new ManualResetEventSlim();
            bool done = false;
            var reader = new Thread(() =>
            {
                try
                {
                    while (!Volatile.Read(ref done))
                    {
                        for (int i = -19; i <= 19; i++)
                            if (!svc.IsPointCovered(i + 0.05, -i + 0.05)) wrong++;
                        reads += 39;
                        reading.Set();
                    }
                }
                catch (Exception ex) { thrown = ex; reading.Set(); }
            });
            reader.Start();
            reading.Wait();

            // Each box is larger than the grid on every side: a new grid with another origin and size.
            for (int half = 200; half <= 600; half += 100)
                svc.SetFieldBounds(-half, half, -half, half);

            Volatile.Write(ref done, true);
            reader.Join();
        }

        Assert.Multiple(() =>
        {
            Assert.That(thrown, Is.Null, "a read while the grid grows throws nothing");
            Assert.That(wrong, Is.Zero, $"painted ground read as not painted ({reads} reads)");
        });
    }

    [Test]
    public void The_grown_grid_is_read_as_it_is_painted_and_a_cleared_one_as_empty()
    {
        var svc = Painted();
        svc.SetFieldBounds(-300, 300, -300, 300);

        Assert.That(svc.IsPointCovered(0.05, 0.05), Is.True, "kept over the growth");
        Assert.That(svc.IsPointCovered(250.05, 250.05), Is.False);
        svc.MarkRectangleCovered(249, 251, 249, 251);
        Assert.That(svc.IsPointCovered(250.05, 250.05), Is.True, "painted on the grown grid");

        svc.ClearAll();
        Assert.That(svc.IsPointCovered(0.05, 0.05), Is.False, "the worked area cleared");
        svc.MarkRectangleCovered(-1, 1, -1, 1);
        Assert.That(svc.IsPointCovered(0.05, 0.05), Is.True, "painted again after it");

        svc.ClearFieldBounds();
        Assert.That(svc.IsPointCovered(0.05, 0.05), Is.False, "the field closed");
        svc.SetFieldBounds(-300, 300, -300, 300);
        Assert.That(svc.IsPointCovered(0.05, 0.05), Is.False, "another field starts empty");
    }
}
