// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// Transport adapter — the ONLY file that knows the wire protocol.
//
// Binary WebSocket. Each frame is [u8 type][payload], little-endian, matching
// the server-side WireCodec. The renderer never sees this: it only gets the
// { onScene, onTick, onCoverageInit, onCoverageCells, onStatus } interface and
// plain JS objects (identical shapes to the old SignalR/JSON path), so swapping
// the wire here left the client's scripts untouched. That decoupling is the whole point.

window.RemoteTransport = {
  /**
   * @param {{ onScene?: (scene:object)=>void,
   *           onTick?:  (tick:object)=>void,
   *           onCoverageInit?: (init:object)=>void,
   *           onCoverageCells?: (cells:object)=>void,
   *           onCoverageRuns?: (runs:object)=>void,
   *           onStatusBar?:(status:object)=>void,
   *           onHello?:(clientId:string, features:number)=>void,
   *           onControlState?:(state:object)=>void,
   *           onSound?:(effectId:number)=>void,
   *           onFrame?:()=>void,
   *           onHandled?:(ms:number, isTick:boolean)=>void,
   *           onStatus?:(state:string)=>void }} handlers
   */
  create(handlers) {
    const status = s => handlers.onStatus && handlers.onStatus(s);
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    const url = `${proto}//${location.host}/ws`;
    let ws = null, stopped = false;
    // Quiet-link watchdog. The host sends a Tick ten times a second, so a link that has
    // carried nothing for QUIET_MS is dead even though the socket still looks open (Wi-Fi
    // gone silent, tablet out of range: the close can take minutes to come). The page
    // then shows Disconnected instead of a frozen map that still says Operator and
    // AutoSteer ON (the host's deadman has already stopped the steering), drops the socket
    // and connects again. Armed by the first Tick: a large seed (the coverage snapshot is
    // one frame) can take several seconds to arrive on a slow link.
    // Two stages: after QUIET_WARN_MS the page stops claiming the link (status 'quiet': the
    // role no longer says Operator, since the host's deadman gives the seat away at 1.5 s);
    // after QUIET_MS it gives the socket up and connects again.
    const QUIET_WARN_MS = 800, QUIET_MS = 2500, CONNECT_MS = 30000;
    let lastFrameAt = 0, sawTick = false, quietSaid = false;

    // What the page saw of itself and its link, for the host's log: a bug report dump then
    // says why a screen went quiet (the tab hidden or frozen, its timers stopped by the
    // system: App Nap, sleep; the device offline; a link the page gave up or saw closed).
    // Kept until a link is open, so what ended one link reaches the host on the next. Each
    // says how long ago it happened: the page's clock need not agree with the host's.
    const pageId = Math.random().toString(36).slice(2, 8), loadedAt = Date.now();
    // This tab, the same over its reloads (sessionStorage): sent first on every link. A screen that loses control by
    // accident leaves the work on for a grace, and the host keeps the seat for it alone (#1221).
    const screenId = (() => {
      try {
        let id = sessionStorage.getItem('aowScreen');
        if (!id) { id = Math.random().toString(36).slice(2, 10); sessionStorage.setItem('aowScreen', id); }
        return id;
      } catch (e) { return pageId; }
    })();
    const notes = [];
    let links = 0, watchAt = Date.now(), frozenAt = 0;
    function note(what) {
      notes.push({ at: Date.now(), what });
      if (notes.length > 30) notes.shift();
      flushNotes();
    }
    function flushNotes() {
      if (!ws || ws.readyState !== WebSocket.OPEN) return;
      const now = Date.now();
      while (notes.length) {
        const n = notes.shift(), ago = now - n.at;
        ws.send('diag.page|' + n.what + (ago >= 1000 ? ` (${secs(ago)} ago)` : ''));
      }
    }
    const secs = ms => (ms / 1000).toFixed(1) + ' s';
    document.addEventListener('visibilitychange', () => note(document.hidden ? 'hidden' : 'shown'));
    document.addEventListener('freeze', () => { frozenAt = Date.now(); note('frozen by the browser'); });
    document.addEventListener('resume', () => note('resumed' + (frozenAt ? ` after ${secs(Date.now() - frozenAt)} frozen` : '')));
    window.addEventListener('offline', () => note('the device is offline'));
    window.addEventListener('online', () => note('the device is online'));

    const TYPE = { SCENE: 1, TICK: 2, COVERAGE_INIT: 3, COVERAGE_CELLS: 4, STATUS: 5, CONTROL_STATE: 6, HELLO: 7, CONFIG: 8, PROFILES: 9, WIZARD: 10, NTRIP_PROFILES: 11, FIELD_OPS: 12, AGSHARE: 13, APP_INFO: 14, FIELD_TOOLS: 15, RECORDED_PATH: 16, BOUNDARY: 17, SOUND: 18, PONG: 19, COVERAGE_EDGE: 20, VIEW_PREFS: 21, PROMPT: 22, TOAST: 23, DRIVE_PICK: 24, HW_MSG: 25, VT: 26, VT_IMAGE: 27, NTRIP_MOUNTPOINTS: 28, WEB_CARDS: 29, COVERAGE_RUNS: 30, DIRECTION_MARKS: 31 };
    const td = new TextDecoder();

    function decode(buffer) {
      const dv = new DataView(buffer);
      let o = 0;
      const u8 = () => dv.getUint8(o++);
      const i32 = () => { const v = dv.getInt32(o, true); o += 4; return v; };
      const i64 = () => { const v = Number(dv.getBigInt64(o, true)); o += 8; return v; };
      const f32 = () => { const v = dv.getFloat32(o, true); o += 4; return v; };
      const f64 = () => { const v = dv.getFloat64(o, true); o += 8; return v; };
      const str = () => { const n = i32(); const s = td.decode(new Uint8Array(buffer, o, n)); o += n; return s; };
      const pts = () => { const n = i32(); const a = new Array(n); for (let k = 0; k < n; k++) a[k] = { e: f32(), n: f32() }; return a; };
      const optPts = () => (u8() ? pts() : null);

      switch (u8()) {
        case TYPE.SCENE: {
          const version = i64(), originLat = f64(), originLon = f64();
          const hasField = !!u8(), fieldName = str();
          const bc = i32(); const boundaries = new Array(bc); const boundaryInner = new Array(bc);
          for (let k = 0; k < bc; k++) { boundaryInner[k] = !!u8(); boundaries[k] = pts(); }
          const tc = i32(); const tracks = new Array(tc);
          for (let k = 0; k < tc; k++) {
            const id = str(), name = str(), type = i32(), points = pts();
            tracks[k] = { id, name, type, points };
          }
          const headland = optPts(), guidanceLine = optPts();
          const sc = i32(); const toolSections = new Array(sc);
          for (let k = 0; k < sc; k++) toolSections[k] = { left: f32(), right: f32() };
          const uTurnPath = optPts();
          const nextTrack = optPts();
          const flagCount = i32(); const flags = new Array(flagCount);
          for (let k = 0; k < flagCount; k++) flags[k] = { e: f32(), n: f32(), color: str(), name: str() };
          const imagery = u8()
            ? { minE: f64(), minN: f64(), maxE: f64(), maxN: f64(), version: i64() }
            : null;
          const tlc = i32(); const trackList = new Array(tlc);
          for (let k = 0; k < tlc; k++)
            trackList[k] = { index: i32(), name: str(), type: str(), active: !!u8(), visible: !!u8() };
          const hsc = i32(); const headlandSegs = new Array(hsc);
          for (let k = 0; k < hsc; k++)
            headlandSegs[k] = { index: i32(), name: str(), type: str(), offset: f64(), effective: !!u8(), editLine: pts(), endA: { e: f32(), n: f32() }, endB: { e: f32(), n: f32() } };
          const tsc = i32(); const tramSystems = new Array(tsc);
          for (let k = 0; k < tsc; k++)
            tramSystems[k] = { index: i32(), name: str(), refLabel: str(), width: f64(), mode: i32(), offset: f64(), direction: i32(), passCount: i32(), enabled: !!u8(), isBoundary: !!u8() };
          const tlc2 = i32(); const tramLines = new Array(tlc2);
          for (let k = 0; k < tlc2; k++) tramLines[k] = pts();
          const rpc = i32(); const recordedPaths = new Array(rpc); // #110
          for (let k = 0; k < rpc; k++) recordedPaths[k] = pts();
          const csc = i32(); const contourStrips = new Array(csc);
          for (let k = 0; k < csc; k++) contourStrips[k] = pts();
          const contourRef = optPts(), contourLocked = !!u8();
          const glc = i32(); const guideLines = new Array(glc); // #450
          for (let k = 0; k < glc; k++) guideLines[k] = pts();
          const toolPass = optPts();
          const headlandCanUndo = !!u8(); // #978
          const abPoints = optPts(); // #1292: where the active line's letters go; null: at its two ends
          handlers.onScene && handlers.onScene({
            version, originLat, originLon, fieldName, hasField, boundaries, boundaryInner, tracks,
            headland, guidanceLine, toolSections, uTurnPath, nextTrack, flags, imagery, trackList,
            headlandSegs, tramSystems, tramLines, recordedPaths, contourStrips, contourRef, contourLocked,
            guideLines, toolPass, headlandCanUndo, abPoints,
          });
          break;
        }
        case TYPE.TICK: {
          const sceneVersion = i64();
          const pose = { e: f64(), n: f64(), heading: f32(), speed: f32() };
          const fix = u8();
          const sn = i32(); const sections = new Array(sn);
          for (let k = 0; k < sn; k++) sections[k] = u8(); // ColorCode 0..5 (see SECTION_COLORS)
          const crossTrackError = f32(), guidanceActive = !!u8(), lineLabel = str();
          const atn = str();
          const tool = { e: f64(), n: f64(), heading: f32(), ready: !!u8() };
          // Operational state for the right-nav toolbar.
          const op = {
            autoSteer: !!u8(), autoSteerAvail: !!u8(), contour: !!u8(),
            sectionAuto: !!u8(), sectionManual: !!u8(), youturn: !!u8(),
            turnLeft: !!u8(), distToTrigger: f32(), trackClosed: !!u8(),
          };
          const roll = f32();
          // Bottom-nav field-tools (Phase 8).
          const tools = {
            headlandOn: !!u8(), sectionInHeadland: !!u8(), autoTrack: !!u8(),
            skipRows: u8(), skipMode: u8(), tramMode: u8(),
          };
          const headlandDist = f32(), headlandWarn = !!u8();
          const steerAngleError = f32();
          // Diagnostic-chart scalars (Tools panel charts).
          const chartSetSteer = f32(), chartActualSteer = f32(), chartPwm = f32(), chartImuHeading = f32();
          const hitchE = f64(), hitchN = f64();
          const vehicleSteerAngle = f32();
          const hostMs = f64(); // host monotonic build time — the interp timeline
          op.executing = !!u8(); // #50 — u-turn arc executing (blocks on-screen U-turn/Lateral)
          op.passNumber = i32(); // guidance pass offset (0 = on reference) — reference gate + label
          op.nudgeOffset = f32(); // driver-relative line nudge (m, +right) — AB flyout readout (#93)
          op.refNudgeMoved = f32(); // Ref Nudge panel: track moved since it opened (m, +right) — #489
          op.refNudgePending = !!u8(); // ... and it is not saved yet
          op.smoothOpen = !!u8(); // Smooth Curve panel open on the selected curve (#929)
          op.smoothCount = u8();  // ... and its amount (0 = the curve as saved)
          const hasGoal = !!u8(); const goalE = f64(), goalN = f64();
          const goal = hasGoal ? { e: goalE, n: goalN } : null; // Pure Pursuit target (#95)
          op.reverse = !!u8(); // #125 — vehicle reversing
          op.moduleNotSteering = !!u8(); // #126 — engaged, module reports not steering
          const chartGpsHeading = f32(); // #111 — heading chart, GPS fix-to-fix
          tools.tramLights = u8(); // #451 — bit 0/1 R/L on a tram, 2/3 R/L forced, 4 show
          op.outOfBounds = !!u8(); // #494 — pivot outside the field: red boundary, orange frame
          op.contourAhead = u8();    // contour: 0 clear, 1 the line turns back, 2 runs over sprayed ground, 3 ends
          op.contourAheadM = f32();  // ... that far ahead along the line (m): take over
          handlers.onTick && handlers.onTick({
            sceneVersion, pose, fix, sections, crossTrackError, guidanceActive, lineLabel,
            activeTrackName: atn.length ? atn : null, tool, op, roll, tools,
            headlandDist, headlandWarn, steerAngleError,
            chartSetSteer, chartActualSteer, chartPwm, chartImuHeading,
            hitchE, hitchN, vehicleSteerAngle, hostMs, goal, chartGpsHeading,
          });
          break;
        }
        case TYPE.STATUS: {
          const fixQuality = i32(), fixText = str(), age = f32(), sats = i32();
          const isMetric = !!u8();
          const gpsOk = !!u8(), imuOk = !!u8(), autoSteerOk = !!u8(), machineOk = !!u8();
          const imuIp = str(), autoSteerIp = str(), machineIp = str();
          const gpsConf = !!u8(), imuConf = !!u8(), autoSteerConf = !!u8(), machineConf = !!u8();
          const jobName = str(), workedAreaSqM = f64();
          const lat = f64(), lon = f64(), altitude = f32(), hdop = f32();
          const simEnabled = !!u8(), simSpeedKph = f32(), simSteerAngle = f32(), sim10x = !!u8();
          const actualSteerAngle = f32(), sensorPercent = f32(), setSteerAngle = f32(),
                freeDriveAngle = f32(), steerFreeDrive = !!u8();
          const swCollecting = !!u8(), swSamples = i32(), swMean = f32(), swMedian = f32(),
                swStdDev = f32(), swOffsetDeg = f32(), swConfidence = f32(), swValid = !!u8();
          // Network IO panel (append-only).
          const gpsIp = str(), moduleSubnet = str(), hostIps = str();
          const ntripConnected = !!u8(), ntripStatus = str(), ntripBytes = f64();
          const ntripDestination = str(), ntripUnicast = !!u8(), rtcmBroadcast = !!u8(), ntripEnabled = !!u8();
          const ntripTestStatus = str();
          const simPanelVisible = !!u8();
          const driftEasting = f32(), driftNorthing = f32();
          const unsavedCoveragePrompt = !!u8();
          // Dev diagnostics row (append-only): overlay gate + host control-loop latency (ms).
          const devOverlay = !!u8(), gpsToPgnLatencyMs = f32();
          // GPS source (append-only, #157): incoming sentence + Dual-on-without-dual-heading.
          const gpsSentence = str(), dualHeadingMissing = !!u8();
          // NTRIP RTCM stream (append-only): totals + per-type rows; null with no session.
          let ntripRtcm = null;
          if (u8()) {
            ntripRtcm = { sessionSeconds: f32(), messages: i32(), checksumFailures: i32(), bytesSkipped: i32(),
                          notSent: i32(), unframed: !!u8(), types: [] };
            for (let k = i32(); k > 0; k--)
              ntripRtcm.types.push({ type: i32(), count: i32(), every: f32(), last: f32() });
          }
          // System Data card (append-only): attitude, heading sources (NaN = none), sentence
          // rate + counters, and the latest raw sentences; null before any GPS data.
          let systemData = null;
          if (u8()) {
            systemData = { pitch: f32(), yawRate: f32(), imuHeading: f32(), dualHeading: f32(), fixToFixHeading: f32(),
                           rateHz: f32(), missed: i32(), rejected: i32(), sentences: [] };
            for (let k = u8(); k > 0; k--)
              systemData.sentences.push({ type: str(), text: str(), age: f32() });
            systemData.badChecksum = i32(); systemData.unknownSentence = i32();
            systemData.joinedLines = i32(); systemData.droppedBytes = i32(); systemData.source = str();
            systemData.incompleteEpochs = i32();
          }
          // GPS data lost (append-only): the host's debounced flag.
          const gpsLost = u8(); // 1 nothing heard, 2 a receiver heard with no position
          // ISOBUS task controller (append-only, #312); null while none is heard.
          // reported = the implement's own section states, one boolean per section.
          let isobus = null;
          if (u8()) {
            const sectionControl = !!u8(), sections = u8(), clients = u8();
            const lo = dv.getUint32(o, true), hi = dv.getUint32(o + 4, true); o += 8;
            const reported = [];
            for (let i = 0; i < sections && i < 64; i++)
              reported.push(((i < 32 ? lo >>> i : hi >>> (i - 32)) & 1) === 1);
            isobus = { sectionControl, sections, clients, reported };
          }
          // Field data card (append-only, #321); null with no field open. m² and m.
          let fieldData = null;
          if (u8()) {
            const f64 = () => { const v = dv.getFloat64(o, true); o += 8; return v; };
            fieldData = { boundaryAreaSqM: f64(), actualAreaSqM: f64(), tripAreaSqM: f64(), tripDistanceM: f64() };
          }
          // Network IO: PGN 100 sent (append-only, #337).
          const sendCorrectedPosition = !!u8();
          // Network IO: the subnet the scan came from (append-only, #334).
          const scanReplySubnet = str();
          // NTRIP session (append-only): null without a client. state: 0 Stopped, 1 Connecting,
          // 2 Connected, 3 Streaming, 4 Waiting, 5 GaveUp; lastError: NtripCategory, -1 none.
          let ntripSession = null;
          if (u8()) {
            ntripSession = { usingFallback: !!u8(), mainIsBack: !!u8(), hasFallback: !!u8(), profilePerField: !!u8(),
              state: u8(), lastError: i32(), attempts: i32(), retrySeconds: f32(), notice: str(), profile: str(), service: str() };
          }
          // The data quality sensors (append-only, #922). finding: 0 no data, 1 even, 2 gaps,
          // 3 bursts, 4 in order, 5 out of order, 6 at rate, 7 slow, 8 whole, 9 damaged; nominalHz
          // 0 = not known (7: the rate expected); amount: per cent missing (gaps), the number
          // in the last minute (out of order, damaged).
          const dataQuality = [];
          for (let k = u8(); k > 0; k--)
            dataQuality.push({ name: str(), finding: u8(), faulty: !!u8(), rateHz: f32(), nominalHz: f32(), amount: f32() });
          // The host control loop's delivered rate (append-only): measured Hz, requested Hz, the
          // worst gap between ticks in the last second (ms), and whether it is running but silent.
          // 0 Hz means "not measured yet" unless that last flag says otherwise.
          const controlLoopHz = f32(), controlLoopTargetHz = f32(), controlLoopWorstMs = f32();
          const controlLoopStalled = !!u8();
          handlers.onStatusBar && handlers.onStatusBar({
            fixQuality, fixText, age, sats, isMetric,
            gpsOk, imuOk, autoSteerOk, machineOk, imuIp, autoSteerIp, machineIp,
            gpsConf, imuConf, autoSteerConf, machineConf, jobName, workedAreaSqM,
            lat, lon, altitude, hdop,
            simEnabled, simSpeedKph, simSteerAngle, sim10x,
            actualSteerAngle, sensorPercent, setSteerAngle, freeDriveAngle, steerFreeDrive,
            swCollecting, swSamples, swMean, swMedian, swStdDev, swOffsetDeg, swConfidence, swValid,
            gpsIp, moduleSubnet, hostIps, ntripConnected, ntripStatus, ntripBytes, ntripDestination, ntripUnicast, rtcmBroadcast, ntripEnabled, ntripTestStatus,
            simPanelVisible, driftEasting, driftNorthing, unsavedCoveragePrompt,
            devOverlay, gpsToPgnLatencyMs, gpsSentence, dualHeadingMissing, ntripRtcm, systemData,
            gpsLost, isobus, fieldData, sendCorrectedPosition, scanReplySubnet, ntripSession, dataQuality,
            controlLoopHz, controlLoopTargetHz, controlLoopWorstMs, controlLoopStalled,
          });
          break;
        }
        case TYPE.NTRIP_PROFILES: {
          const pc = i32(); const profiles = new Array(pc);
          for (let k = 0; k < pc; k++) {
            const id = str(), name = str(), casterHost = str(), casterPort = i32(), mountPoint = str();
            const username = str(), password = str(), autoConnect = !!u8(), isDefault = !!u8();
            const ac = i32(); const associatedFields = new Array(ac);
            for (let j = 0; j < ac; j++) associatedFields[j] = str();
            let fallback = null;
            if (u8()) fallback = { host: str(), port: i32(), mount: str(), username: str(), password: str(), autoSwitch: !!u8(), after: i32() };
            profiles[k] = { id, name, casterHost, casterPort, mountPoint, username, password, autoConnect, isDefault, associatedFields, fallback };
          }
          const af = i32(); const availableFields = new Array(af);
          for (let k = 0; k < af; k++) availableFields[k] = str();
          handlers.onNtripProfiles && handlers.onNtripProfiles({ profiles, availableFields });
          break;
        }
        case TYPE.WEB_CARDS: {
          const n = i32(); const cards = new Array(n);
          for (let k = 0; k < n; k++) cards[k] = { name: str(), url: str() };
          handlers.onWebCards && handlers.onWebCards(cards);
          break;
        }
        case TYPE.NTRIP_MOUNTPOINTS: {
          const seq = i32(), forService = str(), status = str();
          const n = i32(); const items = new Array(n);
          for (let k = 0; k < n; k++) items[k] = { mount: str(), name: str(), format: str(), systems: str(), country: str(), km: f32(), needsPosition: !!u8() };
          handlers.onNtripMountpoints && handlers.onNtripMountpoints({ seq, forService, status, items });
          break;
        }
        case TYPE.FIELD_OPS: {
          const fc = i32(); const fields = new Array(fc);
          for (let k = 0; k < fc; k++) fields[k] = { name: str(), hasDistance: !!u8(), distanceKm: f64(), areaHa: f64() };
          const jc = i32(); const jobs = new Array(jc);
          for (let k = 0; k < jc; k++) jobs[k] = { fieldName: str(), taskName: str(), workType: str(), status: i32(), lastOpened: str(), notes: str() };
          const wc = i32(); const workTypes = new Array(wc); for (let k = 0; k < wc; k++) workTypes[k] = str();
          const ic = i32(); const isoFiles = new Array(ic); for (let k = 0; k < ic; k++) isoFiles[k] = str();
          const kc = i32(); const kmlFiles = new Array(kc); for (let k = 0; k < kc; k++) kmlFiles[k] = str();
          const activeField = str();
          handlers.onFieldOps && handlers.onFieldOps({ fields, jobs, workTypes, isoFiles, kmlFiles, activeField });
          break;
        }
        case TYPE.AGSHARE: {
          const serverUrl = str(), apiKey = str(), enabled = !!u8(), status = str(), busy = !!u8();
          const lc = i32(); const localFields = new Array(lc);
          for (let k = 0; k < lc; k++) localFields[k] = { name: str(), hasBoundary: !!u8() };
          const cc = i32(); const cloudFields = new Array(cc);
          for (let k = 0; k < cc; k++) cloudFields[k] = { id: str(), name: str(), areaHa: f64() };
          handlers.onAgShare && handlers.onAgShare({ serverUrl, apiKey, enabled, status, busy, localFields, cloudFields });
          break;
        }
        case TYPE.APP_INFO: {
          const version = str(), gitHash = str(), currentLanguage = str();
          const lc = i32(); const languages = new Array(lc);
          for (let k = 0; k < lc; k++) languages[k] = { code: str(), name: str() };
          const dc = i32(); const directories = new Array(dc);
          for (let k = 0; k < dc; k++) directories[k] = { name: str(), path: str(), exists: !!u8() };
          const hc = i32(); const hotkeys = new Array(hc);
          for (let k = 0; k < hc; k++) hotkeys[k] = { action: str(), key: str(), label: str() };
          const gc = i32(); const logs = new Array(gc);
          for (let k = 0; k < gc; k++) logs[k] = { time: str(), level: i32(), message: str() };
          const bugReportStatus = str(), bugReportSendStatus = str();
          handlers.onAppInfo && handlers.onAppInfo({ version, gitHash, currentLanguage, languages, directories, hotkeys, logs, bugReportStatus, bugReportSendStatus });
          break;
        }
        case TYPE.FIELD_TOOLS: {
          const ic = i32(); const importFields = new Array(ic);
          for (let k = 0; k < ic; k++) importFields[k] = str();
          handlers.onFieldTools && handlers.onFieldTools({ importFields });
          break;
        }
        case TYPE.RECORDED_PATH: {
          const rc = i32(); const recFiles = new Array(rc);
          for (let k = 0; k < rc; k++) recFiles[k] = str();
          const isRecording = !!u8(), isPlaying = !!u8(), hasUnsaved = !!u8();
          const recordedPathInfo = str(), resumeModeLabel = str(), recordedPathName = str();
          const pc = i32(); const recordingPoints = new Array(pc);
          for (let k = 0; k < pc; k++) recordingPoints[k] = f32();
          handlers.onRecordedPath && handlers.onRecordedPath({ recFiles, isRecording, isPlaying, hasUnsaved, recordedPathInfo, resumeModeLabel, recordedPathName, recordingPoints });
          break;
        }
        case TYPE.BOUNDARY: {
          const ic = i32(); const items = new Array(ic);
          for (let k = 0; k < ic; k++) items[k] = { index: i32(), boundaryType: str(), areaHa: f64(), driveThru: !!u8(), hard: !!u8() };
          const selectedIndex = i32(), playerVisible = !!u8(), isRecording = !!u8(), isPaused = !!u8();
          const pointCount = i32(), areaHa = f64(), offsetCm = f64();
          const drawRightSide = !!u8(), drawAtPivot = !!u8(), sectionControlOn = !!u8();
          const pc = i32(); const recordingPoints = new Array(pc);
          for (let k = 0; k < pc; k++) recordingPoints[k] = f32();
          // The recording under way is an obstacle, not the field's boundary (the recorder's title).
          const recordingObstacle = o < dv.byteLength && !!u8();
          handlers.onBoundary && handlers.onBoundary({ items, selectedIndex, playerVisible, isRecording, isPaused, pointCount, areaHa, offsetCm, drawRightSide, drawAtPivot, sectionControlOn, recordingPoints, recordingObstacle });
          break;
        }
        case TYPE.HELLO: {
          const clientId = str(), features = u8(); // features: SwitchedFeature bits (VT 1, web cards 2, AgShare 4)
          handlers.onHello && handlers.onHello(clientId, features);
          break;
        }
        case TYPE.CONFIG: {
          const vehicle = {
            name: str(), type: i32(), hitchType: i32(), hitchLength: f64(),
            threePointHitchLength: f64(), frontHitchLength: f64(), wheelbase: f64(),
            trackWidth: f64(), antennaPivot: f64(), antennaHeight: f64(), antennaOffset: f64(),
            imuPivot: f64(), imuHeight: f64(), imuOffset: f64(),
          };
          const gps = {
            isDualGps: !!u8(), dualHeadingOffset: f64(), dualReverseDistance: f64(),
            autoDualFix: !!u8(), dualSwitchSpeed: f64(), minGpsStep: f64(), fixToFixDistance: f64(),
            headingFusionWeight: f64(), reverseDetection: !!u8(), rtkLostAlarm: !!u8(), rtkLostAction: i32(),
          };
          const roll = { rollZero: f64(), rollFilter: f64(), isRollInvert: !!u8() };
          const rdF64 = () => { const n = i32(), a = new Array(n); for (let k = 0; k < n; k++) a[k] = f64(); return a; };
          const rdI32 = () => { const n = i32(), a = new Array(n); for (let k = 0; k < n; k++) a[k] = i32(); return a; };
          const tool = {
            type: i32(), hitchType: i32(), workingPointFromHitch: f64(), trailingHitchLength: f64(),
            tankTrailingHitchLength: f64(), length: f64(), lookAheadOn: f64(), lookAheadOff: f64(),
            turnOffDelay: f64(), offset: f64(), overlap: f64(), trailingToolToPivotLength: f64(),
            isSectionsNotZones: !!u8(), numSections: i32(), defaultSectionWidth: f64(),
            sectionWidths: rdF64(), zones: i32(), zoneRanges: rdI32(),
            isMultiColoredSections: !!u8(), sectionColors: rdI32(), singleCoverageColor: i32(),
            isSectionOffWhenOut: !!u8(), isHeadlandSectionControl: !!u8(), minCoverage: i32(),
            slowSpeedCutoff: f64(), coverageMargin: f64(),
            isWorkSwitchEnabled: !!u8(), isWorkSwitchActiveLow: !!u8(), isWorkSwitchManualSections: !!u8(),
            isSteerSwitchEnabled: !!u8(), isSteerSwitchManualSections: !!u8(), totalWidth: f64(),
          };
          const uturn = { style: i32(), extension: f64(), smoothing: i32(), radius: f64(), distanceFromBoundary: f64(), maxTurnLength: f64() };
          const tram = { passes: i32(), display: !!u8(), line: i32(), width: f64(), outerInverted: !!u8() };
          const machine = {
            hydraulicLiftEnabled: !!u8(), raiseTime: i32(), lookAhead: f64(), lowerTime: i32(), invertRelay: !!u8(),
            user1: i32(), user2: i32(), user3: i32(), user4: i32(), pinAssignments: rdI32(),
          };
          const display = {
            gridVisible: !!u8(), fieldTextureVisible: !!u8(), fieldTextureMoveable: !!u8(), svennArrowVisible: !!u8(),
            headlandDistanceVisible: !!u8(), lineSmoothEnabled: !!u8(), autoDayNight: !!u8(), hardwareMessagesEnabled: !!u8(),
            extraGuidelines: !!u8(), extraGuidelinesCount: i32(), resolutionLabel: str(),
            uTurnButtonVisible: !!u8(), lateralButtonVisible: !!u8(),
            autoSteerSound: !!u8(), uTurnSound: !!u8(), hydraulicSound: !!u8(), sectionsSound: !!u8(),
            keyboardEnabled: !!u8(), startFullscreen: !!u8(), elevationLogEnabled: !!u8(),
            resolutionMultiplier: f64(), isDayMode: !!u8(), uiScale: i32(), imageryVisible: !!u8(),
            directionMarkersVisible: !!u8(),
          };
          // AutoSteer config — full 9-tab surface (positional, matches WireCodec).
          const autosteer = {
            steerResponseHold: f64(), integralGain: f64(), isStanleyMode: !!u8(),
            stanleyAggressiveness: f64(), stanleyOvershootReduction: f64(),
            wasOffset: i32(), countsPerDegree: f64(), ackermann: i32(), maxSteerAngle: i32(),
            deadzoneHeading: f64(), deadzoneDelay: i32(), speedFactor: f64(), acquireFactor: f64(),
            proportionalGain: i32(), maxPwm: i32(), minPwm: i32(),
            turnSensorEnabled: !!u8(), pressureSensorEnabled: !!u8(), currentSensorEnabled: !!u8(),
            turnSensorCounts: i32(), pressureTripPoint: i32(), currentTripPoint: i32(),
            danfossEnabled: !!u8(), invertWas: !!u8(), invertMotor: !!u8(), invertRelays: !!u8(),
            motorDriver: i32(), adConverter: i32(), imuAxisSwap: i32(), externalEnable: i32(),
            uTurnCompensation: f64(), sideHillCompensation: f64(), steerInReverse: !!u8(),
            manualTurnsEnabled: !!u8(), manualTurnsSpeed: f64(), minSteerSpeed: f64(), maxSteerSpeed: f64(),
            lineWidth: i32(), nudgeDistance: i32(), nextGuidanceTime: f64(), cmPerPixel: i32(),
            lightbarEnabled: !!u8(), steerBarEnabled: !!u8(), guidanceBarOn: !!u8(), refNudgeDistance: i32(),
          };
          handlers.onConfig && handlers.onConfig({ vehicle, gps, roll, tool, uturn, tram, machine, display, autosteer });
          break;
        }
        case TYPE.WIZARD: {
          const stepIndex = i32(), totalSteps = i32(), stepKind = str(), title = str(), description = str();
          const canBack = !!u8(), canNext = !!u8(), canSkip = !!u8(), isLast = !!u8(), validation = str();
          const statusWas = f32(), statusRoll = f32(), statusGps = str(), statusSpeed = f32(),
                statusPwm = i32(), statusConnected = !!u8();
          const hardwareLevel = i32();
          const liveAngle = f32(), liveRoll = f32(), liveError = f32();
          const testPhase = str(), testResult = str(), testProgress = f32(), testActive = !!u8();
          const rtkFixed = !!u8(), fixLabel = str(), diameter = f32();
          const recordHint = str(), canRecord = !!u8();
          const closed = !!u8(); // the host closed the wizard (the screen in control went)
          handlers.onWizard && handlers.onWizard({
            stepIndex, totalSteps, stepKind, title, description,
            canBack, canNext, canSkip, isLast, validation,
            statusWas, statusRoll, statusGps, statusSpeed, statusPwm, statusConnected,
            hardwareLevel, liveAngle, liveRoll, liveError,
            testPhase, testResult, testProgress, testActive, rtkFixed, fixLabel, diameter,
            recordHint, canRecord, closed,
          });
          break;
        }
        case TYPE.PROFILES: {
          const activeVehicle = str(), activeTool = str();
          const rdList = () => { const n = i32(), out = new Array(n); for (let k = 0; k < n; k++) out[k] = { name: str(), preview: str() }; return out; };
          const vehicles = rdList(), tools = rdList();
          handlers.onProfiles && handlers.onProfiles({ activeVehicle, activeTool, vehicles, tools });
          break;
        }
        case TYPE.CONTROL_STATE: {
          const held = !!u8(), holderId = str(), holderName = str();
          handlers.onControlState && handlers.onControlState({ held, holderId, holderName });
          break;
        }
        case TYPE.COVERAGE_INIT: {
          handlers.onCoverageInit && handlers.onCoverageInit({
            cellSize: f64(), originE: f64(), originN: f64(), width: i32(), height: i32(), reset: !!u8(),
          });
          break;
        }
        case TYPE.COVERAGE_CELLS: {
          const n = i32();
          // Flat [cellX, cellY, packedRgb, ...] int32 triples. slice() to get a
          // 4-aligned copy (the payload starts at byte 5, so a direct typed-array
          // view over `buffer` would throw on the alignment requirement).
          const cells = new Int32Array(buffer.slice(o, o + n * 4));
          handlers.onCoverageCells && handlers.onCoverageCells({ cells });
          break;
        }
        case TYPE.COVERAGE_RUNS: {
          // The seed (#1105): flat [cellX, cellY, length, packedRgb, ...] int32 quads, a run of
          // painted cells going east from (cellX, cellY). Copied for alignment, as the cells.
          const n = i32();
          const runs = new Int32Array(buffer.slice(o, o + n * 4));
          handlers.onCoverageRuns && handlers.onCoverageRuns({ runs });
          break;
        }
        case TYPE.SOUND: {
          // One-shot alert: payload is a single SoundEffect id. The host already
          // applied the per-sound config gating; the client just plays it.
          handlers.onSound && handlers.onSound(u8());
          break;
        }
        case TYPE.COVERAGE_EDGE: {
          // Crisp worked-area edge: a set of perimeter polylines (field-local metres).
          const pc = i32(); const polylines = new Array(pc);
          for (let k = 0; k < pc; k++) polylines[k] = pts();
          handlers.onCoverageEdge && handlers.onCoverageEdge(polylines);
          break;
        }
        case TYPE.DIRECTION_MARKS: {
          // The worked area's direction markers from index `from` on, five numbers each: e, n (field-local
          // metres), heading (radians, clockwise from north), the strip's width (metres), its colour (0xRRGGBB).
          const from = i32(), count = i32(), marks = new Float64Array(count * 5);
          for (let k = 0; k < count * 5; k += 5) {
            marks[k] = f32(); marks[k + 1] = f32(); marks[k + 2] = f32(); marks[k + 3] = f32();
            marks[k + 4] = dv.getUint32(o, true); o += 4;
          }
          handlers.onDirectionMarks && handlers.onDirectionMarks(from, marks);
          break;
        }
        case TYPE.PONG: {
          // Link-latency probe reply: echoes the token (client perf.now()) we sent in
          // diag.ping. RTT = now − token, measured on the one client clock.
          const token = str();
          handlers.onPong && handlers.onPong(token);
          break;
        }
        case TYPE.PROMPT: {
          // Host's pending confirm/error dialog (#109). kind 0 = none, 1 = confirm, 2 = error.
          const seq = i32(), kind = u8(), title = str(), message = str();
          const confirmLabel = str(), cancelLabel = str(), checkboxLabel = str(), checkboxChecked = !!u8();
          handlers.onPrompt && handlers.onPrompt({ seq, kind, title, message, confirmLabel, cancelLabel, checkboxLabel, checkboxChecked });
          break;
        }
        case TYPE.HW_MSG: { // module hardware message, PGN 221 (#110)
          const text = str(), seconds = i32(), warning = !!u8();
          handlers.onHardwareMessage && handlers.onHardwareMessage(text, seconds, warning);
          break;
        }
        case TYPE.VT: {
          // Virtual terminal (VT cards): the terminal (255: the link, for all of them), then one
          // JSON message, as the terminal wrote it.
          const t = u8();
          handlers.onVt && handlers.onVt(JSON.parse(str()), t === 255 ? -1 : t);
          break;
        }
        case TYPE.VT_IMAGE: {
          // A VT picture: id, width, height, then RGBA rows (copied: the buffer is the frame's).
          const id = dv.getUint32(o, true); o += 4;
          const w = i32(), h = i32();
          handlers.onVtImage && handlers.onVtImage(id, w, h, new Uint8Array(buffer.slice(o, o + w * h * 4)));
          break;
        }
        case TYPE.TOAST: {
          // One-shot refusal/failure notification (#109).
          handlers.onToast && handlers.onToast(str());
          break;
        }
        case TYPE.DRIVE_PICK: {
          // Drive In found 2+ fields within 0.5 km (#109): name, distance km, area ha.
          const n = i32(); const fields = new Array(n);
          for (let k = 0; k < n; k++) fields[k] = { name: str(), distanceKm: f64(), areaHa: f64() };
          handlers.onDrivePick && handlers.onDrivePick(fields);
          break;
        }
        case TYPE.VIEW_PREFS: {
          // Persisted web-camera view (issue #35): pitch radians + zoom px/m, sent
          // once in the seed. The client restores its last tilt+zoom from this.
          const pitch = f64(); const zoom = f64(); const mode = u8(); // + follow mode (#176)
          handlers.onViewPrefs && handlers.onViewPrefs(pitch, zoom, mode);
          break;
        }
      }
    }

    function connect() {
      status('connecting…');
      const sock = new WebSocket(url);
      ws = sock;
      lastFrameAt = Date.now(); sawTick = false; quietSaid = false;
      sock.binaryType = 'arraybuffer';
      sock.onopen = () => {
        if (ws !== sock) return;
        status('connected');
        links++;
        sock.send('control.screen|' + screenId);
        sock.send(`diag.page|page ${pageId} loaded ${secs(Date.now() - loadedAt)} ago, link ${links}, ${document.hidden ? 'hidden' : 'shown'}`);
        flushNotes();
      };
      sock.onmessage = e => {
        if (ws !== sock) return;
        const gap = Date.now() - lastFrameAt;
        // Over the host's deadman (1.5 s), short of giving the link up: the host may have taken
        // control away though the page never lost the link.
        if (sawTick && gap > 1500) note(`no frame from the host for ${secs(gap)}`);
        lastFrameAt = Date.now();
        if (quietSaid) { quietSaid = false; status('connected'); }
        const t0 = performance.now();
        let isTick = false;
        try {
          isTick = new DataView(e.data).getUint8(0) === TYPE.TICK;
          if (isTick) sawTick = true;
          decode(e.data);
        } catch (err) { /* drop a malformed frame */ }
        // How long the page took over this frame, for the bug report dump (js/alerts.js).
        handlers.onHandled && handlers.onHandled(performance.now() - t0, isTick);
        // Every frame, after it is handled: the page is alive and hearing the host. Unlike a
        // timer, this still runs when the window is minimized or the tab is in the background.
        handlers.onFrame && handlers.onFrame();
      };
      sock.onerror = () => { if (ws === sock) status('error'); };
      sock.onclose = e => {
        if (ws !== sock) return;
        note(`the link closed (code ${e.code}${e.reason ? ', ' + e.reason : ''}${e.wasClean ? '' : ', not cleanly'})`);
        status('disconnected');
        if (!stopped) setTimeout(connect, 1000);
      };
    }

    // Give up on a socket that has gone quiet: forget it (a late close or frame from it is
    // ignored), say so, and connect again.
    function abandon(why, what) {
      const sock = ws;
      ws = null;
      note(what);
      status(why);
      try { sock && sock.close(); } catch (err) { /* already closing */ }
      if (!stopped) setTimeout(connect, 1000);
    }
    setInterval(() => {
      // A timer that ran far later than asked: the system stopped the page. A hidden tab's
      // timers run once a minute at worst (the browser's own throttling), so only longer counts there.
      const now = Date.now(), late = now - watchAt;
      watchAt = now;
      if (late > (document.hidden ? 65000 : 5000))
        note(`its timers stopped for ${secs(late)} (${document.hidden ? 'hidden' : 'shown'}): the system paused the page`);
      if (stopped || !ws) return;
      const quiet = now - lastFrameAt;
      if (ws.readyState === WebSocket.OPEN ? quiet > (sawTick ? QUIET_MS : CONNECT_MS)
          : ws.readyState === WebSocket.CONNECTING && quiet > CONNECT_MS)
        abandon('disconnected', ws.readyState === WebSocket.OPEN
          ? `gave the link up: nothing from the host for ${secs(quiet)}`
          : `gave the link up: not connected after ${secs(quiet)}`);
      else if (ws.readyState === WebSocket.OPEN && sawTick && !quietSaid && quiet > QUIET_WARN_MS) {
        quietSaid = true;
        status('quiet');
      }
    }, 200);

    return {
      start() { stopped = false; connect(); },
      stop() { stopped = true; if (ws) ws.close(); },
      // Client→host command: a short text frame carrying a command id.
      send(cmd) { if (ws && ws.readyState === WebSocket.OPEN) ws.send(cmd); },
    };
  },
};
