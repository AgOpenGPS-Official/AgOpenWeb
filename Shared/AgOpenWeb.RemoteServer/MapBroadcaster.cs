// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// Background broadcaster. The Scene + Tick feed runs on a 10 Hz PeriodicTimer;
// coverage is event-driven off CoverageUpdated (snapshot on (re)init, deltas
// after). PeriodicTimer (not DispatcherTimer) — off the UI thread, no Avalonia dep.
//
// Frames are encoded once (WireCodec) and fanned out to every client by the raw
// WebSocketHub. Newly-connected clients are seeded via SeedProvider below.

using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.RemoteServer;

public sealed class MapBroadcaster : IAsyncDisposable
{
    private readonly WebSocketHub _ws;
    private readonly SceneProjector _projector;
    /// <summary>The Scene projector — exposed so the host can attach VM-coupled
    /// providers (e.g. the Field Builder headland-segment list) that ride the Scene frame.</summary>
    public SceneProjector Projector => _projector;
    private readonly ICoverageMapService _coverage;
    private readonly CoverageProjector _coverageProjector;
    private readonly ControlAuthority _authority;
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    private long _sceneVersion;
    private long _lastFingerprint = long.MinValue;
    private long _lastConfigFp = long.MinValue;

    /// <summary>Send the Config frame on the next tick even if no value changed.</summary>
    public void ResendConfig() => Volatile.Write(ref _lastConfigFp, long.MinValue);
    private long _lastProfilesFp = long.MinValue;
    private long _lastNtripFp = long.MinValue;
    private long _lastMountpointsFp = long.MinValue;
    private long _lastWebCardsFp = long.MinValue;
    private long _lastFieldOpsFp = long.MinValue;
    private long _lastAgShareFp = long.MinValue;
    private long _lastAppInfoFp = long.MinValue;
    private long _lastFieldToolsFp = long.MinValue;
    private SceneDto _currentScene;
    private Task? _loop;

    private int _statusTick;
    private IsobusDto? _lastIsobus;
    private int _perimTick; // throttles the crisp-edge perimeter broadcast to ~2 Hz
    // The direction markers the screens have (#1304): how many, and of which generation (the worked
    // area cleared or a job's loaded starts another, and the screens get them all again). Loop only.
    private int _marksSent, _marksGeneration = -1;
    // Set by the host (App.axaml.cs) — projects the live SteerWizardViewModel to a
    // WizardDto, or null when the remote wizard isn't open. Sent every tick while open
    // (the calibration steps need live phase/angle updates).
    public Func<WizardDto?>? WizardProvider { get; set; }
    // Host-driven Recorded Path read-frame: the panel's UI state lives in the VM, so the
    // host projects it (like the wizard). Read every tick, re-sent on a fingerprint change.
    public Func<RecordedPathDto?>? RecordedPathProvider { get; set; }
    private long _lastRecPathFp = long.MinValue;
    // Host-driven pending confirm/error dialog (#109). Read every tick, re-sent on change.
    public Func<PromptDto?>? PromptProvider { get; set; }

    /// <summary>The VT card's frames for a new client (see RemoteServerHost).</summary>
    public Func<IReadOnlyList<byte[]>>? VtSeedProvider { get; set; }

    /// <summary>Toasts raised while no screen was connected, drained by the first that does (RemoteServerHost.ShowToastOrHold).</summary>
    public Func<IReadOnlyList<byte[]>>? HeldToastsProvider { get; set; }

