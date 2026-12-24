// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Pipeline;

/// <summary>
/// The GPS cycle's side of the U-turn planner (Plans/UTURN_PLANNER_BUILD_PLAN.md, 2.2), part of
/// <see cref="UTurnStep"/>: it keeps the <see cref="TurnPlannerService"/>'s inputs those of the
/// field, track, nudge, rig and settings of this fix, says where the tractor is on its stretch and
/// where the stretch ends ahead (<see cref="Here"/>), and holds the questions put to the planner
/// and their answers. A search never runs here: <see cref="Ask"/> posts it to the service's worker and
/// the answer is read on a later fix.
/// <para><b>Thread.</b> The GPS cycle's worker only: every member is called from the cycle, and
/// its state is its own. What crosses to the planner's worker crosses through the service (a post;
/// the answer comes back on the question).</para>
/// <para><b>Per fix</b> it compares references and numbers, and allocates nothing while nothing has
/// changed but the place on the stretch (one small answer). New inputs are built only when the
/// field, the track, the nudge, the headland, the rig or a U-turn setting changes; the field and the
/// track are compared by reference, as the present turn line is (<see cref="UTurnStep"/>), the
/// hard and drive-through flags by value, since they are switched on the same objects.</para>
/// </summary>
internal sealed class UTurnPlannerLink : IPlannerView
{
    private readonly TurnPlannerService _service;
    private readonly ConfigurationStore _config;
    private readonly Func<double, double, bool>? _isCovered;
    // How many times the coverage has been cleared, and the count last seen: a clear and nothing is worked.
    private readonly Func<int>? _timesCleared;
    private int _cleared;
    private readonly WorkedStretches _worked = new();
    private InputsKey _key;
    private bool _hasKey;
    // The questions put to the planner and still wanted: an end's candidates, all at once.
    private readonly List<PlannerQuestion> _questions = new();

    public UTurnPlannerLink(TurnPlannerService service, ConfigurationStore config, Func<double, double, bool>? isCovered = null,
        Func<int>? timesCleared = null)
    {
        _service = service;
        _config = config;
        _isCovered = isCovered;
        _timesCleared = timesCleared;
        _cleared = timesCleared?.Invoke() ?? 0;
    }

    /// <summary>The stretches worked, of <see cref="Planner"/>: the drive's state (<see cref="WorkedStretches"/>).</summary>
    public IReadOnlySet<StretchId> Worked => _worked.Worked;

    /// <summary>Looks at one stretch now: whether it is worked (the one a turn is planned from).</summary>
    public bool IsWorked(StretchId id) => _worked.LookAt(id, _isCovered);

    /// <summary>A planner turn driven to its end (<see cref="WorkedStretches.TurnDriven"/>); the end of the stretch it
    /// left unworked, metres (<see cref="WorkedStretches.LeftUnworked"/>).</summary>
    public double TurnDriven(StretchId from, Along way, double leftAt, NextStretch landedOn)
    {
        double left = _worked.LeftUnworked(from, way, leftAt, _isCovered);
        _worked.TurnDriven(from, way, landedOn);
        return left;
    }

    /// <summary>The planner for this fix's inputs, once made.</summary>
    public ITurnPlanner? Planner => _service.Planner;

    /// <summary>There is a field and a track to plan in (<see cref="TurnPlannerService.Inputs"/>).</summary>
    public bool HasInputs => _service.Inputs != null;

    /// <summary>Why no planner could be made for this fix's inputs (<see cref="TurnPlannerService.Failure"/>).</summary>
    public string? Failure => _service.Failure;

    /// <summary>Where the tractor is on its pass this fix, and where its stretch ends ahead; null
    /// with no planner yet, no track to steer on, or during a turn.</summary>
    public Place? Here { get; private set; }

    /// <summary>The question last put to the planner, while it is wanted.</summary>
    public PlannerQuestion? Question => _questions.Count > 0 ? _questions[^1] : null;

    /// <summary>The questions put to the planner and not yet answered.</summary>
    public int Waiting
    {
        get
        {
            int n = 0;
            foreach (var q in _questions) if (!q.IsDone) n++;
            return n;
        }
    }

    /// <summary>
    /// This fix: the planner's inputs kept those of the field and track, the tractor located on its
    /// pass, and what is worked kept (<paramref name="working"/>: on AutoSteer, on a pass, not in a
    /// turn). With no field or no track the planner is let go.
    /// </summary>
    public void Follow(Boundary? boundary, Models.Track.Track? track, IReadOnlyList<Vec3>? workHeadland,
        GuidanceWorkingState guidance, double easting, double northing, bool locate, bool working = false)
    {
        var key = KeyOf(boundary, track, guidance.NudgeOffset, workHeadland);
        if (!_hasKey || !key.Equals(_key))
        {
            string why = _hasKey ? key.ChangedFrom(_key) : "first inputs";
            _key = key;
            _hasKey = true;
            CallOff();
            _service.Use(PlannerInputsFromApp.Build(boundary, track, guidance.NudgeOffset, _config, workHeadland), why);
        }

        Here = locate && _service.Planner is { } planner
            ? planner.Locate(new Vec2(easting, northing), guidance.HowManyPathsAway,
                guidance.IsHeadingSameWay ? Along.WithTrack : Along.AgainstTrack)
            : null;

        _worked.Use(_service.Planner);
        if (_timesCleared?.Invoke() is { } cleared && cleared != _cleared)
        {
            _cleared = cleared;
            _worked.Forget();
        }
        _worked.Drove(Here, working && locate);
        _worked.Look(_isCovered);
    }

