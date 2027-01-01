// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.WorkingDayScenarios.Tests;

/// <summary>
/// Did the heap grow over the day? It is read with no field open after each job, and the coverage
/// map keeps its arrays after a field is closed for the next one to use, so a reading is as big as
/// the field closed last: 36 MB after Quinta Torta, 67 MB after Tapada da Casa, 92 MB after Baetas
/// (the nightly of 2027-01-01). Readings after different fields say nothing of each other; the
/// finding compared them (#1077: "at least 20 MB in 4 h", which was Olival against Tapada). Only
/// readings after the same field are compared: a leak is in every later one, so a field's growth is
/// its lowest later reading over its first. Seven jobs on Olival one after another read 40.6, 40.4,
/// 40.5, 40.7 MB (2027-01-01): what is kept is one field's, not each field's.
/// </summary>
public static class HeapOverDay
{
    /// <summary>One reading with no field open: the field closed before it and when.</summary>
    public sealed record Reading(string Code, string Field, DateTime Clock, double HeapMB);

    /// <summary>A field's growth: its first reading and the lowest of its later ones.</summary>
    public sealed record Growth(Reading First, Reading LowestLater)
    {
        public double MB => LowestLater.HeapMB - First.HeapMB;
    }

    /// <summary>The field whose readings grew most, from <paramref name="from"/> on; null when no field
    /// was closed twice in that time (nothing to compare).</summary>
    public static Growth? Most(IEnumerable<Reading> readings, DateTime from)
    {
        Growth? most = null;
        foreach (var field in readings.Where(r => r.Clock >= from && r.Field.Length > 0).GroupBy(r => r.Field, StringComparer.Ordinal))
        {
            var byTime = field.OrderBy(r => r.Clock).ToList();
            if (byTime.Count < 2) continue;
            var g = new Growth(byTime[0], byTime.Skip(1).MinBy(r => r.HeapMB)!);
            if (most == null || g.MB > most.MB) most = g;
        }
        return most;
    }
}