    /// <summary>The VT card's frames since the last tick, drained (see RemoteServerHost).</summary>
    public Func<IReadOnlyList<byte[]>?>? VtFramesProvider { get; set; }
    private PromptDto _lastPrompt = PromptDto.None;
    // Host-driven Boundary read-frame (menu list + live drive-around recording state).
    public Func<BoundaryDto?>? BoundaryProvider { get; set; }
    private long _lastBoundaryFp = long.MinValue;
    // Host-supplied persisted web-camera view (pitch radians, zoom px/m). Read once
    // per connection and sent in the seed so the client restores its last tilt+zoom.
    public Func<(double Pitch, double Zoom, int CameraMode)?>? ViewPrefsProvider { get; set; }
    private volatile bool _coverageInitSent;
    private double _lastCellSize;
    // Last coverage grid announced to clients (origin + dims). A change here with the SAME cell
    // size is a bounds-EXPANSION: the added ground is empty, so we send a new init only and the
    // client re-anchors its existing coverage — no rescan, no resend. A cell-size change or a
    // full reload still forces a fresh snapshot.
    private double _lastOriginE = double.NaN, _lastOriginN = double.NaN;
    private int _lastWidth = -1, _lastHeight = -1;
    private volatile bool _coverageReload; // set by OnCoverageUpdated on a full reload
    private volatile bool _snapshotInFlight; // a full coverage snapshot is building/broadcasting off-loop
    private Task? _snapshotTask;

    public MapBroadcaster(WebSocketHub ws, SceneProjector projector,
        ICoverageMapService coverage, CoverageProjector coverageProjector,
        ControlAuthority authority)
    {
        _ws = ws;
        _projector = projector;
        _coverage = coverage;
        _coverageProjector = coverageProjector;
        _authority = authority;
        _currentScene = projector.BuildScene(0);
        _ws.SeedProvider = BuildSeed;
    }

    // Frames sent to a client the instant it connects: the current Scene plus a
    // full coverage snapshot (non-draining, so it doesn't disturb the delta
    // sent-bitset the broadcast loop uses for everyone else).
    private IReadOnlyList<byte[]> BuildSeed()
    {
        var frames = new List<byte[]>
        {
            WireCodec.EncodeScene(_currentScene),
            WireCodec.EncodeStatus(_projector.BuildStatus()),
            WireCodec.EncodeConfig(_projector.BuildConfig()),
            WireCodec.EncodeProfiles(_projector.BuildProfiles()),
            WireCodec.EncodeNtripProfiles(_projector.BuildNtripProfiles()),
            WireCodec.EncodeWebCards(_projector.BuildWebCards()),
            WireCodec.EncodeFieldOps(_projector.BuildFieldOps()),
            WireCodec.EncodeAgShare(_projector.BuildAgShare()),
            WireCodec.EncodeAppInfo(_projector.BuildAppInfo()),
            WireCodec.EncodeFieldTools(_projector.BuildFieldTools()),
            WireCodec.EncodeRecordedPath(RecordedPathProvider?.Invoke() ?? EmptyRecordedPath),
            WireCodec.EncodeBoundary(BoundaryProvider?.Invoke() ?? EmptyBoundary),
            WireCodec.EncodeControlState(_authority.Snapshot()),
            WireCodec.EncodePrompt(PromptProvider?.Invoke() ?? PromptDto.None),
        };
        if (VtSeedProvider?.Invoke() is { } vt)
            frames.AddRange(vt);
        if (HeldToastsProvider?.Invoke() is { } held)
            frames.AddRange(held);
        if (ViewPrefsProvider?.Invoke() is { } vp)
            frames.Add(WireCodec.EncodeViewPrefs(vp.Pitch, vp.Zoom, vp.CameraMode));
        // A screen that comes back (its link dropped) with the wizard on it: the host closed it.
        if (WizardProvider?.Invoke() is { Closed: true } closed)
            frames.Add(WireCodec.EncodeWizard(closed));
        if (_coverageProjector.BuildInit() is { } init)
        {
            frames.Add(WireCodec.EncodeCoverageInit(init, reset: true)); // fresh client → rebuild from the seed snapshot
            if (_coverageProjector.Snapshot() is { } snap)
                frames.Add(WireCodec.EncodeCoverageRuns(snap));
        }
        // All the direction markers. A frame of the loop's that overlaps these replaces them from its
        // own first index, so none is there twice.
        frames.Add(WireCodec.EncodeDirectionMarks(0, _coverage.GetDirectionMarks(0, out _)));
        return frames;
    }

