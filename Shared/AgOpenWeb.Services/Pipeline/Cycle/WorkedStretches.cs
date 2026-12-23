// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Pipeline;

/// <summary>
/// Which stretches of the planner's passes are worked: the drive's state the planner is asked with
/// (Plans/UTURN_PLANNER_BUILD_PLAN.md, 2.3; the maintainer, 2026-12-06). A stretch is worked when the
/// job's coverage map or this planner's driving on AutoSteer covers all of it but
/// <see cref="LeftOver"/>: ground worked by hand and in an earlier session counts, and a rig with no
/// sections still has its driving. A stretch taken over part-way is not worked, and stays in the
/// order; the planner has it driven whole, from one end.
/// With a headland the ground worked is what lies inside it: a pass runs on to the turn line, through the
/// headland, where the sections are off, so only the part of a stretch inside the headland line is asked of the
/// map (<see cref="ITurnPlanner.WorkedPart"/>, found as the planner is made).
/// When the operator clears the coverage nothing is worked any more (<see cref="Forget"/>;
/// <see cref="UTurnPlannerLink"/> sees the clear by <c>ICoverageMapService.TimesCleared</c>).
/// <para><b>Thread.</b> The GPS cycle's worker only (<see cref="UTurnPlannerLink"/>); its state is its own.</para>
/// <para><b>Per fix</b> it records the metres driven on the stretch the tractor is on, and looks at
/// the coverage of a few stretches not yet worked (<see cref="LookupsPerFix"/> coverage lookups at
/// most), going round them all in turn; a worked stretch is not looked at again. Nothing is
/// allocated while no stretch changes.</para>
/// </summary>
internal sealed class WorkedStretches
{
    /// <summary>How far apart along a stretch the coverage is looked at, metres.</summary>
    public const double SampleSpacing = 5.0;

    /// <summary>The most coverage lookups made in one fix: the steady budget is 2,000.</summary>
    public const int LookupsPerFix = 500;

    /// <summary>What may be left of a worked stretch, metres: the landing room, and never more than
    /// half the stretch.</summary>
    public static double LeftOver(Stretch s, double landingRoom) => Math.Min(landingRoom, s.Length / 2);

    private ITurnPlanner? _planner;
    private readonly HashSet<StretchId> _worked = new();
    private readonly Dictionary<StretchId, (double Lo, double Hi)> _driven = new();
    private readonly List<Stretch> _toLook = new();
    private int _next;
    /// <summary>The stretches worked, of the planner <see cref="Use"/> was given.</summary>
    public IReadOnlySet<StretchId> Worked => _worked;

    /// <summary>The planner whose stretches are kept. Another planner (a new field, track, nudge,
    /// tool or setting) has other stretches: what was driven goes, and the coverage tells again.</summary>
    public void Use(ITurnPlanner? planner)
    {
        if (ReferenceEquals(planner, _planner)) return;
        _planner = planner;
        _worked.Clear();
        _driven.Clear();
        _toLook.Clear();
        _next = 0;
        if (planner?.PassRange is not { } range) return;
        for (int p = range.Lowest; p <= range.Highest; p++)
            _toLook.AddRange(planner.Stretches(p));
    }

    /// <summary>The coverage was cleared: nothing is worked. The operator starts the field again, and what this
    /// kept of it (the stretches seen covered, and its own driving) is of the work cleared away. Held on to, a
    /// field driven to its end and cleared had no pass left to turn onto: "No U-turn: the next pass in this mode
    /// is not in the field" at every end (the maintainer, 2026-12-11).</summary>
    public void Forget()
    {
        var planner = _planner;
        _planner = null;
        Use(planner);
    }

    /// <summary>This fix: the tractor at <paramref name="here"/>, working on AutoSteer or not.</summary>
    public void Drove(Place? here, bool working)
    {
        if (!working || here is not { Kind: PlaceKind.OnStretch, Stretch: { } id }) return;
        Extend(id, here.S);
    }

    /// <summary>
    /// A planner turn driven to its end, from <paramref name="from"/> driven <paramref name="way"/> onto
    /// <paramref name="landedOn"/>. The turn is the planner's driving too: it leaves the pass inside the
    /// stretch and lands inside the next, where the planner put it, so the stretch left counts as driven
    /// to the end it was left by, and the one landed on from the end it is entered by.
    /// </summary>
    public void TurnDriven(StretchId from, Along way, NextStretch? landedOn)
    {
        if (Find(from) is { } left)
        {
            Extend(from, left.Exit(way));
            // The next turn is planned at the next fix: a stretch its driving has now worked is worked then, not when the
            // round of looks comes to it (Couto Ribeira: the app turned straight back onto the stretch just driven).
            if (!_worked.Contains(from) && IsWorked(left, null, out _))
            {
                _worked.Add(from);
                _driven.Remove(from);
            }
        }
        if (landedOn is { } onto && Find(onto.Stretch) is { } landed) Extend(onto.Stretch, landed.Entry(onto.Way));
    }

    /// <summary>A turn that leaves its pass less than this before where the sections stop on their own (the headland
    /// line, or the stretch's end where there is none) leaves nothing to tell, metres: the look-ahead and the turn's
    /// own start.</summary>
    public const double UntoldEnd = 5.0;

    /// <summary>How far apart the end of a pass a turn left is looked at, metres.</summary>
    public const double EndStep = 0.5;

