// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// Projects the live ApplicationState (the pipeline's single source of truth)
// into the wire contract. This is the litmus test in action: the data the map
// needs is filled from the pipeline/state, never from view-state.

using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using System.Reflection;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.RemoteServer;

public sealed class SceneProjector : System.IDisposable
{
    private readonly ApplicationState _state;
    private readonly ISectionControlService _sections;
    private readonly IToolPositionService _tool;
    private readonly ConfigurationStore _config;

    private SimulatorConfig.PreviewSetting CalibrationStatus()
    {
        if (_config.Simulator.Preview is { } test) return test;
        var saved = _config.Tool.SimulatorCalibration;
        if (saved == null) return new(0, 0, "Not calibrated");
        return saved.Matches(_config)
            ? new(saved.Seconds, 0, saved.LeftDriftSeconds > 0
                ? $"Calibrated · Right {saved.RightDriftSeconds:F2} s · Left {saved.LeftDriftSeconds:F2} s"
                : "Single side · recalibrate for both")
            : new(0, 0, "Recalibration recommended");
    }
    private readonly ICoverageMapService _coverage;
    private readonly IJobService _jobs;
    private readonly IConfigurationService _configService;
    private readonly IAutoSteerService _autoSteer;
    private readonly ISmartWasCalibrationService _smartWas;
    private readonly IUdpCommunicationService _udp;
    private readonly INtripProfileService _ntripProfiles;
    private readonly INtripClientService? _ntrip;
    private readonly IFieldService _fields;
    private readonly ISettingsService _settings;
    private readonly IVehicleProfileService _vehicleProfiles;
    private readonly IPersistentStateService _persist;
    // Dev diagnostics overlay gate — read once from the .show_dev_overlay marker file.
    private readonly bool _devOverlay = DevOverlayMarker.IsEnabled();

    /// <summary>Host-supplied projector for the Field Builder Headland-tab segment list.
    /// The segments live on the VM (MainViewModel.HeadlandSegments) — there is no
    /// ApplicationState SoT for them — so the Desktop host sets this to read the live VM
    /// each broadcast tick (same VM-coupled provider pattern as Boundary/RecordedPath).
    /// Read off the broadcaster thread; tolerates transient races like the others.</summary>
    public System.Func<IReadOnlyList<HeadlandSegInfoDto>>? HeadlandSegsProvider { get; set; }

    /// <summary>The headland builder has an edit to undo (#978): the VM's, supplied by the host.</summary>
    public System.Func<bool>? HeadlandCanUndoProvider { get; set; }
    // Heading chart (AgOpenGPS FormGraphHeading): GPS fix-to-fix and IMU-corrected
    // heading, degrees (IMU NaN when there's none). Host-supplied (#111).
    public System.Func<(double Gps, double Imu)>? HeadingChartProvider { get; set; }
    // GPS source (#157): the incoming sentence ("PANDA"/"PAOGI"/"SIM", "" before any fix)
    // and whether Dual GPS is on without a dual-antenna heading. Host-supplied.
    public System.Func<AgOpenWeb.Services.DraftCompensation.PassiveDiagnostics>? PassiveDiagnosticsProvider { get; set; }
    public System.Func<bool>? ImplementPositionProvider { get; set; }
    public System.Func<(string Sentence, bool DualHeadingMissing)>? GpsSourceProvider { get; set; }
    // ISOBUS task controller heartbeat (#312). Host-supplied; null while none is heard.
    public System.Func<IsobusDto?>? IsobusProvider { get; set; }
    // Field data card (#321). Host-supplied; null with no field open.
    public System.Func<FieldDataDto?>? FieldDataProvider { get; set; }
    // System Data card (Network IO → GPS): attitude, heading sources, sentence rate and the
    // latest raw sentences. Host-supplied; null before any GPS data.
    public System.Func<SystemDataDto?>? SystemDataProvider { get; set; }
    // How each stream from the modules arrives (System Data card, the status bar's rate).
    public System.Func<IReadOnlyList<DataStreamDto>?>? DataQualityProvider { get; set; }
    // The control loop's delivered rate, the rate it asks for and its worst gap in the last
    // second (Hz, Hz, ms) — the dev overlay's TICK readout and the bug report dump. 0 = not
    // measured. Host-supplied; null when there is no timed loop (tests, a manual one).
    public System.Func<(double Hz, double TargetHz, double WorstMs, bool Stalled)>? ControlLoopProvider { get; set; }

    /// <summary>Host-supplied projector for the generated tram lines (ITramLineService's
    /// ParallelTramLines — pipeline state, but the service isn't injected here). Set by the
    /// Desktop host; read off the broadcaster thread like the other providers.</summary>
    public System.Func<IReadOnlyList<IReadOnlyList<Vec2Dto>>>? TramLinesProvider { get; set; }

    public SceneProjector(ApplicationState state, ISectionControlService sections,
        IToolPositionService tool, ConfigurationStore config,
        ICoverageMapService coverage, IJobService jobs, IConfigurationService configService,
        IAutoSteerService autoSteer, ISmartWasCalibrationService smartWas,
        IUdpCommunicationService udp, INtripProfileService ntripProfiles,
        IFieldService fields, ISettingsService settings, IVehicleProfileService vehicleProfiles,
        IPersistentStateService persist, INtripClientService? ntrip = null)
    {
        _ntrip = ntrip;
        _fields = fields;
        _settings = settings;
        _vehicleProfiles = vehicleProfiles;
        _persist = persist;
        _state = state;
        _sections = sections;
        _tool = tool;
        _config = config;
        _coverage = coverage;
        _jobs = jobs;
        _configService = configService;
        _autoSteer = autoSteer;
        _smartWas = smartWas;
        _udp = udp;
        _ntripProfiles = ntripProfiles;
    }

    // What the lists read from disk last changed (#604). The fingerprints below run every
    // broadcast tick and compare these numbers; the Build* methods read the disk, and only
    // run when a number moved (a user action, a panel opening, a folder copied in).
    private readonly ListsWatch _lists = new();
    internal ListsWatch Lists => _lists;

    private void WatchLists() => _lists.Watch(_settings.Settings.FieldsDirectory,
        _vehicleProfiles.VehiclesDirectory, _configService.ToolsDirectory);

    /// <summary>A command accepted from a browser. <c>lists.refresh</c> comes from a panel
    /// that shows a list as it opens.</summary>
    public void OnCommand(string id)
    {
        if (id == "lists.refresh") _lists.Refresh();
        else _lists.NoteCommand();
    }

    public void Dispose() => _lists.Dispose();

