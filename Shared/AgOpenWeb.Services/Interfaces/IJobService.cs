// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Job;

namespace AgOpenWeb.Services.Interfaces;

/// <summary>
/// Per-session work tracking. A <see cref="Job"/> owns coverage paint,
/// section-log events, and notes for one work session against an
/// <see cref="AgOpenWeb.Models.Field"/>; field geometry stays on the
/// field. See <c>Plans/FIELDS_AND_JOBS_PLAN.md</c> for the design.
/// </summary>
public interface IJobService
{
    /// <summary>
    /// Jobs for one field, ordered by <see cref="Job.LastOpenedAt"/>
    /// descending (most recently touched first).
    /// </summary>
    IReadOnlyList<JobSummary> ListJobs(string fieldName);

    /// <summary>
    /// Every job across every field, ordered by
    /// <see cref="Job.LastOpenedAt"/> descending. Powers the
    /// <c>ResumeTaskDialog</c> cross-field history.
    /// </summary>
    IReadOnlyList<JobSummary> ListAllJobs();

    /// <summary>
    /// Load one job's full metadata. Returns null if not found.
    /// </summary>
    Job? GetJob(string fieldName, string taskName);

    /// <summary>
    /// Create a new job, persist <c>job.json</c>, mark it active.
    /// </summary>
    /// <param name="fieldName">Parent field folder name.</param>
    /// <param name="workType">Free-text work type (Decision #1).</param>
    /// <param name="notes">Operator notes (multi-line allowed).</param>
    /// <param name="taskName">
    /// Optional explicit name. If null/empty, a default
    /// <c>YYYY-MM-DD_&lt;work_type&gt;</c> is generated and
    /// auto-bumped (<c>_2</c>, <c>_3</c>, …) on collision.
    /// </param>
    Job CreateJob(string fieldName, string workType, string notes, string? taskName = null);

    /// <summary>
    /// If an in-progress job exists for this field, resume the most
    /// recent one. Otherwise create a fresh job with default values
    /// (used by the M2 silent-path flow before the dialog UI lands).
    /// </summary>
    Job GetOrCreateDefaultJob(string fieldName);

    /// <summary>
    /// Coverage painted with no job is autosaved to <c>jobs/_unsaved/</c> (#1244). One found when
    /// the field opens was left by a session that ended without saving (a power cut, a crash): it
    /// becomes a job of its own, in progress, named by its date, and its name is returned (null when
    /// there was none). The job is not made active. A folder with no coverage in it is removed.
    /// </summary>
    string? KeepUnsavedCoverage(string fieldName);

    /// <summary>Remove <c>jobs/_unsaved/</c>: the session's coverage was saved to a job, or the
    /// operator chose to discard it.</summary>
    void DiscardUnsavedCoverage(string fieldName);

    /// <summary>
    /// Suggestions for the New-Job WorkType autocomplete.
    /// <see cref="JobWorkTypeSuggestions.Seed"/> first, then distinct
    /// prior labels across all known jobs (case-insensitive, recency-ordered).
    /// </summary>
    IReadOnlyList<string> SuggestWorkTypes();

    /// <summary>
    /// Resume an existing job. Per Decision #3, this flips
    /// <see cref="Job.Status"/> back to <see cref="JobStatus.InProgress"/>,
    /// clears <see cref="Job.EndedAt"/>, bumps <see cref="Job.LastOpenedAt"/>,
    /// and persists. Coverage and section-log files are appended to,
    /// not replaced, and the job's totals are counted on from what it has.
    /// </summary>
    void ResumeJob(string fieldName, string taskName);

    /// <summary>
    /// Close the active job: stamp <see cref="Job.EndedAt"/>, set status,
    /// persist, clear <see cref="ActiveJob"/>. No-op if no active job.
    /// </summary>
    void CloseCurrentJob(JobStatus closingStatus = JobStatus.Done);

    /// <summary>
    /// Persist the active job and clear <see cref="ActiveJob"/> without
    /// changing <see cref="Job.Status"/> or stamping
    /// <see cref="Job.EndedAt"/>. Used when a field is closed without an
    /// explicit operator "Close Job" action — the next open of the same
    /// field will resume the same in-progress job rather than creating a
    /// new default. No-op if no active job.
    /// </summary>
    /// <param name="workedAreaSquareMetres">The job's worked area, m²: its coverage's
    /// (<c>ICoverageMapService.TotalWorkedArea</c>) when that coverage has just been saved under the
    /// job. Null keeps the area the job has.</param>
    void SuspendCurrentJob(double? workedAreaSquareMetres = null);

    /// <summary>
    /// Persist the active job with its totals and keep it active: the app stopping or going to the
    /// background saves the open field without closing it, and the job's totals go with it. No-op if
    /// no active job.
    /// </summary>
    /// <param name="workedAreaSquareMetres">As <see cref="SuspendCurrentJob"/>.</param>
    void SaveActiveJob(double? workedAreaSquareMetres = null);

    /// <summary>
    /// Count a step of the way driven into the active job, metres (<see cref="Job.DistanceTraveledMeters"/>):
    /// each step of the field data card's trip distance, so the same steps are left out (under 0.1 m, a
    /// jump over 50 m). Written with the job's next save; a resumed job goes on from its total.
    /// Nothing without an active job.
    /// </summary>
    void CountDriven(double meters);

    /// <summary>
    /// Count a U-turn completed with the active job (<see cref="Job.UTurnCount"/>): the GPS cycle's
    /// turn-complete signal. Written with the job's next save. Nothing without an active job.
    /// </summary>
    void CountUTurn();

    /// <summary>
    /// Delete a job and all of its files (<c>job.json</c>, coverage,
    /// section log) from disk. Refuses to delete the currently
    /// <see cref="ActiveJob"/> — close or switch first.
    /// </summary>
    /// <returns>True if a job was deleted, false if it didn't exist.</returns>
    /// <exception cref="InvalidOperationException">Thrown when attempting
    /// to delete the active job.</exception>
    bool DeleteJob(string fieldName, string taskName);

    /// <summary>
    /// The job currently receiving coverage / section-log writes, or null
    /// if the user has only opened a field for view (Decision #2).
    /// </summary>
    Job? ActiveJob { get; }

    /// <summary>
    /// Keep the machine the active job is worked with (#547): the job's copy is replaced and its
    /// job.json saved when it differs. Nothing without an active job.
    /// </summary>
    void RecordRig(JobRig rig);

    /// <summary>
    /// Fired whenever <see cref="ActiveJob"/> changes (including to null).
    /// </summary>
    event EventHandler<Job?>? ActiveJobChanged;
}
