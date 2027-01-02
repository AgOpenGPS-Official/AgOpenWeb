// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgOpenWeb.Models.Job;
using AgOpenWeb.Services.Storage;

namespace AgOpenWeb.Services.Fields;

/// <summary>
/// Wraps existing per-field coverage into a synthetic <c>imported-*</c>
/// job so the per-job coverage layout introduced by #349 has somewhere
/// to put data that pre-dates the Field/Job split.
/// </summary>
/// <remarks>
/// Idempotent: skips if <c>&lt;field&gt;/jobs/</c> already exists, unless a
/// move was interrupted (an <c>imported-*</c> job with no job.json): that one
/// is finished (#1391). Run on every open; safe to call repeatedly.
/// </remarks>
public static class LegacyFieldMigrationService
{
    /// <summary>
    /// Coverage file names written by <c>CoverageMapService</c> in the
    /// pre-#349 world. Migration relocates whichever of these are present
    /// into the imported job folder; absent files are silently skipped.
    /// </summary>
    internal static readonly string[] LegacyCoverageFiles =
    {
        "coverage_detect.bin",   // RLE-compressed detection bits (COVD)
        "coverage_disp.bin",     // section display bitmap
        "Sections.txt"           // legacy AgOpenGPS quad strips
    };

    /// <summary>
    /// If <paramref name="fieldDirectory"/> contains legacy coverage but
    /// no <c>jobs/</c> folder, wrap that coverage into a single
    /// <c>jobs/imported-&lt;mtime&gt;/</c> job and return true. Returns
    /// false (no-op) if migration is unnecessary.
    /// </summary>
    public static bool MigrateIfNeeded(string fieldDirectory)
    {
        if (string.IsNullOrWhiteSpace(fieldDirectory))
            throw new ArgumentException("fieldDirectory must be set", nameof(fieldDirectory));
        if (!Directory.Exists(fieldDirectory))
            return false;

        // Idempotence guard. The presence of jobs/ means this field has
        // already been through migration (or was created post-#349), unless
        // the app was stopped in the middle of it.
        var interrupted = FindInterrupted(fieldDirectory);
        if (interrupted == null && Directory.Exists(JobJsonService.JobsRoot(fieldDirectory)))
            return false;

        var present = FindLegacyCoverageFiles(fieldDirectory);
        if (present.Length == 0 && interrupted == null)
            return false;

        var moved = interrupted == null
            ? Array.Empty<string>()
            : FindLegacyCoverageFiles(JobJsonService.JobDirectory(fieldDirectory, interrupted));
        var mtime = GetMaxMTime(present.Concat(moved), fieldDirectory);
        var taskName = interrupted ?? BuildImportedTaskName(mtime);
        var jobDir = JobJsonService.JobDirectory(fieldDirectory, taskName);

        Directory.CreateDirectory(jobDir);

        foreach (var src in present)
        {
            var dst = Path.Combine(jobDir, Path.GetFileName(src));
            File.Move(src, dst);
        }

        // Write job.json LAST. If the process dies mid-move (some coverage
        // in jobs/, no job.json yet), the next open finds the job without
        // its record and finishes it. Writing job.json first would mark the
        // job as "done" before its coverage was actually relocated.
        var fieldName = Path.GetFileName(fieldDirectory.TrimEnd(Path.DirectorySeparatorChar))
                        ?? string.Empty;
        var job = new Job
        {
            FieldName = fieldName,
            TaskName = taskName,
            WorkType = "imported",
            Notes = "Imported from legacy field",
            StartedAt = mtime,
            EndedAt = mtime,
            LastOpenedAt = mtime,
            Status = JobStatus.Done
        };
        JobJsonService.Save(job, fieldDirectory);

        return true;
    }

    // The imported job whose move was not finished: its job.json, written last, was never there. A job
    // whose job.json was damaged or cut off has its backup, or the damaged file set aside: not this.
    private static string? FindInterrupted(string fieldDirectory)
    {
        var root = JobJsonService.JobsRoot(fieldDirectory);
        if (!Directory.Exists(root)) return null;
        return Directory.EnumerateDirectories(root, ImportedPrefix + "*")
            .Select(d => Path.GetFileName(d))
            .FirstOrDefault(task => !Directory.EnumerateFiles(JobJsonService.JobDirectory(fieldDirectory, task),
                Path.GetFileName(JobJsonService.JobFilePath(fieldDirectory, task)) + "*")
                .Any(f => !f.EndsWith(AtomicJsonFile.TempSuffix, StringComparison.OrdinalIgnoreCase)));   // stopped while writing it: unfinished too
    }

    private static string[] FindLegacyCoverageFiles(string fieldDirectory)
    {
        var found = new System.Collections.Generic.List<string>();
        foreach (var name in LegacyCoverageFiles)
        {
            var path = Path.Combine(fieldDirectory, name);
            if (File.Exists(path)) found.Add(path);
        }
        return found.ToArray();
    }

    private static DateTime GetMaxMTime(IEnumerable<string> files, string fieldDirectory)
    {
        var max = DateTime.MinValue;
        foreach (var f in files)
        {
            var t = File.GetLastWriteTime(f);
            if (t > max) max = t;
        }
        if (max == DateTime.MinValue)
            max = Directory.GetLastWriteTime(fieldDirectory);
        return max;
    }

    private static string BuildImportedTaskName(DateTime mtime) =>
        ImportedPrefix + mtime.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);

    private const string ImportedPrefix = "imported-";
}