    public SceneDto BuildScene(long version)
    {
        var f = _state.Field;

        // The live boundary the UI draws lives on ActiveField.Boundary (a single
        // Boundary with an outer ring + optional inner holes) — NOT the (unused)
        // Field.Boundaries collection.
        var boundaries = new List<IReadOnlyList<Vec2Dto>>();
        var boundaryInner = new List<bool>();
        var bnd = f.ActiveField?.Boundary;
        if (bnd is not null)
        {
            if (AddRing(boundaries, bnd.OuterBoundary)) boundaryInner.Add(false);
            if (bnd.InnerBoundaries != null)
                foreach (var inner in bnd.InnerBoundaries.ToArray())
                    if (AddRing(boundaries, inner)) boundaryInner.Add(true);
        }

        // Map render list: ONLY the active track, mirroring native SkiaMapControl
        // (DrawTrackSk draws s.ActiveTrack alone — there is no all-saved-tracks pass).
        // The full list for the Tracks manager rides TrackList (below), not this.
        var tracks = f.Tracks.ToArray()
            .Where(t => t.IsActive && t.Points.Count >= 2)
            .Select((t, i) => new TrackDto(
                i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                t.Name,
                (int)t.Type,
                t.Points.Select(p => new Vec2Dto(p.Easting, p.Northing)).ToList()))
            .ToList();

        // Headland (the green inner line) — the live one the app draws lives on
        // State.Field.HeadlandLine, set in lockstep with the VM's _currentHeadlandLine
        // (NOT Boundary.HeadlandPolygon, which is only seeded on file load).
        IReadOnlyList<Vec2Dto>? headland = null;
        var hl = f.HeadlandLine;
        if (hl != null && hl.Count >= 3)
            headland = hl.Select(p => new Vec2Dto(p.Easting, p.Northing)).ToList();

        // The followed offset line (DisplayLine) — the line the tractor is
        // steering to, parallel to the active reference track and shifted by the
        // current pass. Snapshot the list (it's mutated on the UI thread).
        IReadOnlyList<Vec2Dto>? guidanceLine = null;
        var dl = _state.Guidance.DisplayLine?.ToArray();
        if (dl is { Length: >= 2 })
            guidanceLine = dl.Select(p => new Vec2Dto(p.Easting, p.Northing)).ToList();

        // Tool/section layout — static spans (PositionLeft/Right, offsets from the
        // tool centerline). The pose is per-Tick; the client transforms these by it.
        int nSec = Math.Clamp(_sections.NumSections, 0, ToolConfig.MaxSections);
        var states = _sections.SectionStates;
        var toolSections = new List<SectionSpanDto>(nSec);
        for (int i = 0; i < nSec && i < states.Count; i++)
            toolSections.Add(new SectionSpanDto(states[i].PositionLeft, states[i].PositionRight));

        // Planned U-turn path through the headland (when a turn is active). While a recorded path
        // plays, no U-turn is planned or driven, and this is the way from the tractor to the path
        // until the route starts (the Dubins approach the VM puts in State.RecordedPath; AgOpenGPS
        // CRecordedPath.DrawDubins, the same green), never a turn left from before Play.
        IReadOnlyList<Vec2Dto>? uTurnPath = null;
        var tp = _state.RecordedPath.IsDrivingRecordedPath
            ? RecordedPathApproach()?.ToArray() : _state.YouTurn.TurnPath?.ToArray();
        if (tp is { Length: >= 2 })
            uTurnPath = tp.Select(p => new Vec2Dto(p.Easting, p.Northing)).ToList();

        // The next pass the tractor will pick up after the turn (cyan while the turn
        // is planned; once the turn is driven the highlighted line is on it too).
        // State.YouTurn.NextTrack is the upcoming Track.
        IReadOnlyList<Vec2Dto>? nextTrack = null;
        var nt = _state.YouTurn.NextTrack?.Points?.ToArray();
        if (nt is { Length: >= 2 })
            nextTrack = nt.Select(p => new Vec2Dto(p.Easting, p.Northing)).ToList();

        // Field flags (markers). Field-local position + display colour hex.
        var flags = (f.Flags ?? System.Array.Empty<Models.State.FlagMarker>())
            .Select(fl => new FlagDto(fl.Easting, fl.Northing, fl.ColorHex, fl.Name)).ToList();

        // Background imagery: just the world rectangle + a per-image version
        // (the PNG itself is fetched over HTTP at /backpic.png?v=version).
        ImageryDto? imagery = null;
        var im = f.Imagery;
        if (im is not null)
            imagery = new ImageryDto(im.MinE, im.MinN, im.MaxE, im.MaxN, ImageVersion(im.Path));

        // Tracks-manager list: ALL tracks (incl. hidden), index = position in the field
        // track list so the client can address one for select/visibility/management.
        var trackList = f.Tracks.ToArray()
            .Select((t, i) => new TrackInfoDto(i, t.Name, TrackTypeLabel(t), t.IsActive, t.IsVisible))
            .ToList();

        // Field Builder Headland-tab list — VM-held, supplied by the host provider.
        var headlandSegs = HeadlandSegsProvider?.Invoke()
            ?? (IReadOnlyList<HeadlandSegInfoDto>)System.Array.Empty<HeadlandSegInfoDto>();

        // Field Builder Tram-tab systems — straight from ConfigStore (the SoT).
        var tramSystems = new List<TramSystemDto>();
        var sysList = _config.Tram.Systems.ToArray();
        for (int i = 0; i < sysList.Length; i++)
        {
            var s = sysList[i];
            bool isBnd = s.ReferenceBoundaryIndex >= 0;
            tramSystems.Add(new TramSystemDto(
                i, s.Name, s.ReferenceTrackName ?? "(Boundary)", s.TramWidth, (int)s.Mode,
                s.Offset, (int)s.Direction, s.PassCount, s.IsEnabled, isBnd));
        }
        var tramLines = TramLinesProvider?.Invoke()
            ?? (IReadOnlyList<IReadOnlyList<Vec2Dto>>)System.Array.Empty<IReadOnlyList<Vec2Dto>>();

        // Recorded paths (Tracks manager "Rec paths") and contour strips — visible saved
        // tracks of those kinds, drawn as their own layer (#110).
        List<IReadOnlyList<Vec2Dto>> Lines(Models.Track.TrackType type) => f.Tracks.ToArray()
            .Where(t => t.Type == type && t.IsVisible && t.Points.Count >= 2)
            .Select(t => (IReadOnlyList<Vec2Dto>)t.Points.Select(p => new Vec2Dto(p.Easting, p.Northing)).ToList())
            .ToList();
        var recordedPaths = _state.FieldTools.ShowRecordedPaths
            ? Lines(Models.Track.TrackType.RecordedPath) : new List<IReadOnlyList<Vec2Dto>>();
        // The recorded path in use (picked in the Playback list, reversed, just recorded, being
        // played) is drawn whatever "Rec paths" shows, as AgOpenGPS DrawRecordedLine draws recList:
        // it is the line AutoSteer follows when it plays.
        var routePts = _state.RecordedPath.RecordedPoints?.ToArray();
        if (routePts is { Length: >= 2 })
            recordedPaths.Add(routePts.Select(p => new Vec2Dto(p.Easting, p.Northing)).ToList());
        var contourStrips = Lines(Models.Track.TrackType.Contour);
        var cref = _state.Operation.IsContourOn ? _state.Operation.ContourRef : null;
        IReadOnlyList<Vec2Dto>? contourRef = cref?.Select(p => new Vec2Dto(p.Easting, p.Northing)).ToList();

        // A curve's extra guidelines: the passes either side, built on the host from the
        // reference like the pass itself, so they keep its shape at corners (#450).
        var guideLines = (_state.Guidance.GuideLines ?? System.Array.Empty<IReadOnlyList<AgOpenWeb.Models.Base.Vec3>>())
            .Select(l => (IReadOnlyList<Vec2Dto>)l.Select(p => new Vec2Dto(p.Easting, p.Northing)).ToList())
            .ToList();

        return new SceneDto(
            version,
            f.OriginLatitude,
            f.OriginLongitude,
            f.FieldName,
            f.ActiveField != null,
            boundaries,
            boundaryInner,
            tracks,
            headland,
            guidanceLine,
            toolSections,
            uTurnPath,
            nextTrack,
            flags,
            imagery,
            trackList,
            headlandSegs,
            tramSystems,
            tramLines,
            recordedPaths,
            contourStrips,
            contourRef,
            _state.Operation.IsContourOn && _state.Operation.IsContourLocked,
            guideLines,
            _state.Guidance.ToolPass?.Select(p => new Vec2Dto(p.Easting, p.Northing)).ToList(),
            HeadlandCanUndoProvider?.Invoke() ?? false);
    }

    /// <summary>The way to the recorded path while it is driven, else null (the VM's list:
    /// copy it before reading the points).</summary>
    private List<AgOpenWeb.Models.Base.Vec3>? RecordedPathApproach()
    {
        var rp = _state.RecordedPath;
        return rp.IsDrivingRecordedPath && rp.IsFollowingDubinsToPath ? rp.DubinsApproachPath : null;
    }

    // Tracks-manager display label — mirrors native TracksDialog (Contour → Path →
    // Curve → Line, derived from Type + point count, not the raw enum int).
    private static string TrackTypeLabel(AgOpenWeb.Models.Track.Track t) =>
        t.IsContour ? "Contour"
        : t.IsRecordedPath ? "Path"
        : t.IsPivot ? "Pivot"
        : t.IsCurve ? "Curve"
        : "Line";

    // Deterministic per-path version (string.GetHashCode is process-randomized).
    private static long ImageVersion(string path)
    {
        long h = 17;
        foreach (char c in path) h = h * 31 + c;
        // Fold in the file's last-write time so a re-captured background at the same path
        // (e.g. redrawing the boundary-on-map) changes the version and the client reloads.
        try { h = h * 31 + System.IO.File.GetLastWriteTimeUtc(path).Ticks; } catch { }
        return h;
    }

    private static bool AddRing(List<IReadOnlyList<Vec2Dto>> rings, BoundaryPolygon? poly)
    {
        if (poly is { Points.Count: >= 3 })
        {
            rings.Add(poly.Points.Select(p => new Vec2Dto(p.Easting, p.Northing)).ToList());
            return true;
        }
        return false;
    }

