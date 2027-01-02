// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0


namespace AgOpenWeb.Services.Tests;

/// <summary>
/// With NTRIP on and no network the log was NTRIP's: a status line every 5 s that said nothing had arrived and
/// a retry line every 15 s, 6 in 10 of a 6 hour log, and a bug report carries its last 2000 lines (#1362).
/// </summary>
[TestFixture]
public class NtripLogNoiseTests
{
    /// <summary>The health timer's rule (<c>NtripClientService.HealthLineCallback</c>): a tick on which
    /// corrections arrived or were sent forgets what was said, and the line says the same while nothing does.</summary>
    private static int HealthLines(RepeatedLine line, int ticks, bool active)
    {
        int written = 0;
        for (int i = 0; i < ticks; i++)
        {
            if (active) line.Forget();
            else if (!line.Write("nothing arrived, nothing sent")) continue;
            written++;
        }
        return written;
    }

    [Test]
    public void Five_hours_with_no_corrections_are_thirty_health_lines_not_3600()
    {
        var line = new RepeatedLine(every: 120);

        Assert.That(HealthLines(line, ticks: 12, active: true), Is.EqualTo(12), "every 5 s while corrections arrive");
        Assert.That(HealthLines(line, ticks: 3600, active: false), Is.EqualTo(30), "once as they stop, then once in 10 minutes");
        Assert.That(HealthLines(line, ticks: 1, active: true), Is.EqualTo(1), "back: at once");
        Assert.That(HealthLines(line, ticks: 2, active: false), Is.EqualTo(1), "and once as they stop again");
    }

    [Test]
    public void The_same_reason_try_after_try_is_written_once_in_forty_and_a_new_reason_at_once()
    {
        var line = new RepeatedLine(every: 40);
        var written = new List<int>();
        var leftOut = new List<int>();
        for (int attempt = 1; attempt <= 1200; attempt++)   // 5 hours at one try in 15 s
        {
            int before = line.LeftOut;
            if (!line.Write("NoNetwork|")) continue;
            written.Add(attempt);
            leftOut.Add(before);
        }

        Assert.That(written, Has.Count.EqualTo(30));
        Assert.That(written.Take(3), Is.EqualTo(new[] { 1, 41, 81 }));
        Assert.That(leftOut.Take(3), Is.EqualTo(new[] { 0, 39, 39 }), "each line says how many it stands for");

        Assert.That(line.Write("Timeout|"), Is.True, "another reason");
        Assert.That(line.Write("NoNetwork|"), Is.True, "and the first again");
        Assert.That(line.Write("NoNetwork|"), Is.False);

        line.Forget();   // connected
        Assert.That(line.Write("NoNetwork|"), Is.True, "lost again after a connection: said");
        Assert.That(line.LeftOut, Is.Zero);
    }
}