    /// <summary>
    /// The end of a stretch a planner turn left unworked, metres (#1113): the ground between where the sections stop on
    /// their own (the end of <see cref="ITurnPlanner.WorkedPart"/> ahead) and where the job's coverage of the pass
    /// begins, when the turn left the pass, at <paramref name="leftAt"/>, more than <see cref="UntoldEnd"/> before that
    /// end. A turn that lands past an obstacle at the end of the next pass begins in the crop: the tool works the pass
    /// into the turn's first metres, and the headland laps stop at the headland line, so the ground between is never
    /// worked. 0 when the turn left at the end, when there is no coverage map, or when the pass was not being worked
    /// where it was left (the sections off). Looked at once, as the turn ends: some tens of coverage lookups.
    /// </summary>
    public double LeftUnworked(StretchId from, Along way, double leftAt, Func<double, double, bool>? isCovered)
    {
        if (isCovered == null || Find(from) is not { } s) return 0;
        var planner = _planner!;
        var work = planner.WorkedPart(s);
        double dir = way == Along.WithTrack ? 1 : -1;
        double end = way == Along.WithTrack ? work.To : work.From;
        double early = (end - leftAt) * dir;
        if (early <= UntoldEnd) return 0;
        var inputs = planner.Inputs;
        double shift = inputs.PassOffset(from.Pass) - inputs.SteerOffset(from.Pass, way);
        bool Covered(double at)
        {
            var (e, n) = ToolPoint(planner, s, at, way, shift);
            return isCovered(e, n);
        }
        // Worked where the turn left: else the sections were off, and the end is not the turn's.
        if (!Covered(leftAt)) return 0;
        // From the end back towards the turn: the first metre covered is where the work stopped. Half a step in from
        // the end, which the headland laps may reach.
        for (double back = EndStep / 2; back < early; back += EndStep)
            if (Covered(end - dir * back)) return back > UntoldEnd ? back : 0;
        return early;
    }

    private Stretch? Find(StretchId id)
    {
        if (_planner == null || id.Index < 0) return null;
        var all = _planner.Stretches(id.Pass);
        return id.Index < all.Count ? all[id.Index] : null;
    }

    private void Extend(StretchId id, double at)
    {
        if (_worked.Contains(id)) return;
        _driven[id] = _driven.TryGetValue(id, out var d) ? (Math.Min(d.Lo, at), Math.Max(d.Hi, at)) : (at, at);
    }

    /// <summary>This fix: a few stretches not yet worked looked at again, the coverage and the driving.</summary>
    public void Look(Func<double, double, bool>? isCovered)
    {
        if (_planner == null || _toLook.Count == 0) return;
        int lookups = 0;
        for (int tried = 0; tried < _toLook.Count && lookups < LookupsPerFix; tried++)
        {
            if (_next >= _toLook.Count) _next = 0;
            var s = _toLook[_next];
            if (_worked.Contains(s.Id)) { _toLook.RemoveAt(_next); continue; }
            bool worked = IsWorked(s, isCovered, out int made);
            lookups += made;
            if (worked)
            {
                _worked.Add(s.Id);
                _driven.Remove(s.Id);
                _toLook.RemoveAt(_next);
            }
            else _next++;
        }
    }

    /// <summary>One stretch looked at now (the one a turn is planned from, at its end), not in its turn.</summary>
    public bool LookAt(StretchId id, Func<double, double, bool>? isCovered)
    {
        if (_worked.Contains(id)) return true;
        if (Find(id) is not { } s || !IsWorked(s, isCovered, out _)) return false;
        _worked.Add(id);
        _driven.Remove(id);
        return true;
    }

    // Looks along the stretch until more than what may be left is found not covered.
    private bool IsWorked(Stretch s, Func<double, double, bool>? isCovered, out int lookups)
    {
        lookups = 0;
        var planner = _planner!;
        var inputs = planner.Inputs;
        var way = s.Only ?? Along.WithTrack;
        // The coverage is the tool's: the pass's own line, which a tool to one side is beside the tractor's.
        double shift = inputs.PassOffset(s.Id.Pass) - inputs.SteerOffset(s.Id.Pass, way);
        bool hasDriven = _driven.TryGetValue(s.Id, out var driven);
        int samples = (int)(s.Length / SampleSpacing) + 1;
        double step = samples > 1 ? s.Length / (samples - 1) : 0;
        var work = planner.WorkedPart(s);
        double allowed = Math.Min(inputs.Settings.LandingRoom, (work.To - work.From) / 2), left = 0;
        for (int i = 0; i < samples; i++)
        {
            double at = s.From + i * step;
            if (at < work.From - 1e-6 || at > work.To + 1e-6) continue;
            if (hasDriven && at >= driven.Lo - SampleSpacing / 2 && at <= driven.Hi + SampleSpacing / 2) continue;
            bool covered = false;
            if (isCovered != null)
            {
                var (e, n) = ToolPoint(planner, s, at, way, shift);
                covered = isCovered(e, n);
                lookups++;
            }
            if (!covered && (left += samples > 1 ? step : s.Length) > allowed) return false;
        }
        return true;
    }

    // The tool's point at a place along a stretch: the pass's own line, right of A to B (right of the heading driving
    // with the track, left of it against).
    private static (double E, double N) ToolPoint(ITurnPlanner planner, Stretch s, double at, Along way, double shift)
    {
        var p = planner.PointOn(s.Id.Pass, at, way);
        double side = way == Along.WithTrack ? 1 : -1;
        return (p.Easting + side * Math.Cos(p.Heading) * shift, p.Northing - side * Math.Sin(p.Heading) * shift);
    }
}