    public TickDto BuildTick(long sceneVersion)
    {
        var v = _state.Vehicle;
        // Section on/off comes from SectionControlService (the authoritative source
        // coverage paints from). IsOn = the section is on/laying product.
        // Per-section display state = the canonical 6-state ColorCode (same source
        // as the native section bar / map renderer): 0 off(red) 1 manual-on(yellow)
        // 2 auto-on(green) 3 turning-off(cyan) 4 turning-on(orange) 5 auto-off(gray).
        var secStates = _sections.SectionStates;
        int n = Math.Clamp(_sections.NumSections, 0, ToolConfig.MaxSections);
        var sections = new byte[n];
        for (int i = 0; i < n && i < secStates.Count; i++)
            sections[i] = (byte)secStates[i].ColorCode;

        var g = _state.Guidance;
        var hchart = HeadingChartProvider?.Invoke() ?? (double.NaN, double.NaN);

        return new TickDto(
            sceneVersion,
            // VehicleState.Heading is DEGREES (0 = north, clockwise); the wire
            // carries RADIANS so the client can ctx.rotate / sin / cos directly
            // (matching the native map control's headingRadians convention).
            // Without this the marker spun ~57× per revolution during turns.
            // Dead-reckoned-to-now pose (RenderEasting…, radians) so the client's
            // dead-reckoning continues smoothly instead of snapping back to the lagging
            // GPS-anchored pose each tick. Falls back to the raw pose before the first
            // render-pull (no GPS yet).
            v.RenderPoseValid
                ? new PoseDto(v.RenderEasting, v.RenderNorthing, v.RenderHeadingRad, v.RenderSpeed)
                : new PoseDto(v.Easting, v.Northing, v.Heading * System.Math.PI / 180.0, v.Speed),
            v.FixQuality,
            sections,
            g.CrossTrackError,
            // Lightbar gate — mirror the native exactly (MainWindow feeds the
            // LightBarPanel with hasGuidance = HasActiveTrack || contour || rec-path,
            // NOT autosteer-engaged). IsGuidanceActive is dead (never set true).
            _state.Field.ActiveTrack != null
                || g.IsContourMode
                || _state.RecordedPath.IsDrivingRecordedPath,
            g.CurrentLineLabel,
            _state.Field.ActiveTrack?.Name,
            // Dead-reckoned (render-pull) tool — smooth, matches the native map. The
            // control-loop ToolPositionService snapshot steps at the GPS rate.
            v.RenderToolEasting,
            v.RenderToolNorthing,
            v.RenderToolHeading,
            v.RenderToolReady,
            // Operational state (right-nav toolbar). Engaged + contour + U-turn
            // direction/distance come from state; the three mode flags from the
            // VM mirror (ApplicationState.Operation).
            _state.Operation.IsAutoSteerEngaged,
            _state.Operation.IsAutoSteerAvailable,
            _state.Operation.IsContourOn,
            _state.Operation.IsSectionAutoMaster,
            _state.Operation.IsSectionManualAll,
            _state.Operation.IsYouTurnEnabled,
            // The arrow's side: the operator's pick waiting for the next plan (#693: shown with
            // no turn planned too), else the planned turn's.
            _state.YouTurn.NextUTurnDirectionLeftOverride ?? _state.YouTurn.IsTurnLeft,
            _state.YouTurn.DistanceToTrigger,
            _state.Field.ActiveTrack?.IsClosed == true,
            _state.Vehicle.Roll,
            // Bottom-nav field-tools (Phase 8). Toggle states from the FieldTools
            // mirror; tram mode straight from config (no VM mirror needed).
            _state.FieldTools.IsHeadlandOn,
            _config.Tool.IsHeadlandSectionControl, // single source (read live from config)
            _state.FieldTools.IsAutoTrackEnabled,
            _state.FieldTools.UTurnSkipRows,
            _state.FieldTools.UTurnSkipMode, // 0 normal / 1 alternative / 2 ignore worked (#111)
            (int)_config.Tram.DisplayMode,
            // Headland-distance HUD (-1 = no headland / not driving → hidden client-side).
            _state.Field.HeadlandProximityDistance ?? -1.0,
            _state.Field.HeadlandProximityWarning,
            // Steer-bar error: the wheels' angle − the commanded guidance steer angle. While the
            // simulator drives and holds the steering, the wheels following AutoSteer are the
            // simulator's (AgOpenGPS's CSim writes its angle as the actual one): the module is sent
            // status 0 and its WAS reads a wheel nobody steers. The bench test keeps the WAS.
            (_state.Simulator.IsEnabled && !_state.Simulator.SteersModule
                ? _state.Simulator.SteerAngle
                : _autoSteer.LastSteerData.ActualSteerAngle) - _state.Guidance.SteerAngle,
            // Diagnostic-chart scalars (mirrors IChartDataService's series sources).
            _state.Guidance.SteerAngle,                  // ChartSetSteer (commanded)
            _autoSteer.LastSteerData.ActualSteerAngle,   // ChartActualSteer (WAS)
            _autoSteer.LastSteerData.PwmDisplay,         // ChartPwm
            hchart.Imu,                                  // ChartImuHeading (IMU + offset, #111)
            // Hitch pivot (implement hitch line: hitch → tool) — render-pull dead-reckoned.
            v.RenderHitchEasting,
            v.RenderHitchNorthing,
            // Front-wheel sprite angle: sim slider when the internal sim drives, else WAS.
            _state.Simulator.IsEnabled ? _state.Simulator.SteerAngle : _autoSteer.LastSteerData.ActualSteerAngle,
            // Interpolation timeline: the pose's COMPUTE time (render-pull), so the client
            // interpolates each position at the instant it corresponds to. Falls back to
            // broadcast-now before the first render-pull (same Stopwatch basis, monotonic).
            v.RenderPoseMs > 0
                ? v.RenderPoseMs
                : System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
            // Mid-turn gate (issue #50): true while the u-turn arc is executing.
            _state.YouTurn.IsExecuting,
            _state.Guidance.HowManyPathsAway, // pass offset (0 = on reference) — #reference/label
            // Driver-relative nudge (#93): the pipeline stores it in track frame and flips the
            // intent's sign when heading against the track, so flip it back the same way.
            g.IsHeadingSameWay ? g.NudgeOffset : -g.NudgeOffset,
            _state.Operation.RefNudgeMoved, // Ref Nudge panel total (#489)
            _state.Operation.RefNudgePending,
            _state.Operation.SmoothOpen, // Smooth Curve panel (#929)
            _state.Operation.SmoothCount,
            // Pure Pursuit goal (#95) — only with an active track (the flag can lag a
            // track deselect by one cycle).
            g.HasGoalPoint && _state.Field.ActiveTrack != null,
            g.GoalPoint.Easting,
            g.GoalPoint.Northing,
            g.IsReverse,
            _state.Connections.IsModuleNotSteering,
            hchart.Gps,
            _state.FieldTools.TramLights
                | (_config.Guidance.TramDisplay && _config.Tram.DisplayMode != TramDisplayMode.Off
                   && _config.ActualToolWidth > _config.Vehicle.TrackWidth ? 16 : 0),
            _state.Field.IsOutOfBounds,
            _state.Guidance.IsContourMode ? _state.Guidance.ContourAhead : 0,
            _state.Guidance.ContourAheadM,
            _state.Guidance.ImplementCrossTrackError,
            _state.Guidance.ImplementGpsErrorValid,
            _state.Guidance.ImplementDualAttitudeUnavailable,
            _state.Simulator.IsEnabled ? _tool.HasPosition && _config.Simulator.DrillReceiver != SimulatorConfig.ReceiverTest.Lost
                : ImplementPositionProvider?.Invoke() == true,
            PassiveDiagnosticsProvider?.Invoke() ?? default, (int)_config.Simulator.DrillReceiver);
    }