    /// <summary>Puts a question to the planner's worker, after those already there (an end's candidates are put
    /// at once, in order). The asker calls off the ones it no longer wants.</summary>
    public PlannerQuestion Ask(TurnRequest request)
    {
        _questions.RemoveAll(static q => q.IsDone);
        var question = _service.AskTurn(request);
        _questions.Add(question);
        return question;
    }

    /// <summary>What the planner's table of turns is filled for (<see cref="TurnPlannerService.FillAround"/>).</summary>
    public void FillAround(TurnMode mode, int pass) => _service.FillAround(mode, pass);

    /// <inheritdoc/>
    public TurnHelp? HelpFor(StretchId from, Along way, StretchId to, Along landWay) => _service.HelpFor(from, way, to, landWay);

    /// <inheritdoc/>
    public PlannerQuestion<TurnHelpFound> AskHelp(TurnRequest request) => _service.AskHelp(request);

    /// <summary>The first turn's side, asked of the planner's worker (it walks the work area).</summary>
    public PlannerQuestion<FirstSide> AskFirstSide(StretchId on, Along way, TurnMode mode) => _service.AskFirstSide(on, way, mode);

    /// <summary>Puts a manual turn to the planner; the questions asked before are called off.</summary>
    public PlannerQuestion AskManual(ManualTurnRequest request)
    {
        CallOff();
        var question = _service.AskManualTurn(request);
        _questions.Add(question);
        return question;
    }

    /// <summary>The questions are no longer wanted.</summary>
    public void CallOff()
    {
        foreach (var q in _questions) q.CallOff();
        _questions.Clear();
    }

    private InputsKey KeyOf(Boundary? boundary, Models.Track.Track? track, double nudge, IReadOnlyList<Vec3>? workHeadland)
    {
        var outer = boundary?.OuterBoundary;
        var inner = boundary?.InnerBoundaries;
        // Which obstacles are drive-through: switched on the same polygons, so read each fix.
        long driveThrough = 0;
        if (inner != null)
            for (int i = 0; i < inner.Count; i++)
                driveThrough = driveThrough * 31 + (inner[i].IsDriveThrough ? 1 : 2);
        var c = _config;
        var g = c.Guidance;
        return new InputsKey(
            boundary, outer, outer?.Points, outer?.Points.Count ?? 0, outer?.IsHard ?? false,
            inner, inner?.Count ?? 0, driveThrough,
            track, track?.Points, track?.Points.Count ?? 0, track?.IsClosed ?? false, track?.NoPassOffset ?? false, nudge,
            workHeadland, workHeadland?.Count ?? 0,
            c.ActualToolWidth, c.Tool.Overlap, RigGeometry.Stamp(c.Vehicle, c.Tool), c.Tool.Width,
            g.UTurnRadius, g.UTurnDistanceFromBoundary, g.MaxTurnLength, g.UTurnExtension);
    }

    // Everything the inputs are built from, compared by reference where the object is replaced when it changes.
    private readonly record struct InputsKey(
        object? Boundary, object? Outer, object? OuterPoints, int OuterCount, bool OuterHard,
        object? Inner, int InnerCount, long DriveThrough,
        object? Track, object? TrackPoints, int TrackCount, bool TrackClosed, bool NoPassOffset, double Nudge,
        object? WorkHeadland, int WorkHeadlandCount,
        double ToolWidth, double Overlap, int RigStamp, double StoredToolWidth,
        double Radius, double FromBoundary, double MaxTurnLength, double Extension)
    {
        /// <summary>What differs from <paramref name="was"/>, for the log: why the planner is made again.</summary>
        public string ChangedFrom(InputsKey was)
        {
            if (was.Boundary == null || was.Track == null) return "a field or track opened";
            var what = new List<string>();
            if (!ReferenceEquals(Boundary, was.Boundary)) what.Add("boundary object");
            if (!ReferenceEquals(Outer, was.Outer) || !ReferenceEquals(OuterPoints, was.OuterPoints) || OuterCount != was.OuterCount)
                what.Add("outer boundary");
            if (OuterHard != was.OuterHard) what.Add("hard fence");
            if (!ReferenceEquals(Inner, was.Inner) || InnerCount != was.InnerCount) what.Add("obstacles");
            if (DriveThrough != was.DriveThrough) what.Add("drive-through");
            if (!ReferenceEquals(Track, was.Track)) what.Add("track object");
            if (!ReferenceEquals(TrackPoints, was.TrackPoints) || TrackCount != was.TrackCount) what.Add("track points");
            if (TrackClosed != was.TrackClosed || NoPassOffset != was.NoPassOffset) what.Add("track kind");
            if (Nudge != was.Nudge) what.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"nudge {was.Nudge:F2} -> {Nudge:F2}"));
            if (!ReferenceEquals(WorkHeadland, was.WorkHeadland) || WorkHeadlandCount != was.WorkHeadlandCount)
                what.Add(WorkHeadland == null ? "headland off" : was.WorkHeadland == null ? "headland on" : "headland line");
            if (ToolWidth != was.ToolWidth || Overlap != was.Overlap || StoredToolWidth != was.StoredToolWidth) what.Add("tool width");
            if (RigStamp != was.RigStamp) what.Add("rig");
            if (Radius != was.Radius || FromBoundary != was.FromBoundary || MaxTurnLength != was.MaxTurnLength
                || Extension != was.Extension) what.Add("U-turn settings");
            return what.Count == 0 ? "unknown" : string.Join(", ", what);
        }
    }
}