    /// <summary>Follow coverage and start the 10 Hz loop. With <paramref name="loop"/> false
    /// nothing is broadcast until <see cref="BroadcastOnceAsync"/> is called: the host-loop
    /// budget (HostLoopBudgetTests) runs the ticks itself, to count what each one costs.</summary>
    public void Start(bool loop = true)
    {
        if (_started) return;
        _started = true;
        _coverage.CoverageUpdated += OnCoverageUpdated;
        _coverage.BoundsExpanded += OnBoundsExpanded;
        if (loop)
        {
            _loop = Task.Run(() => RunAsync(_cts.Token));
            _deadman = Task.Run(() => DeadmanAsync(_cts.Token));
        }
    }

    private Task? _deadman;

    /// <summary>
    /// The deadman, on a timer of its own: a holder whose presence heartbeat has lapsed
    /// is revoked and the failsafe runs, whatever the broadcast is doing. It ran at the top
    /// of the broadcast tick, so a tick stuck in a send (a phone in a pocket) stopped it, and
    /// AutoSteer stayed engaged with the operator's tablet gone (DEADMAN-BLOCKED-BY-A-PHONE).
    /// </summary>
    private async Task DeadmanAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try { _authority.SweepStale(); }
                catch { /* a failsafe handler's fault must not stop the deadman */ }
            }
        }
        catch (OperationCanceledException) { }
    }

    private bool _started;

    // Bounds growth / cell-size rescale changes the grid. We DON'T force a full re-init here:
    // the broadcast loop notices the grid change by comparing BuildInit() to the last-announced
    // grid, and picks re-anchor (grow, same cell size) vs. full snapshot (cell-size change)
    // itself. Left as a no-op hook (kept subscribed for clarity / future use).
    private void OnBoundsExpanded(object? sender, BoundsExpandedEventArgs e) { }

    private void OnCoverageUpdated(object? sender, CoverageUpdatedEventArgs e)
    {
        // This fires on the 100 Hz control-loop thread (FlushCoverageUpdate). Keep it
        // CHEAP — only flag a full reload. The diff + broadcast happen on the broadcaster
        // thread (RunAsync). The old code ran the O(whole-grid) GetCoverageBitmapCells scan
        // HERE, which stalled real-time control (tool/section) in ~500 ms bursts and made
        // coverage step on the web. Steady-state new cells are drained in RunAsync via the
        // server-dedicated incremental stream.
        if (e.IsFullReload) _coverageReload = true;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100)); // 10 Hz
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            try
            {
                await TickAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch
            {
                // Tolerate transient read races: ApplicationState collections are
                // mutated on the UI thread; an occasional dropped frame is fine.
            }
        }
    }

    /// <summary>
    /// One tick of the 10 Hz broadcast, for a caller that runs the ticks itself: the deadman
    /// sweep (with the loop running it has a timer of its own), every frame whose fingerprint moved, the Tick, coverage, the edge and the Status
    /// at about 2 Hz. With no client connected it runs to the end on the calling thread (a full
    /// coverage snapshot is built on a task of its own, as always). Only with the loop off
    /// (<see cref="Start"/> with <c>loop</c> false): two ticks at once would race over the
    /// fingerprints and the coverage stream, so with the loop running it throws
    /// <see cref="InvalidOperationException"/>.
    /// </summary>
    public Task BroadcastOnceAsync(CancellationToken ct = default)
    {
        if (_loop != null)
            throw new InvalidOperationException("BroadcastOnceAsync runs the ticks only while the 10 Hz loop is off (Start(loop: false)); the loop is running");
        return TickAsync(ct);
    }

    /// <summary>One tick of the broadcast (the loop's, or <see cref="BroadcastOnceAsync"/>'s).</summary>
    private async Task TickAsync(CancellationToken ct)
    {
        // Deadman: with the loop running it has its own timer (DeadmanAsync); a caller
        // that runs the ticks itself gets the sweep here.
        if (_deadman == null) _authority.SweepStale();

        var fp = _projector.SceneFingerprint();
        if (fp != _lastFingerprint)
        {
            _lastFingerprint = fp;
            _currentScene = _projector.BuildScene(++_sceneVersion);
            await _ws.BroadcastAsync(WireCodec.EncodeScene(_currentScene), ct).ConfigureAwait(false);
        }

        // Config read-frame: re-send only when an editable value changes (or a
        // refused value asks for it, ResendConfig).
        var cfp = _projector.ConfigFingerprint();
        if (cfp != Volatile.Read(ref _lastConfigFp))
        {
            Volatile.Write(ref _lastConfigFp, cfp);
            await _ws.BroadcastAsync(WireCodec.EncodeConfig(_projector.BuildConfig()), ct).ConfigureAwait(false);
        }

        // Profiles read-frame (picker hub): list / active pair / preview changes.
        var pfp = _projector.ProfilesFingerprint();
        if (pfp != _lastProfilesFp)
        {
            _lastProfilesFp = pfp;
            await _ws.BroadcastAsync(WireCodec.EncodeProfiles(_projector.BuildProfiles()), ct).ConfigureAwait(false);
        }

        // NTRIP profiles read-frame (Network IO): add / edit / delete / default.
        var nfp = _projector.NtripProfilesFingerprint();
        if (nfp != _lastNtripFp)
        {
            _lastNtripFp = nfp;
            await _ws.BroadcastAsync(WireCodec.EncodeNtripProfiles(_projector.BuildNtripProfiles()), ct).ConfigureAwait(false);
        }

        // NTRIP mount points (profile editor): a request started or finished.
        var mfp = _projector.NtripMountpointsFingerprint();
        if (mfp != _lastMountpointsFp)
        {
            _lastMountpointsFp = mfp;
            await _ws.BroadcastAsync(WireCodec.EncodeNtripMountpoints(_projector.BuildNtripMountpoints()), ct).ConfigureAwait(false);
        }

        // Web cards' bookmarks: add / edit / delete.
        var wfp = _projector.WebCardsFingerprint();
        if (wfp != _lastWebCardsFp)
        {
            _lastWebCardsFp = wfp;
            await _ws.BroadcastAsync(WireCodec.EncodeWebCards(_projector.BuildWebCards()), ct).ConfigureAwait(false);
        }

        // Field Operations read-frame: field/job add / delete / open.
        var fofp = _projector.FieldOpsFingerprint();
        if (fofp != _lastFieldOpsFp)
        {
            _lastFieldOpsFp = fofp;
            await _ws.BroadcastAsync(WireCodec.EncodeFieldOps(_projector.BuildFieldOps()), ct).ConfigureAwait(false);
        }

        // AgShare read-frame: settings change or a cloud action result.
        var afp = _projector.AgShareFingerprint();
        if (afp != _lastAgShareFp)
        {
            _lastAgShareFp = afp;
            await _ws.BroadcastAsync(WireCodec.EncodeAgShare(_projector.BuildAgShare()), ct).ConfigureAwait(false);
        }

        // App Info read-frame: language / hotkeys / logs / bug-report status.
        var aifp = _projector.AppInfoFingerprint();
        if (aifp != _lastAppInfoFp)
        {
            _lastAppInfoFp = aifp;
            await _ws.BroadcastAsync(WireCodec.EncodeAppInfo(_projector.BuildAppInfo()), ct).ConfigureAwait(false);
        }

        // Field Tools read-frame: import-track field list (field add/delete/open).
        var ftfp = _projector.FieldToolsFingerprint();
        if (ftfp != _lastFieldToolsFp)
        {
            _lastFieldToolsFp = ftfp;
            await _ws.BroadcastAsync(WireCodec.EncodeFieldTools(_projector.BuildFieldTools()), ct).ConfigureAwait(false);
        }

        // Recorded Path read-frame (host-driven): rec-file list + record/play state.
        if (RecordedPathProvider?.Invoke() is { } rpDto)
        {
            var rpfp = RecPathFingerprint(rpDto);
            if (rpfp != _lastRecPathFp)
            {
                _lastRecPathFp = rpfp;
                await _ws.BroadcastAsync(WireCodec.EncodeRecordedPath(rpDto), ct).ConfigureAwait(false);
            }
        }

        // Boundary read-frame (host-driven): menu list + drive-around recording.
        if (BoundaryProvider?.Invoke() is { } bDto)
        {
            var bfp = BoundaryFingerprint(bDto);
            if (bfp != _lastBoundaryFp)
            {
                _lastBoundaryFp = bfp;
                await _ws.BroadcastAsync(WireCodec.EncodeBoundary(bDto), ct).ConfigureAwait(false);
            }
        }

        // Pending confirm/error prompt (host-driven, #109). Records compare by value.
        var prompt = PromptProvider?.Invoke() ?? PromptDto.None;
        if (prompt != _lastPrompt)
        {
            _lastPrompt = prompt;
            await _ws.BroadcastAsync(WireCodec.EncodePrompt(prompt), ct).ConfigureAwait(false);
        }

        // Virtual terminal (VT card): pictures before the screens that use them, in order.
        if (VtFramesProvider?.Invoke() is { Count: > 0 } vtFrames)
            foreach (var frame in vtFrames)
                await _ws.BroadcastAsync(frame, ct).ConfigureAwait(false);

        await _ws.BroadcastAsync(WireCodec.EncodeTick(_projector.BuildTick(_sceneVersion)), ct)
            .ConfigureAwait(false);

        // Coverage — diff + broadcast on THIS (broadcaster) thread, NEVER the 100 Hz
        // control loop. Steady state drains the server-dedicated incremental stream
        // (O(new cells)). This is the 10 Hz coverage cadence. Three cases (issue #34):
        //
        //  • Cold start / field reload / cell-size change → a full snapshot is needed
        //    (the client has nothing usable). Snapshot now enumerates ONLY painted cells
        //    (CoverageProjector.Snapshot → GetPaintedDisplayCells, O(worked area) — it no
        //    longer walks the whole field), and it's built + broadcast on a BACKGROUND
        //    task so the scan can't stall the 10 Hz pose/tick feed (which was the freeze:
        //    the map stopped, then jumped when it resumed). Per-client send gates
        //    (WebSocketHub) make the concurrent broadcast safe. Deltas are suspended while
        //    that snapshot is in flight; we do NOT DiscardIncremental after it, so cells
        //    laid mid-snapshot ride the resumed delta stream (harmless idempotent repaint,
        //    client BlendMode.Src, newer alpha wins) rather than being dropped.
        //
        //  • Bounds EXPANSION at the same cell size → the added ground is empty, so the
        //    host resends NOTHING. It announces the new grid (reset:false) and the client
        //    re-anchors the coverage it already has; incremental deltas just continue.
        //
        //  • Otherwise → an incremental delta of newly-painted cells.
        try
        {
            if (_coverageProjector.BuildInit() is { } cvInit)
            {
                bool coldOrReload = !_coverageInitSent || _coverageReload;
                bool cellSizeChanged = _coverageInitSent && cvInit.CellSize != _lastCellSize;
                bool gridGrew = _coverageInitSent && !cellSizeChanged &&
                    (cvInit.OriginE != _lastOriginE || cvInit.OriginN != _lastOriginN ||
                     cvInit.Width != _lastWidth || cvInit.Height != _lastHeight);

                if ((coldOrReload || cellSizeChanged) && !_snapshotInFlight)
                {
                    // Cold start / field reload / cell-size change: the client has nothing
                    // usable, so send a fresh init + full snapshot (built off-loop). Snapshot
                    // now enumerates only painted cells (O(worked area)), not the whole field.
                    _coverageReload = false;
                    _coverageInitSent = true;
                    _lastCellSize = cvInit.CellSize;
                    RecordGrid(cvInit);
                    _snapshotInFlight = true;
                    _coverageProjector.ResetSent();
                    _snapshotTask = Task.Run(async () =>
                    {
                        try
                        {
                            await _ws.BroadcastAsync(WireCodec.EncodeCoverageInit(cvInit, reset: true), ct).ConfigureAwait(false);
                            if (_coverageProjector.Snapshot() is { } full)
                                await _ws.BroadcastAsync(WireCodec.EncodeCoverageRuns(full), ct).ConfigureAwait(false);
                        }
                        catch { /* tolerate transient coverage-layer races / cancellation */ }
                        finally { _snapshotInFlight = false; }
                    }, ct);
                }
                else if (gridGrew && !_snapshotInFlight)
                {
                    // Bounds EXPANSION at the same cell size: the added ground is empty, so
                    // nothing is rescanned or resent. Announce the new grid; the client
                    // re-anchors the coverage it already has. Incremental deltas (already in
                    // new-grid coords) continue immediately.
                    RecordGrid(cvInit);
                    await _ws.BroadcastAsync(WireCodec.EncodeCoverageInit(cvInit, reset: false), ct).ConfigureAwait(false);
                    if (_coverageProjector.IncrementalDelta() is { } grow)
                        await _ws.BroadcastAsync(WireCodec.EncodeCoverageCells(grow), ct).ConfigureAwait(false);
                }
                else if (!_snapshotInFlight && _coverageProjector.IncrementalDelta() is { } delta)
                {
                    await _ws.BroadcastAsync(WireCodec.EncodeCoverageCells(delta), ct).ConfigureAwait(false);
                }
            }
            else if (_coverageInitSent && !_snapshotInFlight)
            {
                // The grid is gone (field closed → ClearFieldBounds). Nothing above runs
                // without a grid, so say so explicitly or the clients keep drawing the
                // closed field's coverage and perimeter until the next field's init.
                _coverageInitSent = false;
                _coverageReload = false;
                _lastCellSize = 0;
                _coverageProjector.ResetSent();
                await _ws.BroadcastAsync(WireCodec.EncodeCoverageClear(), ct).ConfigureAwait(false);
            }
        }
        catch { /* tolerate transient coverage-layer races */ }

        // Crisp worked-area edge: the vector perimeter (bounded by perimeter length,
        // not area). ~2 Hz — it shifts slowly as passes are laid, and the client just
        // replaces its set. Only once a field/coverage grid exists.
        if (++_perimTick >= 5)
        {
            _perimTick = 0;
            if (_coverageInitSent)
                await _ws.BroadcastAsync(WireCodec.EncodeCoverageEdge(_coverage.GetCoveragePerimeter()), ct)
                    .ConfigureAwait(false);

            // The direction markers made since the last look (one every 60 m of a painted strip), or
            // all of them when they are others than the screens have.
            var marks = _coverage.GetDirectionMarks(_marksSent, out int generation);
            if (generation != _marksGeneration)
            {
                marks = _coverage.GetDirectionMarks(0, out generation);
                _marksGeneration = generation;
                _marksSent = 0;
                await _ws.BroadcastAsync(WireCodec.EncodeDirectionMarks(0, marks), ct).ConfigureAwait(false);
            }
            else if (marks.Length > 0)
                await _ws.BroadcastAsync(WireCodec.EncodeDirectionMarks(_marksSent, marks), ct).ConfigureAwait(false);
            _marksSent += marks.Length;
        }

        // Status bar changes slowly (fix/age/modules) — send at ~2 Hz, not
        // every 10 Hz tick. Speed (which updates fast) rides the Tick.
        // The ISOBUS implement's reported sections sit beside the section buttons,
        // so a change there goes out with this tick (#312).
        var isobus = _projector.IsobusProvider?.Invoke();
        if (++_statusTick >= 5 || !Equals(isobus, _lastIsobus))
        {
            _statusTick = 0;
            _lastIsobus = isobus;
            await _ws.BroadcastAsync(WireCodec.EncodeStatus(_projector.BuildStatus()), ct)
                .ConfigureAwait(false);
        }

        // Steer Wizard (host-driven): while the remote wizard is open, project
        // the live VM state every tick so calibration phases/angles stay live.
        if (WizardToSend(WizardProvider?.Invoke(), ref _wizardClosedSent) is { } wiz)
            await _ws.BroadcastAsync(WireCodec.EncodeWizard(wiz), ct).ConfigureAwait(false);
    }

    private bool _wizardClosedSent;

    /// <summary>
    /// The Wizard frame to broadcast this tick: the live wizard on every tick; the wizard the host
    /// closed (the screen in control went) once, not on every tick: a screen that connects again
    /// later gets it in its seed (<see cref="BuildSeed"/>).
    /// </summary>
    internal static WizardDto? WizardToSend(WizardDto? wizard, ref bool closedSent)
    {
        var send = wizard is { Closed: true } && closedSent ? null : wizard;
        closedSent = wizard?.Closed == true;
        return send;
    }

    // Remember the coverage grid we last announced, so the next tick can tell a bounds-expansion
    // (same cell size → re-anchor) from a cell-size change (→ fresh snapshot).
    private void RecordGrid(CoverageInitDto init)
    {
        _lastOriginE = init.OriginE;
        _lastOriginN = init.OriginN;
        _lastWidth = init.Width;
        _lastHeight = init.Height;
    }

    private static readonly RecordedPathDto EmptyRecordedPath =
        new(Array.Empty<string>(), false, false, false, "", "Start", "", Array.Empty<double>());

    private static long RecPathFingerprint(RecordedPathDto r)
    {
        long h = 17;
        foreach (var f in r.RecFiles) h = h * 31 + (f?.GetHashCode() ?? 0);
        h = h * 31 + (r.IsRecording ? 1 : 0);
        h = h * 31 + (r.IsPlaying ? 1 : 0);
        h = h * 31 + (r.HasUnsaved ? 1 : 0);
        h = h * 31 + (r.RecordedPathInfo?.GetHashCode() ?? 0);
        h = h * 31 + (r.ResumeModeLabel?.GetHashCode() ?? 0);
        h = h * 31 + (r.RecordedPathName?.GetHashCode() ?? 0);
        h = h * 31 + r.RecordingPoints.Count; // grows as the path is driven → re-send
        return h;
    }

    private static readonly BoundaryDto EmptyBoundary =
        new(Array.Empty<BoundaryItemDto>(), -1, false, false, false, 0, 0, 0, false, false, false, Array.Empty<double>());

    private static long BoundaryFingerprint(BoundaryDto b)
    {
        long h = 17;
        foreach (var it in b.Items)
        {
            h = h * 31 + it.Index;
            h = h * 31 + (it.BoundaryType?.GetHashCode() ?? 0);
            h = h * 31 + it.AreaHa.GetHashCode();
            h = h * 31 + (it.DriveThru ? 1 : 0);
            h = h * 31 + (it.Hard ? 1 : 0);
        }
        h = h * 31 + b.SelectedIndex;
        h = h * 31 + (b.PlayerVisible ? 1 : 0);
        h = h * 31 + (b.IsRecording ? 1 : 0) + (b.IsPaused ? 2 : 0);
        h = h * 31 + b.PointCount;
        h = h * 31 + b.AreaHa.GetHashCode();
        h = h * 31 + b.OffsetCm.GetHashCode();
        h = h * 31 + (b.DrawRightSide ? 1 : 0) + (b.DrawAtPivot ? 2 : 0) + (b.SectionControlOn ? 4 : 0) + (b.RecordingObstacle ? 8 : 0);
        h = h * 31 + b.RecordingPoints.Count;
        return h;
    }

    public async ValueTask DisposeAsync()
    {
        // Idempotent: RemoteServerHost.StopAsync disposes us explicitly, then the
        // web host's DI container disposes us again when _app.DisposeAsync() tears
        // down its singletons. Without this guard the second call hit Cancel() on an
        // already-disposed CTS (ObjectDisposedException). Affects the windowed path
        // too — there it was swallowed by a fire-and-forget StopAsync.
        if (_disposed) return;
        _disposed = true;
        _coverage.CoverageUpdated -= OnCoverageUpdated;
        _coverage.BoundsExpanded -= OnBoundsExpanded;
        _cts.Cancel();
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch { /* ignore */ }
        }
        if (_deadman is not null)
        {
            try { await _deadman.ConfigureAwait(false); } catch { /* ignore */ }
        }
        if (_snapshotTask is not null)
        {
            try { await _snapshotTask.ConfigureAwait(false); } catch { /* ignore */ }
        }
        _projector.Dispose(); // its folder watchers
        _cts.Dispose();
    }
}