    // Top status-bar readouts (Phase 1). All state-projected: fix/age/sats from
    // VehicleState, module health + IPs from ConnectionState, units from config.
    public StatusDto BuildStatus()
    {
        var v = _state.Vehicle;
        var c = _state.Connections;
        var cfg = _config.Connections;
        var sw = _smartWas.GetSnapshot();
        var gpsSource = GpsSourceProvider?.Invoke() ?? ("", false);
        var (loopHz, loopTargetHz, loopWorstMs, loopStalled) = ControlLoopProvider?.Invoke() ?? (0, 0, 0, false);
        // With the data lost, the last fix is history: read "No Fix", not a stale "RTK Fixed".
        bool gpsLost = c.IsGpsLost;
        return new StatusDto(
            gpsLost ? 0 : v.FixQuality,
            gpsLost ? "No Fix" : v.FixQualityText,
            gpsLost ? 0 : v.Age,
            gpsLost ? 0 : v.SatelliteCount,
            _config.IsMetric,
            c.IsGpsDataOk,
            c.IsImuDataOk,
            c.IsAutoSteerDataOk,
            c.IsMachineDataOk,
            c.ImuIpAddress ?? "",
            c.AutoSteerIpAddress ?? "",
            c.MachineIpAddress ?? "",
            cfg.IsGpsConfigured,
            cfg.IsImuConfigured,
            cfg.IsAutoSteerConfigured,
            cfg.IsMachineConfigured,
            _jobs.ActiveJob?.TaskName ?? "",
            _coverage.TotalWorkedArea,
            v.Latitude,
            v.Longitude,
            v.Altitude,
            v.Hdop,
            _state.Simulator.IsEnabled,
            _state.Simulator.SpeedKph,
            _state.Simulator.SteerAngle,
            _state.Simulator.Is10x,
            // AutoSteer live telemetry: smoothed wheel angle + WAS position + free-drive
            // state for the AutoSteer panel's steering-sensor / test-mode tabs. In free
            // drive the commanded ("set") angle is the free-drive angle.
            _autoSteer.LastSteerData.ActualSteerAngle,
            _autoSteer.SensorPercent,
            _autoSteer.IsInFreeDriveMode ? _autoSteer.FreeDriveSteerAngle : 0.0,
            _autoSteer.FreeDriveSteerAngle,
            _autoSteer.IsInFreeDriveMode,
            // Smart-WAS calibration snapshot (atomic; SoT for the web dialog too).
            sw.IsCollecting, sw.SampleCount, sw.Mean, sw.Median, sw.StdDev,
            sw.RecommendedOffset, sw.Confidence, sw.HasValidCalibration,
            // Network IO panel.
            c.GpsIpAddress ?? "",
            c.ModuleSubnet ?? "",
            string.Join("\n", _udp.GetLocalIpAddresses()),
            c.IsNtripConnected,
            c.NtripStatus ?? "",
            c.NtripBytesReceived,
            c.NtripRtcmDestination ?? "",
            c.NtripRtcmUnicast,
            cfg.RtcmBroadcast,
            cfg.NtripEnabled,
            c.NtripTestStatus ?? "",
            _persist.State.SimulatorPanelVisible,
            // Field Tools — Offset Fix drift offset (meters).
            _state.Field.DriftEasting,
            _state.Field.DriftNorthing,
            _state.UI.IsUnsavedCoverageDialogVisible,
            // Dev diagnostics row: overlay gate (marker) + host control-loop latency (same
            // VehicleStateSnapshot.TotalLatencyMs the VM's GpsToPgnLatencyMs mirrors).
            _devOverlay,
            _autoSteer.LatestSnapshot?.TotalLatencyMs ?? 0.0,
            gpsSource.Sentence ?? "",
            gpsSource.DualHeadingMissing,
            BuildNtripRtcm(),
            SystemDataProvider?.Invoke(),
            _state.Connections.IsGpsLost,
            IsobusProvider?.Invoke(),
            FieldDataProvider?.Invoke(),
            cfg.SendCorrectedPosition,
            c.ScanReplySubnet ?? "",
            BuildNtripSession(cfg.NtripProfilePerField, c),
            DataQualityProvider?.Invoke(),
            // The control loop's delivered rate (dev overlay TICK, the dump).
            loopHz, loopTargetHz, loopWorstMs, loopStalled);
    }

    // The NTRIP session for the Network IO card, read live for every status frame.
    private NtripSessionDto? BuildNtripSession(bool profilePerField, ConnectionState c)
    {
        if (_ntrip == null) return null;
        var status = _ntrip.Status;
        bool fallback = _ntrip.Using == NtripService.Fallback;
        return new NtripSessionDto(fallback, _ntrip.MainIsBack, _ntrip.HasFallback, profilePerField,
            (int)status.State, status.LastError is { } error ? (int)error : -1, status.Attempts, status.RetryInSeconds, c.NtripNotice ?? "",
            c.NtripProfileName ?? "", (fallback ? c.NtripFallbackText : c.NtripMainText) ?? "");
    }

    // Read live for every status frame, so "seconds since the last one" keeps counting
    // while the caster is silent: that is when the panel's warnings matter.
    private NtripRtcmDto? BuildNtripRtcm()
    {
        if (_ntrip is not { IsActive: true }) return null;
        var snap = _ntrip.GetRtcmStreamSnapshot();
        if (snap == null) return null;
        return new NtripRtcmDto(snap.SessionSeconds, snap.Messages, snap.ChecksumFailures, snap.BytesSkipped,
            snap.SupersededObservations + snap.SupersededOther + snap.MemoryGuardDrops, snap.Unframed,
            snap.Types.Select(t => new NtripRtcmTypeDto(t.Type, t.Count, t.MeanIntervalSeconds, t.SecondsSinceLast)).ToList());
    }

    // NTRIP profiles read-frame (Network IO). Projects INtripProfileService's saved
    // profiles + the fields they can associate with. Re-sent on a fingerprint change.
    public NtripProfilesDto BuildNtripProfiles()
    {
        var profiles = _ntripProfiles.Profiles
            .Select(p => new NtripProfileDto(
                p.Id, p.Name, p.CasterHost, p.CasterPort, p.MountPoint,
                p.Username, Secrets.Masked(p.Password), p.AutoConnectOnFieldLoad, p.IsDefault,
                p.AssociatedFields.ToList(),
                p.Fallback is { } f ? new NtripFallbackDto(f.CasterHost, f.CasterPort, f.MountPoint, f.Username, Secrets.Masked(f.Password), f.AutoSwitch, f.SwitchAfterFailures) : null))
            .ToList();
        return new NtripProfilesDto(profiles, _ntripProfiles.GetAvailableFields().ToList());
    }

    // The mount points last asked for in the profile editor. Re-sent when a request starts or finishes.
    public NtripMountpointsDto BuildNtripMountpoints()
    {
        var list = _state.Connections.NtripMountpoints;
        return new NtripMountpointsDto(list.Seq, list.For, list.Status,
            list.Items.Select(m => new NtripMountpointDto(m.Mount, m.Name, m.Format, m.Systems, m.Country, m.DistanceKm, m.NeedsPosition)).ToList());
    }

    public long NtripMountpointsFingerprint()
    {
        var list = _state.Connections.NtripMountpoints;
        return list.Seq * 31L + list.Status.GetHashCode() + list.Items.Count;
    }

    // The web cards' bookmarks. The list is replaced whole on a change, so reading it here is safe.
    public WebCardsDto BuildWebCards() =>
        new(_settings.Settings.WebCards.Select(b => new WebCardDto(b.Name, b.Url)).ToList());

    public long WebCardsFingerprint()
    {
        long h = 17;
        foreach (var b in _settings.Settings.WebCards) h = h * 31 + HashCode.Combine(b.Name, b.Url);
        return h;
    }

    // Re-send the NTRIP profiles frame on add / edit / delete / set-default.
    public long NtripProfilesFingerprint()
    {
        long h = 17;
        foreach (var p in _ntripProfiles.Profiles)
        {
            h = h * 31 + (p.Id?.GetHashCode() ?? 0);
            h = h * 31 + (p.Name?.GetHashCode() ?? 0);
            h = h * 31 + (p.CasterHost?.GetHashCode() ?? 0);
            h = h * 31 + p.CasterPort;
            h = h * 31 + (p.MountPoint?.GetHashCode() ?? 0);
            h = h * 31 + (p.Username?.GetHashCode() ?? 0);
            h = h * 31 + (p.IsDefault ? 1 : 0) + (p.AutoConnectOnFieldLoad ? 2 : 0);
            if (p.Fallback is { } fb)
            {
                h = h * 31 + (fb.CasterHost?.GetHashCode() ?? 0);
                h = h * 31 + fb.CasterPort;
                h = h * 31 + (fb.MountPoint?.GetHashCode() ?? 0);
                h = h * 31 + (fb.Username?.GetHashCode() ?? 0);
                h = h * 31 + Secrets.Masked(fb.Password).GetHashCode();   // set or not: that is what the frame shows
                h = h * 31 + (fb.AutoSwitch ? 1 : 0);
                h = h * 31 + fb.SwitchAfterFailures;
            }
            h = h * 31 + p.AssociatedFields.Count;
            foreach (var f in p.AssociatedFields) h = h * 31 + (f?.GetHashCode() ?? 0);
        }
        WatchLists();
        return h * 31 + _lists.FieldsVersion; // the field names the profiles can be tied to
    }

