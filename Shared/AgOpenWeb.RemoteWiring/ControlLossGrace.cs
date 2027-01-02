// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.Linq;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.ViewModels;

namespace AgOpenWeb.RemoteWiring;

/// <summary>
/// What ends when the screen in control goes, and when (#1221).
/// <para><b>Released</b> (the page let go): everything at once, as before.</para>
/// <para><b>Lost by accident</b> (its link closed, the deadman ran out): the tests at once (Free Drive, the steer
/// wizard and its motor test: the screen is their only stop), and the work (AutoSteer, the sections) after a grace
/// of <see cref="GraceMs"/>. The seat is kept for the screen that went (its tab, the same over a reload:
/// <c>ControlAuthority</c>), so only it picks the work up: back within the grace, it finds the work still on and is
/// told so. Another screen taking the work over left the cab screen an observer with no way to get it back. For the work the screen is not the operator's stop: the steer and work switches on
/// the modules are (and the wheel, on a steer module with a pressure or current sensor), screen or not. A 2.6 s stall on the cable to the screen (lost packets and TCP's
/// backoff) took AutoSteer off in the middle of a pass and left it off, with the tractor driving on.</para>
/// <para><b>The grace runs out</b> with no screen: the work ends, as before. A U-turn being driven then finishes and
/// lands first (AutoSteer off in the middle of a turn is the worst place for it), for at most
/// <see cref="TurnWaitMs"/> more. U-turns run as usual during the grace: blocking them would leave AutoSteer
/// steering straight past the turn line toward the fence.</para>
/// <para><b>Thread.</b> The host loop only: the wiring posts every call there, and its timer ticks there.</para>
/// </summary>
internal sealed class ControlLossGrace
{
    /// <summary>How long the work goes on with no screen in control.</summary>
    public const long GraceMs = 10_000;

    /// <summary>The longest a turn being driven when the grace runs out may take to land before the work ends anyway.</summary>
    public const long TurnWaitMs = 60_000;

    private readonly Func<string?> _workOn;
    private readonly Func<bool> _turning;
    private readonly Action<string, bool, bool> _end;
    private readonly Action<string> _log;

    private string? _reason;
    private long _lostAt;

    /// <param name="workOn">What of the work is on now ("AutoSteer", "AutoSteer and the sections"), or null for none.</param>
    /// <param name="turning">A U-turn is being driven.</param>
    /// <param name="end">The VM's ending: the reason, involuntary, and whether the work ends too
    /// (<c>MainViewModel.OnBrowserControlEnded</c>).</param>
    /// <param name="log">A line for the app's log.</param>
    public ControlLossGrace(Func<string?> workOn, Func<bool> turning, Action<string, bool, bool> end, Action<string> log)
    {
        _workOn = workOn;
        _turning = turning;
        _end = end;
        _log = log;
    }

    /// <summary>The grace for this view model: the work it has on, its U-turn being driven, its ending.</summary>
    public static ControlLossGrace For(MainViewModel vm, ISectionControlService sectionControl, Action<string> log) => new(
        workOn: () =>
        {
            // Every section whose own button is not Off counts, as OnBrowserControlEnded turns them off.
            bool sections = vm.IsSectionMasterOn || vm.IsManualSectionMode
                || sectionControl.SectionStates.Any(st => st.ButtonState != SectionButtonState.Off);
            return vm.IsAutoSteerEngaged ? (sections ? "AutoSteer and the sections" : "AutoSteer")
                : sections ? "the sections"
                // Played with both off (a stretch recorded so), it turns the sections on again further on.
                : vm.State.RecordedPath.IsDrivingRecordedPath ? "the recorded path" : null;
        },
        turning: () => vm.State.YouTurn.IsExecuting,
        end: (reason, involuntary, work) => vm.OnBrowserControlEnded(reason, involuntary, work),
        log: log);

    /// <summary>The work is on with no screen in control, and the grace has not ended it yet.</summary>
    public bool Pending => _reason != null;

    /// <summary>Control ended: released (<paramref name="involuntary"/> false), or lost by accident.</summary>
    public void Ended(string reason, bool involuntary, long nowMs)
    {
        var work = involuntary ? _workOn() : null;
        if (work == null)
        {
            _reason = null;
            _end(reason, involuntary, true);
            return;
        }
        _end(reason, true, false);
        _reason = reason;
        _lostAt = nowMs;
        _log($"{work} left on for {Secs(GraceMs)} s with no screen in control ({reason})");
    }

    /// <summary>A screen took control. Within the grace: nothing was turned off, and the notice for that screen says
    /// so; null when there was no grace running.</summary>
    public string? Taken(long nowMs)
    {
        if (_reason == null) return null;
        _reason = null;
        string gap = Secs(nowMs - _lostAt);
        // Stopped meanwhile from the tractor (the steer switch, the wheel): nothing went on to tell of.
        if (_workOn() is not { } work) { _log($"A screen took control after {gap} s"); return null; }
        _log($"A screen took control after {gap} s: {work} went on");
        return $"No screen was in control for {gap} s: {work} went on working";
    }

    /// <summary>On a timer: ends the work when the grace has run out and no turn is being driven (or the turn took
    /// too long to land).</summary>
    public void Check(long nowMs)
    {
        if (_reason == null) return;
        long gone = nowMs - _lostAt;
        if (gone < GraceMs) return;
        if (_turning() && gone < GraceMs + TurnWaitMs) return;
        var reason = _reason;
        _reason = null;
        _log($"No screen in control for {Secs(gone)} s: {_workOn() ?? "nothing"} off");
        _end(reason, true, true);
    }

    private static string Secs(long ms) => (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);
}