    // Field Operations read-frame (Phase 9). Mirrors StartWorkSessionDialogViewModel.Refresh:
    // every field on disk, distance-enriched when a GPS fix exists, plus all jobs + work-type
    // suggestions + the ISO-XML / KML import-folder listings.
    public FieldOpsDto BuildFieldOps()
    {
        var root = _settings.Settings.FieldsDirectory ?? "";
        double lat = _state.Vehicle.Latitude, lon = _state.Vehicle.Longitude;
        var names = string.IsNullOrEmpty(root)
            ? new System.Collections.Generic.List<string>()
            : new System.Collections.Generic.List<string>(_fields.GetAvailableFields(root));
        var known = (lat != 0 || lon != 0) && !string.IsNullOrEmpty(root)
            ? _fields.FindFieldsNear(root, lat, lon, double.MaxValue)
                .ToDictionary(f => f.Name, f => f, System.StringComparer.OrdinalIgnoreCase)
            : new System.Collections.Generic.Dictionary<string, NearbyField>(System.StringComparer.OrdinalIgnoreCase);
        var fields = new System.Collections.Generic.List<FieldEntryDto>(names.Count);
        foreach (var name in names)
        {
            if (known.TryGetValue(name, out var nf))
                fields.Add(new FieldEntryDto(nf.Name, !double.IsNaN(nf.DistanceKm), double.IsNaN(nf.DistanceKm) ? 0 : nf.DistanceKm, nf.BoundaryAreaHectares));
            else
                fields.Add(new FieldEntryDto(name, false, 0, 0));
        }
        // Known (with distance) first by distance, then unknown alphabetically — matches Refresh.
        fields.Sort((a, b) =>
        {
            if (a.HasDistance && b.HasDistance) return a.DistanceKm.CompareTo(b.DistanceKm);
            if (a.HasDistance) return -1;
            if (b.HasDistance) return 1;
            return string.Compare(a.Name, b.Name, System.StringComparison.OrdinalIgnoreCase);
        });

        var jobs = _jobs.ListAllJobs()
            .Select(j => new JobEntryDto(j.FieldName, j.TaskName, j.WorkType, (int)j.Status,
                j.LastOpenedAt.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), j.Notes))
            .ToList();
        var suggestions = _jobs.SuggestWorkTypes().ToList();

        // The Import folder as last listed when a picker opened (import.scan): a field or job
        // change re-sends this frame and must not walk the folder.
        var listing = ImportScan.Latest;
        return new FieldOpsDto(fields, jobs, suggestions, listing.IsoXml, listing.Kml, _fields.ActiveField?.Name ?? "");
    }

    /// <summary>
    /// The Import folder's listing for the pickers. The From KML, From ISO-XML and Import KML
    /// Boundary pickers ask for a scan when they open (<c>import.scan</c>); it runs off the host
    /// thread, and a new listing moves <see cref="ImportFolderScanner.Version"/>, which
    /// <see cref="FieldOpsFingerprint"/> carries. The broadcast tick never touches the folder.
    /// </summary>
    public ImportFolderScanner ImportScan { get; } = new();

    // Re-send FieldOps when a field or job is added, deleted, opened or saved (the Fields
    // folder changed), the open field changes, or a picker's scan of the Import folder found a
    // different listing. No disk here: it runs every tick (#604).
    public long FieldOpsFingerprint()
    {
        WatchLists();
        long h = 17;
        h = h * 31 + _lists.FieldsVersion;
        h = h * 31 + ImportScan.Version; // a picker's scan found a different listing (#603)
        h = h * 31 + (_fields.ActiveField?.Name?.GetHashCode() ?? 0);
        return h;
    }

    // Field Tools read-frame. Import Tracks: other fields on disk that have saved
    // tracks (the current field excluded — you import INTO it).
    public FieldToolsDto BuildFieldTools()
    {
        var importFields = new System.Collections.Generic.List<string>();
        var root = _settings.Settings.FieldsDirectory ?? "";
        var active = _fields.ActiveField?.Name;
        if (!string.IsNullOrEmpty(root))
            foreach (var name in _fields.GetAvailableFields(root))
            {
                if (name == active) continue;
                if (_fields.PeekTracks(System.IO.Path.Combine(root, name)).Count > 0)
                    importFields.Add(name);
            }
        return new FieldToolsDto(importFields);
    }

    // A field's tracks saved, a field added or removed, or another field opened. No disk
    // here: it runs every tick; BuildFieldTools reads the tracks when this changes (#604).
    public long FieldToolsFingerprint()
    {
        WatchLists();
        long h = 17;
        h = h * 31 + _lists.FieldsVersion;
        h = h * 31 + (_fields.ActiveField?.Name?.GetHashCode() ?? 0);
        return h;
    }

    // AgShare read-frame. Settings from ConfigStore.Connections; live action status +
    // fetched cloud fields from ApplicationState.AgShare; upload candidates = every field
    // on disk (with whether it has an outer boundary), read without importing.
    public AgShareDto BuildAgShare()
    {
        var c = _config.Connections;
        var ag = _state.AgShare;
        var local = new System.Collections.Generic.List<AgShareLocalFieldDto>();
        var root = _settings.Settings.FieldsDirectory ?? "";
        try
        {
            if (!string.IsNullOrEmpty(root) && System.IO.Directory.Exists(root))
                foreach (var dir in System.IO.Directory.GetDirectories(root))
                {
                    // field.geojson, or an AgOpenGPS field not yet imported
                    Field field;
                    try { field = _fields.PeekField(dir); }
                    catch { continue; }
                    local.Add(new AgShareLocalFieldDto(System.IO.Path.GetFileName(dir),
                        field.Boundary?.OuterBoundary is { IsValid: true }));
                }
        }
        catch { /* fields dir optional */ }
        local.Sort((a, b) => string.Compare(a.Name, b.Name, System.StringComparison.OrdinalIgnoreCase));
        var cloud = ag.CloudFields.Select(f => new AgShareCloudFieldDto(f.Id, f.Name, f.AreaHa)).ToList();
        return new AgShareDto(c.AgShareServer ?? "", Secrets.Masked(c.AgShareApiKey), c.AgShareEnabled,
            ag.Status ?? "", ag.Busy, local, cloud);
    }

    // File / Application Menu read-frame. Version+git (assembly), languages, app directories,
    // hotkey bindings, recent in-memory logs, bug-report status.
    private static readonly string[] _langCodes = FindLanguages();

    // English plus every wwwroot/i18n/<code>.json in the assembly (#143): a language
    // appears in the picker once its translation file exists.
    private static string[] FindLanguages()
    {
        const string marker = ".wwwroot.i18n.";
        var codes = typeof(SceneProjector).Assembly.GetManifestResourceNames()
            .Select(n => (Name: n, At: n.IndexOf(marker, System.StringComparison.OrdinalIgnoreCase)))
            .Where(x => x.At >= 0 && x.Name.EndsWith(".json", System.StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Name[(x.At + marker.Length)..^".json".Length])
            .Where(c => !string.Equals(c, "en", System.StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c, System.StringComparer.OrdinalIgnoreCase);
        return new[] { "en" }.Concat(codes).ToArray();
    }

    public AppInfoDto BuildAppInfo()
    {
        // Version + git hash from AssemblyInformationalVersion ("26.x.y+<hash>").
        string version = "", git = "";
        var info = System.Reflection.Assembly.GetEntryAssembly()?
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(info))
        {
            var parts = info.Split('+', 2);
            version = parts[0];
            git = parts.Length > 1 ? parts[1] : "";
        }

        var langs = _langCodes.Select(code =>
        {
            string name = code;
            try { name = new System.Globalization.CultureInfo(code).NativeName + " (" + code + ")"; } catch { }
            return new AppLangDto(code, name);
        }).ToList();
        var current = string.IsNullOrEmpty(_settings.Settings.Language) ? "en" : _settings.Settings.Language;

        var dirs = new System.Collections.Generic.List<AppDirDto>
        {
            DirInfo("Settings", System.IO.Path.GetDirectoryName(_settings.GetSettingsFilePath()) ?? ""),
            DirInfo("Fields", _settings.Settings.FieldsDirectory ?? ""),
            DirInfo("Vehicle Profiles", _vehicleProfiles.VehiclesDirectory ?? ""),
            DirInfo("NTRIP Profiles", _ntripProfiles.ProfilesDirectory ?? ""),
        };

        var hotkeys = _config.Hotkeys.Bindings
            .Select(kv => new AppHotkeyDto(kv.Key.ToString(), kv.Value, Spaced(kv.Key.ToString())))
            .ToList();

        // Recent logs (last 200), oldest→newest, as the viewer shows them.
        var snap = AgOpenWeb.Services.Logging.LogStore.Instance.GetSnapshot();
        var logs = snap.Skip(System.Math.Max(0, snap.Count - 200))
            .Select(e => new AppLogDto(
                e.Timestamp.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                (int)e.Level, e.Message))
            .ToList();

        return new AppInfoDto(version, git, current, langs, dirs, hotkeys, logs, _state.BugReportStatus ?? "", _state.BugReportSendStatus ?? "");
    }

    private static AppDirDto DirInfo(string name, string path) =>
        new(name, path, !string.IsNullOrEmpty(path) && System.IO.Directory.Exists(path));

    // "AutoSteer" → "Auto Steer", "Section1" → "Section 1".
    private static string Spaced(string s)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (i > 0 && (char.IsUpper(ch) || (char.IsDigit(ch) && !char.IsDigit(s[i - 1])))) sb.Append(' ');
            sb.Append(ch);
        }
        return sb.ToString();
    }

    public long AppInfoFingerprint()
    {
        long h = 17;
        h = h * 31 + (_settings.Settings.Language?.GetHashCode() ?? 0);
        foreach (var kv in _config.Hotkeys.Bindings) h = h * 31 + kv.Key.GetHashCode() * 7 + (kv.Value?.GetHashCode() ?? 0);
        h = h * 31 + AgOpenWeb.Services.Logging.LogStore.Instance.Version; // a line logged (no copy of the log, #604)
        h = h * 31 + (_state.BugReportStatus?.GetHashCode() ?? 0);
        h = h * 31 + (_state.BugReportSendStatus?.GetHashCode() ?? 0);
        return h;
    }

    public long AgShareFingerprint()
    {
        var c = _config.Connections;
        var ag = _state.AgShare;
        long h = 17;
        h = h * 31 + (c.AgShareServer?.GetHashCode() ?? 0);
        h = h * 31 + (c.AgShareApiKey?.GetHashCode() ?? 0);
        h = h * 31 + (c.AgShareEnabled ? 1 : 0);
        h = h * 31 + (ag.Status?.GetHashCode() ?? 0);
        h = h * 31 + (ag.Busy ? 1 : 0);
        h = h * 31 + ag.CloudFields.Count;
        foreach (var f in ag.CloudFields) h = h * 31 + (f.Id?.GetHashCode() ?? 0);
        WatchLists();
        return h * 31 + _lists.FieldsVersion; // the local fields (no disk here, #604)
    }

    // Config read-frame (Phase 9). Projects editable ConfigurationStore values for
    // the left-nav settings panels. Grows a section per sub-phase.
    public ConfigDto BuildConfig()
    {
        var v = _config.Vehicle;
        var c = _config.Connections;
        var a = _config.Ahrs;
        var t = _config.Tool;
        var g = _config.Guidance;
        var m = _config.Machine;
        // The mount the tool position uses (RigGeometry), as the panel's type: 0 front, 1 rear, 2 TBT, 3 trailing.
        int toolType = AgOpenWeb.Models.Tool.RigGeometry.Mount(t) switch
        {
            AgOpenWeb.Models.Tool.ToolMount.FrontFixed => 0,
            AgOpenWeb.Models.Tool.ToolMount.RearFixed => 1,
            AgOpenWeb.Models.Tool.ToolMount.TBT => 2,
            _ => 3,
        };
        // Send all MaxSections widths/colours (not 16) so sections 17-64 get their data too (#41).
        var widths = new double[ToolConfig.MaxSections]; for (int i = 0; i < widths.Length; i++) widths[i] = t.GetSectionWidth(i);
        var colors = new int[ToolConfig.MaxSections]; for (int i = 0; i < colors.Length; i++) colors[i] = (int)t.GetSectionColor(i);
        var zones = new int[9]; for (int i = 0; i < 9; i++) zones[i] = t.GetZoneEndSection(i);
        var pins = new int[24]; for (int i = 0; i < 24; i++) pins[i] = (int)m.GetPinAssignment(i);
        return new ConfigDto(
            new VehicleConfigDto(v.Name, (int)v.Type, v.HitchType, v.HitchLength, v.ThreePointHitchLength, v.FrontHitchLength, v.Wheelbase,
                v.TrackWidth, v.AntennaPivot, v.AntennaHeight, v.AntennaOffset,
                v.ImuPivot, v.ImuHeight, v.ImuOffset),
            new GpsConfigDto(c.IsDualGps, c.DualHeadingOffset, c.DualReverseDistance, c.AutoDualFix,
                c.DualSwitchSpeed, c.MinGpsStep, c.FixToFixDistance, c.HeadingFusionWeight,
                c.ReverseDetection, c.RtkLostAlarm, c.RtkLostAction),
            new RollConfigDto(a.RollZero, a.RollFilter, a.IsRollInvert),
            new ToolConfigDto(toolType, t.HitchType, t.WorkingPointFromHitch, t.TrailingHitchLength,
                t.TankTrailingHitchLength, t.Length, t.LookAheadOnSetting, t.LookAheadOffSetting,
                t.TurnOffDelay, t.Offset, t.Overlap, t.TrailingToolToPivotLength,
                t.IsSectionsNotZones, _config.NumSections, t.DefaultSectionWidth, widths,
                t.Zones, zones, t.IsMultiColoredSections, colors, (int)t.SingleCoverageColor,
                t.IsSectionOffWhenOut, t.IsHeadlandSectionControl, t.MinCoverage, t.SlowSpeedCutoff,
                t.CoverageMargin, t.IsWorkSwitchEnabled, t.IsWorkSwitchActiveLow, t.IsWorkSwitchManualSections,
                t.IsSteerSwitchEnabled, t.IsSteerSwitchManualSections, _config.ActualToolWidth,
                t.ContinuousDraftEnabled, t.ImplementGpsAntennaForeAft, t.ImplementGpsAntennaRight,
                t.ImplementGpsAntennaHeight, t.DraftMaximumOffsetMeters, t.AllowPandaTilt, _config.Simulator.Drill, CalibrationStatus(),
                t.CurveCompensation, t.PassiveAggressiveness, (int)_persist.State.DisabledPassiveExtras),
            new UturnConfigDto(g.UTurnStyle, g.UTurnExtension, g.UTurnSmoothing, g.UTurnRadius, g.UTurnDistanceFromBoundary, g.MaxTurnLength),
            // Line = the field's actual start pass (tram settings live with the field), 1-based.
            new TramConfigDto(g.TramPasses, g.TramDisplay, _config.Tram.StartPass + 1, _config.Tram.TramWidth,
                _config.Tram.IsOuterInverted),
            new MachineConfigDto(m.HydraulicLiftEnabled, m.RaiseTime, m.LookAhead, m.LowerTime, m.InvertRelay,
                m.User1Value, m.User2Value, m.User3Value, m.User4Value, pins),
            BuildDisplay(), BuildAutoSteer());
    }

    // AutoSteer config tab — projects the full 9-tab AutoSteer panel. The algorithm /
    // look-ahead / integral / Stanley / U-turn values come from GuidanceConfig, which is
    // what the pipeline steers with (#99); the rest is ConfigStore.AutoSteer.
    private AutoSteerConfigDto BuildAutoSteer()
    {
        var a = _config.AutoSteer;
        var g = _config.Guidance;
        return new AutoSteerConfigDto(
            g.GoalPointLookAheadHold, g.PurePursuitIntegralGain, g.IsStanley,
            g.StanleyDistanceErrorGain, g.StanleyHeadingErrorGain,
            a.WasOffset, a.CountsPerDegree, a.Ackermann, (int)System.Math.Round(_config.Vehicle.MaxSteerAngle),
            a.DeadzoneHeading, a.DeadzoneDelay, g.GoalPointLookAheadMult, g.GoalPointAcquireFactor,
            a.ProportionalGain, a.MaxPwm, a.MinPwm,
            a.TurnSensorEnabled, a.PressureSensorEnabled, a.CurrentSensorEnabled,
            a.TurnSensorCounts, a.PressureTripPoint, a.CurrentTripPoint,
            a.DanfossEnabled, a.InvertWas, a.InvertMotor, a.InvertRelays,
            a.MotorDriver, a.AdConverter, a.ImuAxisSwap, a.ExternalEnable,
            GuidanceConfig.UTurnCompensationToPercent(g.UTurnCompensation), a.SideHillCompensation, a.SteerInReverse,
            a.ManualTurnsEnabled, a.ManualTurnsSpeed, a.MinSteerSpeed, a.MaxSteerSpeed,
            a.LineWidth, a.NudgeDistance, a.NextGuidanceTime, a.CmPerPixel,
            a.LightbarEnabled, a.SteerBarEnabled, a.GuidanceBarOn, a.RefNudgeDistance);
    }

    private DisplayConfigDto BuildDisplay()
    {
        var d = _config.Display;
        var rm = d.DisplayResolutionMultiplier;
        string res = AgOpenWeb.Models.Configuration.DisplayConfig.QualityLabel(rm);
        return new DisplayConfigDto(
            d.GridVisible, d.FieldTextureVisible, d.FieldTextureMoveable, d.SvennArrowVisible,
            d.HeadlandDistanceVisible, d.LineSmoothEnabled, d.AutoDayNight, d.HardwareMessagesEnabled,
            d.ExtraGuidelines, d.ExtraGuidelinesCount, res,
            d.UTurnButtonVisible, d.LateralButtonVisible,
            d.AutoSteerSound, d.UTurnSound, d.HydraulicSound, d.SectionsSound,
            d.KeyboardEnabled, d.StartFullscreen, d.ElevationLogEnabled, rm,
            _persist.State.IsDayMode, d.UiScale, d.ImageryVisible);
    }

    // Profiles read-frame (Phase 9) — the Vehicle & Tool picker hub: available
    // vehicle/tool profiles (name + preview) and the active pair.
    public ProfilesDto BuildProfiles()
    {
        var vehicles = _configService.GetAvailableProfiles()
            .OrderBy(s => s, System.StringComparer.OrdinalIgnoreCase)
            .Select(n => new ProfileEntryDto(n, _configService.GetVehicleProfilePreview(n))).ToList();
        var tools = _configService.GetAvailableToolProfiles()
            .OrderBy(s => s, System.StringComparer.OrdinalIgnoreCase)
            .Select(n => new ProfileEntryDto(n, _configService.GetToolProfilePreview(n))).ToList();
        return new ProfilesDto(_config.ActiveVehicleProfileName, _config.ActiveToolProfileName, vehicles, tools);
    }

    // Re-send the Profiles frame when the list, the active pair, or the active config
    // changes (so the active profile's preview stays live). Names + active + config fp.
    public long ProfilesFingerprint()
    {
        WatchLists();
        long h = 17;
        h = h * 31 + _lists.ProfilesVersion; // a profile saved, added or removed (no disk here, #604)
        h = h * 31 + _config.ActiveVehicleProfileName.GetHashCode();
        h = h * 31 + _config.ActiveToolProfileName.GetHashCode();
        // The previews are host-rendered strings carrying units, so a metric/imperial
        // flip changes this frame's content — fold it in or the picker stays stale.
        h = h * 31 + (_config.IsMetric ? 1 : 2);
        return h * 31 + ConfigFingerprint();
    }

    // Change-detector so the broadcaster re-sends Config only when an editable value
    // actually changes (e.g. the user edits a field, or a profile loads).
    public long ConfigFingerprint()
    {
        var v = _config.Vehicle; var c = _config.Connections; var a = _config.Ahrs;
        long h = 17;
        h = h * 31 + v.Name.GetHashCode();
        h = h * 31 + (int)v.Type * 31 + v.HitchType;
        h = h * 31 + (c.IsDualGps ? 1 : 0) * 7 + (c.AutoDualFix ? 1 : 0) * 11
                   + (c.ReverseDetection ? 1 : 0) * 13 + (c.RtkLostAlarm ? 1 : 0) * 17
                   + c.RtkLostAction * 19 + (a.IsRollInvert ? 1 : 0) * 23;
        foreach (var d in new[] { v.HitchLength, v.ThreePointHitchLength, v.FrontHitchLength, v.Wheelbase, v.TrackWidth, v.AntennaPivot,
                                  v.AntennaHeight, v.AntennaOffset, c.DualHeadingOffset,
                                  c.DualReverseDistance, c.DualSwitchSpeed, c.MinGpsStep,
                                  c.FixToFixDistance, c.HeadingFusionWeight, a.RollZero, a.RollFilter })
            h = h * 31 + d.GetHashCode();
        // Tool / U-Turn / Tram / Machine (so Tool-dialog edits re-send the frame).
        var t = _config.Tool; var g = _config.Guidance; var mc = _config.Machine;
        h = h * 31 + (int)AgOpenWeb.Models.Tool.RigGeometry.Mount(t) + 1;
        h = h * 31 + t.HitchType + t.Zones * 31 + _config.NumSections * 7
              + (t.IsSectionsNotZones ? 1 : 0) + (t.IsMultiColoredSections ? 2 : 0)
              + (t.IsSectionOffWhenOut ? 4 : 0) + (t.IsHeadlandSectionControl ? 8 : 0) + t.MinCoverage
              + (t.IsWorkSwitchEnabled ? 16 : 0) + (t.IsWorkSwitchActiveLow ? 32 : 0) + (t.IsWorkSwitchManualSections ? 64 : 0)
              + (t.IsSteerSwitchEnabled ? 128 : 0) + (t.IsSteerSwitchManualSections ? 256 : 0);
        foreach (var d in new[] { t.WorkingPointFromHitch, t.TrailingHitchLength, t.TankTrailingHitchLength, t.Length,
                                  t.LookAheadOnSetting, t.LookAheadOffSetting, t.TurnOffDelay, t.Offset, t.Overlap,
                                  t.TrailingToolToPivotLength, t.DefaultSectionWidth, t.SlowSpeedCutoff, t.CoverageMargin,
                                  g.UTurnExtension, g.UTurnRadius, g.UTurnDistanceFromBoundary, g.MaxTurnLength, mc.LookAhead })
            h = h * 31 + d.GetHashCode();
        h = h * 31 + (t.ContinuousDraftEnabled ? 1 : 0);
        h = h * 31 + CalibrationStatus().GetHashCode();
        h = h * 31 + (_config.Simulator.Drill?.GetHashCode() ?? 0);
        h = h * 31 + (t.CurveCompensation ? 1 : 0);
        h = h * 31 + (int)_persist.State.DisabledPassiveExtras;
        h = h * 31 + t.PassiveAggressiveness;
        h = h * 31 + (t.AllowPandaTilt ? 1 : 0);
        h = h * 31 + t.ImplementGpsAntennaForeAft.GetHashCode();
        h = h * 31 + t.ImplementGpsAntennaRight.GetHashCode();
        h = h * 31 + t.ImplementGpsAntennaHeight.GetHashCode();
        h = h * 31 + t.DraftMaximumOffsetMeters.GetHashCode();
        for (int i = 0; i < 16; i++) h = h * 31 + t.GetSectionWidth(i).GetHashCode() + (int)t.GetSectionColor(i);
        for (int i = 0; i < 9; i++) h = h * 31 + t.GetZoneEndSection(i);
        h = h * 31 + (int)t.SingleCoverageColor;
        h = h * 31 + g.UTurnStyle * 7 + g.UTurnSmoothing * 11 + g.TramPasses * 13 + (g.TramDisplay ? 1 : 0) + g.TramLine * 17;
        h = h * 31 + _config.Tram.StartPass * 19 + _config.Tram.TramWidth.GetHashCode(); // #110
        h = h * 31 + (_config.Tram.IsOuterInverted ? 1 : 0); // #451
        h = h * 31 + (mc.HydraulicLiftEnabled ? 1 : 0) + mc.RaiseTime * 7 + mc.LowerTime * 11 + (mc.InvertRelay ? 64 : 0)
              + mc.User1Value + mc.User2Value * 3 + mc.User3Value * 5 + mc.User4Value * 7;
        for (int i = 0; i < 24; i++) h = h * 31 + (int)mc.GetPinAssignment(i);
        // Screen & Alerts (Display).
        var dp = _config.Display;
        int db = (dp.GridVisible ? 1 : 0) | (dp.FieldTextureVisible ? 2 : 0) | (dp.FieldTextureMoveable ? 4 : 0)
            | (dp.SvennArrowVisible ? 8 : 0) | (dp.HeadlandDistanceVisible ? 16 : 0) | (dp.LineSmoothEnabled ? 32 : 0)
            | (dp.AutoDayNight ? 64 : 0) | (dp.HardwareMessagesEnabled ? 128 : 0) | (dp.ExtraGuidelines ? 256 : 0)
            | (dp.UTurnButtonVisible ? 512 : 0) | (dp.LateralButtonVisible ? 1024 : 0) | (dp.AutoSteerSound ? 2048 : 0)
            | (dp.UTurnSound ? 4096 : 0) | (dp.HydraulicSound ? 8192 : 0) | (dp.SectionsSound ? 16384 : 0)
            | (dp.KeyboardEnabled ? 32768 : 0) | (dp.StartFullscreen ? 65536 : 0) | (dp.ElevationLogEnabled ? 131072 : 0)
            | (dp.ImageryVisible ? 262144 : 0);
        h = h * 31 + db;
        h = h * 31 + dp.ExtraGuidelinesCount * 7 + dp.DisplayResolutionMultiplier.GetHashCode();
        h = h * 31 + dp.UiScale;
        // Day/Night theme lives in PersistentAppState (not ConfigStore.Display), so fold it
        // in here too — otherwise toggling the theme wouldn't re-send the config frame.
        h = h * 31 + (_persist.State.IsDayMode ? 1 : 0);
        // AutoSteer config (so AutoSteer-panel edits re-send the frame).
        var asc = _config.AutoSteer;
        var gdc = _config.Guidance;
        int ab = (gdc.IsStanley ? 1 : 0) | (asc.TurnSensorEnabled ? 2 : 0) | (asc.PressureSensorEnabled ? 4 : 0)
            | (asc.CurrentSensorEnabled ? 8 : 0) | (asc.DanfossEnabled ? 16 : 0) | (asc.InvertWas ? 32 : 0)
            | (asc.InvertMotor ? 64 : 0) | (asc.InvertRelays ? 128 : 0) | (asc.SteerInReverse ? 256 : 0)
            | (asc.ManualTurnsEnabled ? 512 : 0) | (asc.LightbarEnabled ? 1024 : 0) | (asc.SteerBarEnabled ? 2048 : 0)
            | (asc.GuidanceBarOn ? 4096 : 0);
        h = h * 31 + ab;
        h = h * 31 + asc.WasOffset * 3 + asc.Ackermann * 5 + (int)System.Math.Round(_config.Vehicle.MaxSteerAngle) * 7 + asc.DeadzoneDelay * 11
              + asc.ProportionalGain * 13 + asc.MaxPwm * 17 + asc.MinPwm * 19 + asc.TurnSensorCounts * 23
              + asc.PressureTripPoint * 29 + asc.CurrentTripPoint * 31 + asc.MotorDriver * 37 + asc.AdConverter * 41
              + asc.ImuAxisSwap * 43 + asc.ExternalEnable * 47 + asc.LineWidth * 53 + asc.NudgeDistance * 59 + asc.CmPerPixel * 61 + asc.RefNudgeDistance * 67;
        foreach (var d in new[] { gdc.GoalPointLookAheadHold, gdc.PurePursuitIntegralGain, gdc.StanleyDistanceErrorGain,
                                  gdc.StanleyHeadingErrorGain, asc.CountsPerDegree, asc.DeadzoneHeading,
                                  gdc.GoalPointLookAheadMult, gdc.GoalPointAcquireFactor, gdc.UTurnCompensation, asc.SideHillCompensation,
                                  asc.ManualTurnsSpeed, asc.MinSteerSpeed, asc.MaxSteerSpeed, asc.NextGuidanceTime })
            h = h * 31 + d.GetHashCode();
        return h;
    }

    /// <summary>
    /// Cheap change-detector so the broadcaster only re-sends the Scene when the
    /// static-ish geometry actually changes (field swap, boundary/track edits).
    /// </summary>
    public long SceneFingerprint()
    {
        var f = _state.Field;
        long h = 17;
        h = h * 31 + f.FieldName.GetHashCode();
        var bnd = f.ActiveField?.Boundary;
        h = h * 31 + (bnd?.OuterBoundary?.Points.Count ?? 0);
        if (bnd?.InnerBoundaries != null)
            foreach (var inner in bnd.InnerBoundaries.ToArray()) h = h * 31 + inner.Points.Count;
        h = h * 31 + (f.HeadlandLine?.Count ?? 0);
        h = h * 31 + (_state.FieldTools.ShowRecordedPaths ? 1 : 0); // #110
        // Contour reference strip (a new list per change) + lock.
        h = h * 31 + (_state.Operation.IsContourOn && _state.Operation.ContourRef is { } cr ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(cr) : 0);
        h = h * 31 + (_state.Operation.IsContourOn && _state.Operation.IsContourLocked ? 1 : 0);
        h = h * 31 + f.Tracks.Count;
        // Point count + name + active/visible so the Tracks manager refreshes on
        // activate/hide/rename (none of which change point counts).
        foreach (var t in f.Tracks.ToArray())
        {
            h = h * 31 + t.Points.Count;
            h = h * 31 + t.Name.GetHashCode();
            h = h * 31 + (t.IsActive ? 1 : 0);
            h = h * 31 + (t.IsVisible ? 1 : 0);
            // Fold point coords (rounded to 0.1 m) so on-map edits that keep the same point
            // count (e.g. dragging an AB endpoint) still re-broadcast the Scene.
            foreach (var p in t.Points)
                h = h * 31 + (long)(p.Easting * 10) * 31 + (long)(p.Northing * 10);
        }

        // Headland segments (Field Builder list) — refresh on add/delete/rename/offset/
        // effective changes. None of these alter the HeadlandLine point count reliably,
        // so fold name + offset + effective per segment in.
        var hsegs = HeadlandSegsProvider?.Invoke();
        if (hsegs != null)
        {
            h = h * 31 + hsegs.Count;
            foreach (var sg in hsegs)
            {
                h = h * 31 + (sg.Name?.GetHashCode() ?? 0);
                h = h * 31 + sg.Offset.GetHashCode();
                h = h * 31 + (sg.Effective ? 1 : 0);
                // Endpoints (rounded) so on-map endpoint edits re-broadcast the Scene.
                h = h * 31 + (long)(sg.EndA.E * 10) * 31 + (long)(sg.EndA.N * 10);
                h = h * 31 + (long)(sg.EndB.E * 10) * 31 + (long)(sg.EndB.N * 10);
            }
        }
        // Undo can become possible, or not, with the list unchanged (the first rename back).
        h = h * 31 + ((HeadlandCanUndoProvider?.Invoke() ?? false) ? 1 : 0);

        // Tram systems (Field Builder list) + generated-line count — refresh on any tram edit.
        foreach (var s in _config.Tram.Systems.ToArray())
        {
            h = h * 31 + (s.Name?.GetHashCode() ?? 0);
            h = h * 31 + s.TramWidth.GetHashCode();
            h = h * 31 + s.Offset.GetHashCode();
            h = h * 31 + s.PassCount * 7 + (int)s.Mode * 13 + (int)s.Direction * 17 + (s.IsEnabled ? 1 : 0);
            h = h * 31 + (s.ReferenceTrackName?.GetHashCode() ?? s.ReferenceBoundaryIndex);
        }
        h = h * 31 + (TramLinesProvider?.Invoke()?.Count ?? 0);
        h = h * 31 + (int)_config.Tram.DisplayMode; // mode filters the tram lines (#111)

        // Flags: re-send the Scene on place/delete. Count + last position (rounded to
        // 0.1 m) catches add/remove/move without per-tick churn.
        var flags = f.Flags;
        h = h * 31 + flags.Count;
        // Name + colour per flag so the Tracks/flag list refreshes on rename/recolour
        // (neither changes count or position).
        foreach (var fl in flags)
        {
            h = h * 31 + (long)(fl.Easting * 10) * 31 + (long)(fl.Northing * 10);
            h = h * 31 + (fl.Name?.GetHashCode() ?? 0);
            h = h * 31 + (fl.ColorHex?.GetHashCode() ?? 0);
        }

        // Followed offset line: re-send the Scene when the pass changes. The list
        // is replaced (not mutated) per pass, so count + first-point (rounded to
        // 0.1 m to avoid float jitter) detects the shift without per-tick churn.
        var dl = _state.Guidance.DisplayLine;
        if (dl is { Count: > 0 })
        {
            h = h * 31 + dl.Count;
            var p0 = dl[0];
            h = h * 31 + (long)System.Math.Round(p0.Easting * 10);
            h = h * 31 + (long)System.Math.Round(p0.Northing * 10);
        }

        // Extra guidelines: a new list per pass, or when the setting changes.
        var tpass = _state.Guidance.ToolPass;
        h = h * 31 + (tpass is null ? -1 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(tpass));
        var gl = _state.Guidance.GuideLines;
        h = h * 31 + (gl is null ? -1 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(gl));

        // Section layout — re-send on count or a span change (tool/section config).
        int nSec = _sections.NumSections;
        h = h * 31 + nSec;
        var states = _sections.SectionStates;
        for (int i = 0; i < nSec && i < states.Count; i++)
            h = h * 31 + (long)System.Math.Round((states[i].PositionLeft + states[i].PositionRight) * 100);

        // U-turn path: appears/changes per turn (replaced, not mutated).
        var tp = _state.YouTurn.TurnPath;
        if (tp is { Count: > 0 })
        {
            h = h * 31 + tp.Count;
            var p0 = tp[0];
            h = h * 31 + (long)System.Math.Round(p0.Easting * 10);
            h = h * 31 + (long)System.Math.Round(p0.Northing * 10);
        }

        // Recorded path: playing or not (it takes the U-turn path's place), the route in use (a
        // new list per pick, reverse or recording; cleared in place when turned off) and the way
        // to it (a new list per start, cleared in place when the route starts and at stop).
        h = h * 31 + (_state.RecordedPath.IsDrivingRecordedPath ? 1 : 0);
        var route = _state.RecordedPath.RecordedPoints;
        h = h * 31 + (route is null ? -1 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(route) * 31L + route.Count);
        var approach = RecordedPathApproach();
        h = h * 31 + (approach is null ? -1 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(approach) * 31L + approach.Count);

        // Next track: appears when a turn is set up, clears once picked up.
        var nt = _state.YouTurn.NextTrack?.Points;
        if (nt is { Count: > 0 })
        {
            h = h * 31 + nt.Count;
            var p0 = nt[0];
            h = h * 31 + (long)System.Math.Round(p0.Easting * 10);
            h = h * 31 + (long)System.Math.Round(p0.Northing * 10);
        }

        // Imagery: re-send (client reloads /backpic.png) when it toggles or the
        // field's image changes.
        var im = _state.Field.Imagery;
        h = h * 31 + (im is not null ? ImageVersion(im.Path) : 0);
        return h;
    }
}
