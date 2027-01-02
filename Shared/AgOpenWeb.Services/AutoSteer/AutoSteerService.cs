// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;

// Aliases to disambiguate from colliding namespaces.
using TrackModel = AgOpenWeb.Models.Track.Track;
using TrackInput = AgOpenWeb.Models.Track.TrackGuidanceInput;

namespace AgOpenWeb.Services.AutoSteer;

/// <summary>
/// Zero-copy AutoSteer pipeline service.
/// Coordinates GPS→Parse→Guidance→PGN flow with minimum latency.
/// Single VehicleState instance is updated in place - no allocations per cycle.
/// </summary>
public class AutoSteerService : IAutoSteerService
{
    // Core state - single instance, updated in place
    private VehicleState _state;

    // Dependencies
    private readonly ITrackGuidanceService _guidanceService;
    private readonly IUdpCommunicationService _udpService;
    private readonly IGpsService _gpsService;
    private readonly ConfigurationStore _configStore;
    private ITramLineService? _tramLineService;
    private IToolPositionService? _toolPositionService;
    private ISmartWasCalibrationService? _smartWas;

    // Drift compensation applied to the local coordinates the cycle hands over
    // (ProcessSimulatedPosition). The WGS84 → local conversion happens in the cycle
    // worker against the field's LocalPlane; this service never converts or holds one.
    private double _driftEasting;
    private double _driftNorthing;

    // Current track for guidance (set by MainViewModel)
    private TrackModel? _currentTrack;
    private TrackInput _guidanceInput;

    // Latency tracking (circular buffer for last 10 samples)
    private readonly double[] _latencySamples = new double[10];
    private int _latencySampleIndex;
    private long _cycleCount;
    private long _parseFailures;

    /// <inheritdoc />
    public AgOpenWeb.Services.Gps.GpsSentenceMonitor GpsSentences { get; }

    /// <inheritdoc />
    public AgOpenWeb.Services.Gps.NmeaLineSplitter GpsLines { get; } = new();

    /// <inheritdoc />
    public AgOpenWeb.Models.GPS.GpsSource LastGpsSource { get; private set; }

    /// <inheritdoc />
    public AgOpenWeb.Services.Gps.NmeaEpochAssembler GpsEpochs { get; } = new();

    // Three GPS ports mean up to three receive threads; the parse writes _state and the
    // splitter's tails, so one datagram is processed at a time. Uncontended on a machine
    // with one receiver, which is all of them today.
    private readonly object _gpsIngestLock = new();

    // Service state
    private bool _isEnabled;
    private bool _isEngaged;

    // Config-change → PGN 251/252 emission. The wizard and the
    // AutoSteer config dialog both mutate ConfigStore.AutoSteer (and
    // Tool.IsSteerSwitchEnabled); previously only the dialog's
    // Apply/Reset paths emitted the PGNs. Result: wizard-step writes
    // weren't visible to the module/simulator until the dialog was
    // opened. This service is the single owner of the emit: subscribe
    // to PropertyChanged, debounce, and re-emit both PGNs.
    private readonly Timer _configEmitTimer;
    private int _configEmitDelayMs = 150;
    private bool _configSubscribed;
    private AutoSteerConfig? _subscribedAutoSteer;
    private ToolConfig? _subscribedTool;
    private MachineConfig? _subscribedMachine;
    private VehicleConfig? _subscribedVehicle;

    // PGN 235 (section widths) goes out at start and when a profile is saved or loaded, as
    // AgOpenGPS sends it when the tool settings are saved, and only when it differs from the
    // last one sent: a rate controller asks the operator to accept every change it sees, so
    // neither each edit on the way to a new layout nor a save of other settings may repeat it.
    // Edits apply live, so a layout left unsaved (the panel or the page closed) is in use too:
    // it goes out once the section count and widths have stayed unchanged for a while.
    private byte[]? _lastSectionDimensions;
    private readonly object _sectionDimensionsLock = new();
    private readonly Timer _sectionSettleTimer;
    private int _sectionSettleMs = 10_000;

    // The steer settings (PGN 251/252), the machine config and PGN 247 (vehicle geometry)
    // also go out when the steer module is heard after this long without PGN 253: a module
    // (or the HAT daemon) that started after the app, or restarted, runs what it has, and
    // what was changed while it was away (a Zero WAS with the cable out) was sent to
    // nobody. It gets everything, as at start (#387 for the geometry). The module answers
    // every PGN 254 (10 Hz) with a 253, so 2 s is twenty missed replies: a cable out or a
    // reboot, about when the status bar reports the module gone (hellos every second, 3 s
    // timeout), not Wi-Fi jitter.
    internal const long SteerModuleSilenceMs = 2000;
    private long _lastSteerDataMs = long.MinValue / 2;

    // The machine module keeps PGN 235/236/238 in its flash and works with what it has. One
    // switched on after the app (a first install with an empty flash), or back after a power
    // cut or a Wi-Fi drop, gets them again when its hello reply (PGN 123) is heard after this
    // long without one: hellos go out every second and the status bar calls the module gone
    // after 3 s, so this is a module the operator saw go, not a lost reply.
    internal const long MachineModuleSilenceMs = 3000;
    private long _lastMachineHelloMs = long.MinValue / 2;

    // Start() runs before MainViewModel opens the UDP port, so its baseline went to nobody;
    // the first control tick that finds the port open sends it again.
    private volatile bool _baselinePending;
    /// <summary>Test seam: the clock the silence above is measured on.</summary>
    internal Func<long> TickClock { get; set; } = () => Environment.TickCount64;

    /// <summary>
    /// Test seam: lets tests shorten the debounce so they don't have
    /// to sleep the wall clock to observe coalescing behaviour.
    /// </summary>
    internal int ConfigEmitDebounceMilliseconds
    {
        get => _configEmitDelayMs;
        set => _configEmitDelayMs = value;
    }

    /// <summary>Test seam: how long an unsaved section layout must stay unchanged before PGN 235.</summary>
    internal int SectionSettleMilliseconds
    {
        get => _sectionSettleMs;
        set => _sectionSettleMs = value;
    }

    public event EventHandler<VehicleStateSnapshot>? StateUpdated;
    public event Action<string, int, bool>? HardwareMessageReceived;
    public event Action<byte[]>? RemoteSwitchesReceived;

    public bool IsEnabled => _isEnabled;
    public bool IsEngaged => _isEngaged;
    public bool IsInFreeDriveMode => _state.IsInFreeDriveMode;
    public double FreeDriveSteerAngle => _state.FreeDriveSteerAngle;

    public AutoSteerService(
        ITrackGuidanceService guidanceService,
        IUdpCommunicationService udpService,
        IGpsService gpsService,
        ConfigurationStore configStore,
        ILogger<AutoSteerService>? logger = null)
    {
        _guidanceService = guidanceService;
        _udpService = udpService;
        _gpsService = gpsService;
        _configStore = configStore;
        _logger = logger;
        GpsSentences = new AgOpenWeb.Services.Gps.GpsSentenceMonitor(() => _configStore.Connections.GpsUpdateRate);

        // Initialize state
        _state = new VehicleState();
        _guidanceInput = new TrackInput();

        // Debounce timer: parked Infinite until a PropertyChanged event
        // arms it. Coalesces bursts (Reset-to-Defaults touches many
        // fields in quick succession; we want exactly one PGN emit
        // pair, not one per field).
        _configEmitTimer = new Timer(_ => EmitSteerConfigPgns(),
            state: null,
            dueTime: Timeout.Infinite,
            period: Timeout.Infinite);
        _sectionSettleTimer = new Timer(_ => { if (_isEnabled) SendSectionDimensions(); },
            state: null,
            dueTime: Timeout.Infinite,
            period: Timeout.Infinite);
    }

    /// <summary>
    /// Set the tram line service for real-time wheel detection in PGN 239.
    /// </summary>
    public void SetTramLineService(ITramLineService tramLineService)
    {
        _tramLineService = tramLineService;
    }

    /// <summary>
    /// Set the tool position service: the tram wheels are checked where the tool is (#541).
    /// It is updated by the host control loop; this service only reads it.
    /// </summary>
    public void SetToolPositionService(IToolPositionService toolPositionService)
    {
        _toolPositionService = toolPositionService;
    }

    /// <summary>
    /// Set the Smart WAS calibration service so each PGN 253 sample is
    /// forwarded to its analyzer. Setter-injected to avoid the constructor
    /// cycle (Smart WAS depends on IAutoSteerService).
    /// </summary>
    public void SetSmartWasService(ISmartWasCalibrationService smartWas)
    {
        _smartWas = smartWas;
    }

    public void Start()
    {
        _isEnabled = true;
        _udpService.DataReceived += OnUdpDataReceived;

        // Subscribe before the initial emission so a settings write that
        // races against startup still re-fires through the debounce.
        SubscribeToConfigChanges();

        // Initial baseline: send current ConfigStore.AutoSteer values
        // once so the module / simulator sees them without waiting for
        // the operator to touch a setting. Prevents the "simulator's
        // Steer Switch toggle stays greyed until I open the AutoSteer
        // config dialog" symptom — the simulator reads switch-type from
        // PGN 251 byte 5 and we'd previously never send it on startup.
        EmitSteerConfigPgns();
        SendSectionDimensions();
        _baselinePending = !_udpService.IsConnected;
    }

    /// <summary>The start-up baseline, once the UDP port is open (see <see cref="_baselinePending"/>).</summary>
    private void SendBaselineIfPending()
    {
        if (!_baselinePending || !_udpService.IsConnected) return;
        _baselinePending = false;
        EmitSteerConfigPgns();
        SendSectionDimensions(force: true);
    }

    public void Stop()
    {
        _udpService.DataReceived -= OnUdpDataReceived;
        UnsubscribeFromConfigChanges();
        _sectionSettleTimer.Change(Timeout.Infinite, Timeout.Infinite);
        _isEnabled = false;
        _isEngaged = false;
    }

    private void SubscribeToConfigChanges()
    {
        if (_configSubscribed) return;
        _subscribedAutoSteer = _configStore.AutoSteer;
        _subscribedTool = _configStore.Tool;
        _subscribedAutoSteer.PropertyChanged += OnConfigPropertyChanged;
        _subscribedTool.PropertyChanged += OnConfigPropertyChanged;
        // Machine config (PGN 238 raise/lower/invert/user values, PGN 236 pins): sent the
        // same way, so edits and profile loads reach the machine module (#110).
        _subscribedMachine = _configStore.Machine;
        _subscribedMachine.PropertyChanged += OnConfigPropertyChanged;
        // Vehicle geometry (PGN 247): edits and profile loads reach the modules (#387).
        _subscribedVehicle = _configStore.Vehicle;
        _subscribedVehicle.PropertyChanged += OnConfigPropertyChanged;
        // Section widths (PGN 235): on save or load of a whole profile, not on each edit;
        // an unsaved layout once it has settled. The section count is kept on the store.
        _configStore.ProfileSaved += OnProfileSavedOrLoaded;
        _configStore.ProfileLoaded += OnProfileSavedOrLoaded;
        _configStore.PropertyChanged += OnStorePropertyChanged;
        _configSubscribed = true;
    }

    private void UnsubscribeFromConfigChanges()
    {
        if (!_configSubscribed) return;
        if (_subscribedAutoSteer != null)
            _subscribedAutoSteer.PropertyChanged -= OnConfigPropertyChanged;
        if (_subscribedTool != null)
            _subscribedTool.PropertyChanged -= OnConfigPropertyChanged;
        if (_subscribedMachine != null)
            _subscribedMachine.PropertyChanged -= OnConfigPropertyChanged;
        if (_subscribedVehicle != null)
            _subscribedVehicle.PropertyChanged -= OnConfigPropertyChanged;
        _configStore.ProfileSaved -= OnProfileSavedOrLoaded;
        _configStore.ProfileLoaded -= OnProfileSavedOrLoaded;
        _configStore.PropertyChanged -= OnStorePropertyChanged;
        _configSubscribed = false;
    }

    /// <summary>
    /// PropertyChanged handler for AutoSteer / Tool config. Any change
    /// re-arms the debounce timer; the timer fires the actual PGN
    /// emission once the storm subsides. PGN 251 and 252 are always
    /// emitted as a pair — the cost is two small UDP packets, and
    /// splitting "which PGN does this property belong to" would
    /// duplicate the bit-packing knowledge from <c>PgnBuilder</c>.
    /// </summary>
    private void OnConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _configEmitTimer.Change(_configEmitDelayMs, Timeout.Infinite);
        if (sender is ToolConfig && e.PropertyName == nameof(ToolConfig.SectionWidths))
            _sectionSettleTimer.Change(_sectionSettleMs, Timeout.Infinite);
    }

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConfigurationStore.NumSections))
            _sectionSettleTimer.Change(_sectionSettleMs, Timeout.Infinite);
    }

    private void OnProfileSavedOrLoaded(object? sender, EventArgs e)
    {
        if (!_isEnabled) return;
        _sectionSettleTimer.Change(Timeout.Infinite, Timeout.Infinite);
        SendSectionDimensions();
    }

    private void SendVehicleGeometry() =>
        _udpService.SendToModules(PgnBuilder.BuildVehicleGeometryPgn(_configStore.Vehicle));

    private void EmitSteerConfigPgns()
    {
        if (!_isEnabled) return; // raced past Stop()
        try
        {
            var cfg = _configStore.AutoSteer;
            _udpService.SendToModules(PgnBuilder.BuildSteerConfigPgn(cfg));
            _udpService.SendToModules(PgnBuilder.BuildSteerSettingsPgn(cfg));
            // AgOpenGPS SendSettings / SendRelaySettingsToMachineModule send PGN 238 and 236
            // with 251/252 on start and profile load; these were built but never sent (#110).
            SendMachineConfig();
            SendMachinePinConfig();
            SendVehicleGeometry();
        }
        catch (Exception ex)
        {
            // Don't let an emit failure tear down the timer / service.
            Debug.WriteLine($"[AutoSteerService] PGN emit failed: {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Module Data Reception (PGN 253, 250)
    // ═══════════════════════════════════════════════════════════════════════

    // Latest module data - updated from PGN 253/250
    private SteerModuleData _lastSteerData;
    private SensorModuleData _lastSensorData;
    private double _sensorPercent;

    /// <summary>Latest steer data from module (PGN 253).</summary>
    public SteerModuleData LastSteerData => _lastSteerData;

    private DateTime _lastSteerDataUtc = DateTime.MinValue;
    /// <inheritdoc/>
    public DateTime LastSteerDataUtc => _lastSteerDataUtc;

    // Roll from the steer module's IMU (PGN 253) or an external IMU (PGN 211), calibrated
    // (invert, zero), for fixes whose GPS sentence carries no roll: AgOpenGPS ahrs.imuRoll
    // (#353). Written on the UDP receive thread, read where a fix is published.
    private double _imuRoll;
    private const long NoImuRoll = long.MinValue / 2; // "never", without overflow below (roll and heading)
    private long _imuRollAtMs = NoImuRoll;
    /// <summary>IMU roll or heading older than this is dropped (the module stopped sending it).</summary>
    internal const long ImuRollStaleMs = 1000;

    /// <summary>The roll a fix carries: the sentence's own, else a fresh IMU roll, else 0.</summary>
    private double FixRoll()
    {
        if (_state.RollValid) return _state.Roll;
        return Environment.TickCount64 - Volatile.Read(ref _imuRollAtMs) <= ImuRollStaleMs
            ? Volatile.Read(ref _imuRoll) : 0;
    }

    private void SetImuRoll(double rawRoll)
    {
        NmeaParserServiceFast.ApplyAhrsRollCalibration(ref rawRoll, _configStore);
        Volatile.Write(ref _imuRoll, rawRoll);
        Volatile.Write(ref _imuRollAtMs, Environment.TickCount64);
    }

    // Heading from the same IMUs, for fixes whose sentence has no IMU heading: the heading
    // fusion blends it with fix-to-fix as it does a $PANDA IMU heading (AgOpenGPS
    // ahrs.imuHeading). Same thread and staleness as the roll above.
    private double _imuHeading;
    private long _imuHeadingAtMs = NoImuRoll;

    private bool TryFreshImuHeading(out double headingDegrees)
    {
        headingDegrees = Volatile.Read(ref _imuHeading);
        return Environment.TickCount64 - Volatile.Read(ref _imuHeadingAtMs) <= ImuRollStaleMs;
    }

    private void SetImuHeading(double headingDegrees)
    {
        Volatile.Write(ref _imuHeading, headingDegrees);
        Volatile.Write(ref _imuHeadingAtMs, Environment.TickCount64);
    }

    /// <summary>Latest sensor data from module (PGN 250).</summary>
    public SensorModuleData LastSensorData => _lastSensorData;

    /// <summary>Sensor reading as percentage (0-100).</summary>
    public double SensorPercent => _sensorPercent;

    /// <inheritdoc/>
    public VehicleStateSnapshot? LatestSnapshot => _latestSnapshot;
    private VehicleStateSnapshot? _latestSnapshot;

    /// <summary>
    /// Handle incoming UDP data from steering module.
    /// </summary>
    private void OnUdpDataReceived(object? sender, UdpDataReceivedEventArgs e)
    {
        switch (e.PGN)
        {
            case PgnNumbers.AUTOSTEER_DATA: // 253 - Steer Data from module
                long now = TickClock();
                if (now - Interlocked.Exchange(ref _lastSteerDataMs, now) > SteerModuleSilenceMs)
                    EmitSteerConfigPgns(); // the module is new or back: everything, as at start
                ProcessSteerData(e.Data);
                break;

            case PgnNumbers.HELLO_FROM_MACHINE: // 123 - the machine module answers a hello
                long heard = TickClock();
                if (heard - Interlocked.Exchange(ref _lastMachineHelloMs, heard) > MachineModuleSilenceMs)
                    SendMachineModuleSettings(); // new or back: what it keeps in flash, again
                break;

            case PgnNumbers.SENSOR_DATA: // 250 - Sensor Data from module
                ProcessSensorData(e.Data);
                break;

            case PgnNumbers.IMU_DATA: // 211 - external IMU
                if (PgnBuilder.TryParseImuData(e.Data, out double heading, out double roll))
                {
                    SetImuHeading(heading);
                    SetImuRoll(roll);
                }
                break;

            case PgnNumbers.IMU_DISCONNECT: // 212 - external IMU gone
                if (e.Data.Length > 5 && e.Data[5] == 1)
                {
                    Volatile.Write(ref _imuRollAtMs, NoImuRoll);
                    Volatile.Write(ref _imuHeadingAtMs, NoImuRoll);
                }
                break;

            case PgnNumbers.HARDWARE_MESSAGE: // 221 - text to show on screen
                if (TryParseHardwareMessage(e.Data, out var text, out int seconds, out bool warning))
                    HardwareMessageReceived?.Invoke(text, seconds, warning);
                break;

            case PgnNumbers.SWITCH_CONTROL: // 234 - remote section switches
                // AgOpenGPS takes the 14-byte packet only, bytes 5-12 into mc.ss[1..8].
                if (e.Data.Length == 14)
                {
                    var ss = new byte[9];
                    Buffer.BlockCopy(e.Data, 5, ss, 1, 8);
                    RemoteSwitchesReceived?.Invoke(ss);
                }
                break;
        }
    }

    /// <summary>
    /// PGN 221, as AgOpenGPS reads it: { 0x80, 0x81, 0x7F, 221, length, seconds to show,
    /// colour (0 = warning), text…, CRC }, text = UTF-8 of (length − 2) bytes from byte 7.
    /// </summary>
    public static bool TryParseHardwareMessage(byte[] data, out string text, out int seconds, out bool warning)
    {
        text = ""; seconds = 0; warning = false;
        if (data.Length < 9) return false;
        int n = Math.Min(data[4] - 2, data.Length - 8); // stop before the CRC
        if (n <= 0) return false;
        text = System.Text.Encoding.UTF8.GetString(data, 7, n).TrimEnd('\0');
        seconds = data[5];
        warning = data[6] == 0;
        return text.Length > 0;
    }

    /// <summary>
    /// Process PGN 253 - Steer Data from module.
    /// Contains actual steer angle, switch states, PWM feedback.
    /// </summary>
    private void ProcessSteerData(byte[] data)
    {
        if (!PgnBuilder.TryParseSteerData(data, out var steerData))
            return;

        // Track whether anything UI-relevant changed so we only burn a
        // snapshot allocation + handler dispatch when there's news.
        // The motor calibration wizard's physical-switch gate is the
        // motivating case: without firing StateUpdated here, the gate
        // would only re-evaluate on the next GPS packet, leaving the
        // operator waiting for several ticks after flipping the switch.
        bool switchChanged =
            _lastSteerData.SteerSwitchActive != steerData.SteerSwitchActive ||
            _lastSteerData.WorkSwitchActive != steerData.WorkSwitchActive ||
            _lastSteerData.RemoteButtonPressed != steerData.RemoteButtonPressed;

        _lastSteerData = steerData;
        _lastSteerDataUtc = DateTime.UtcNow;

        // The module let go after Free Drive. In the first second that may be its answer from before Free Drive, the one to it still to come.
        if (_freeDriveAnswerDue && steerData.SteerSwitchActive && !_state.IsInFreeDriveMode
            && Stopwatch.GetElapsedTime(Volatile.Read(ref _freeDriveEndedTicks), FreeDriveTicks()) >= FreeDriveAnswerLimit)
            _freeDriveAnswerDue = false;

        // Update vehicle state with actual angle from WAS
        _state.ActualSteerAngle = steerData.ActualSteerAngle;
        _state.SteerSwitchActive = steerData.SteerSwitchActive;
        _state.WorkSwitchActive = steerData.WorkSwitchActive;
        if (steerData.HasImuRoll) SetImuRoll(steerData.ImuRoll);
        if (steerData.HasImuHeading) SetImuHeading(steerData.ImuHeading);

        // Speed and cross-track error are this service's own receive-thread state (set by
        // ProcessSimulatedPosition and the guidance step), so the gate reads no UI mirror.
        _smartWas?.AddSample(steerData.ActualSteerAngle, _state.Speed, _state.CrossTrackError);

        // A runaway (the wheels turning away from the set point while the motor drives: motor
        // or WAS the wrong way round) takes AutoSteer off at once and says why. Judged only
        // while the module steers for AutoSteer: engaged, not paused, and its motor driving
        // (PWM above 0; the firmware drives 0 whenever it is not steering).
        // What the detector learnt of the steering holds only for the directions and the vehicle
        // it was learnt with. Each listening port hands its datagrams over on its own receive
        // callback, so the detector is taken under a lock; a runaway found takes AutoSteer off
        // there, under the lock, so a reading handled at the same time finds it off and one
        // runaway is one kickout. Telling it (the log, the event) runs after, outside the lock.
        RunawayFound? found = null;
        lock (_runawayLock)
        {
            var steerSetup = _configStore.AutoSteer;
            string vehicle = _configStore.ActiveVehicleProfileName;
            if (steerSetup.InvertMotor != _runawayInvertMotor || steerSetup.InvertWas != _runawayInvertWas
                || !string.Equals(vehicle, _runawayVehicle, StringComparison.Ordinal))
            {
                _runaway.ForgetSteering();
                _runawayInvertMotor = steerSetup.InvertMotor;
                _runawayInvertWas = steerSetup.InvertWas;
                _runawayVehicle = vehicle;
            }
            bool steering = _isEngaged && !_state.IsSteerPaused;
            if (steering && steerData.PwmDisplay > 0)
            {
                if (_runaway.Add(RunawayClockS(),
                        steerData.ActualSteerAngle, _state.SteerAngle, steerData.PwmDisplay))
                {
                    found = new RunawayFound(_runaway.LastActualDeg, _runaway.LastSetPointDeg,
                        _runaway.LastTrace, _runaway.HadSteeredWell,
                        _runaway.HadSteeredWellSeconds, _runaway.HadGapsClosed);
                    Disengage();
                }
            }
            // The motor at rest with AutoSteer on: nothing to judge, but the wheels may have just
            // reached the set point (a gap closed). Off or paused: not the steering's doing.
            else if (steering) _runaway.AddAtRest(RunawayClockS(), steerData.ActualSteerAngle, _state.SteerAngle);
            else _runaway.NotSteering();
        }
        if (found is { } runaway) TellRunaway(runaway);

        if (switchChanged)
        {
            Debug.WriteLine(
                $"[AutoSteer] PGN 253 switch change: SteerSwitchActive={steerData.SteerSwitchActive} " +
                $"WorkSwitchActive={steerData.WorkSwitchActive} " +
                $"Remote={steerData.RemoteButtonPressed} Pwm={steerData.PwmDisplay}");

            // Fire the standard cycle event so UI subscribers (wizard gates,
            // config dialog indicators, chart series) see the new switch
            // state without waiting for the next GPS packet.
            NotifyStateUpdated();
        }
    }

    /// <summary>
    /// Process PGN 250 - Sensor Data from module.
    /// Contains pressure/current sensor readings for kickout.
    /// </summary>
    private void ProcessSensorData(byte[] data)
    {
        if (!PgnBuilder.TryParseSensorData(data, out var sensorData))
            return;

        _lastSensorData = sensorData;

        // Map sensor value (0-255) to percentage (0-100)
        _sensorPercent = sensorData.SensorValue / 255.0 * 100.0;

        // Get config for sensor settings
        var config = _configStore.AutoSteer;

        // Check pressure sensor trip point (hydraulic kickout)
        if (config.PressureSensorEnabled && config.PressureTripPoint > 0)
        {
            if (_sensorPercent >= config.PressureTripPoint)
                Kickout("pressure", config.PressureTripPoint);
        }
        // Check current sensor trip point (motor overload protection)
        else if (config.CurrentSensorEnabled && config.CurrentTripPoint > 0)
        {
            if (_sensorPercent >= config.CurrentTripPoint)
                Kickout("current", config.CurrentTripPoint);
        }
    }

    public event EventHandler<string>? SensorKickout;

    // Every PGN 250 above the trip point lands here; tell the app once, on the kickout itself.
    private void Kickout(string sensor, int tripPoint)
    {
        bool wasEngaged = _isEngaged;
        Disengage();
        if (wasEngaged)
            SensorKickout?.Invoke(this, FormattableString.Invariant(
                $"{sensor} sensor {_sensorPercent:F0}% reached the trip point ({tripPoint}%)"));
    }

    // The runaway detector, and the directions and the vehicle profile it last saw, taken by the
    // PGN 253 receive callbacks one at a time under _runawayLock.
    private readonly object _runawayLock = new();
    private readonly SteerRunawayDetector _runaway = new();
    private bool _runawayInvertMotor, _runawayInvertWas;
    private string? _runawayVehicle;

    /// <summary>A runaway found, taken from the detector under its lock.</summary>
    private readonly record struct RunawayFound(double ActualDeg, double SetPointDeg, string Trace,
        bool HadSteeredWell, double SteeredWellS, int GapsClosed);

    /// <summary>Test seam: the steady clock, in seconds, the runaway detector judges by.</summary>
    internal Func<double> RunawayClockS { get; set; } =
        () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private readonly ILogger<AutoSteerService>? _logger;

    /// <summary>The wheels ran away from the set point and AutoSteer was taken off for it (in
    /// <see cref="ProcessSteerData"/>, as it was found): the reason through the same event as a
    /// sensor kickout (the app shows it). Once the steering has shown it turns the wheels the
    /// right way (<see cref="SteerRunawayDetector.HasSteeredWell"/>) the motor and the WAS are
    /// the right way round, so the message does not send the operator to Invert Motor or Invert
    /// WAS, which would make a real runaway of it. The readings of the last 0.6 s go to the log.</summary>
    private void TellRunaway(RunawayFound runaway)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        _logger?.LogInformation(
            "[AutoSteer] Runaway: the last {Seconds} s, seconds before, wheels/asked in degrees, PWM: {Trace}. "
            + "Before it the wheels were near the set point {WellS} s in all and closed {Gaps} gaps to it "
            + "(steered well: {Well})",
            SteerRunawayDetector.LookBackS.ToString("0.0", ci), runaway.Trace,
            runaway.SteeredWellS.ToString("0.0", ci), runaway.GapsClosed.ToString(ci),
            runaway.HadSteeredWell ? "yes" : "no");
        string at = FormattableString.Invariant(
            $"at {runaway.ActualDeg:F1}°, asked for {runaway.SetPointDeg:F1}°");
        SensorKickout?.Invoke(this, runaway.HadSteeredWell
            ? $"steering runaway: the wheels moved away from the steer angle ({at}). AutoSteer had been steering well, so leave Invert Motor and Invert WAS as they are: look for a bump, a hand on the wheel or a loose wheel angle sensor"
            : $"steering runaway: the wheels turned away from the steer angle ({at}). Check the motor direction and the WAS direction in the steer wizard (Invert Motor, Invert WAS)");
    }

    public void Engage()
    {
        if (_isEnabled)
        {
            // Start the freshness clock now so the first cycle after engaging has the
            // full limit to deliver guidance.
            Volatile.Write(ref _lastGuidanceTicks, Stopwatch.GetTimestamp());
            // The wheels straight until this engagement's own guidance comes, as on a track, which leaves 0 while AutoSteer
            // is off. Contour and a recorded path write no angle then: the last one of the engagement before, a tight turn
            // maybe, was steered to until the next fix, or for a second with no contour line near (#1324).
            if (!_isEngaged) { _state.SteerAngle = 0; _engagedAnew = true; }
            _isEngaged = true;
            _state.IsAutoSteerEngaged = true;
        }
    }

    /// <summary>
    /// How long AutoSteer may stay engaged without a guidance update before steering is
    /// stopped (#169). PGN 254 goes out at 100 Hz from the control loop whether or not
    /// guidance is fresh, so the firmware's own lost-connection watchdog (AIO v4: 100 × 25 ms
    /// without an engaged PGN 254) never trips — AgOpenGPS avoids that by sending PGN 254
    /// once per GPS fix. 1 s ≈ 10 missed fixes at 10 Hz.
    /// </summary>
    public static readonly TimeSpan GuidanceStaleLimit = TimeSpan.FromSeconds(1);

    public event EventHandler? GuidanceLost;

    private long _lastGuidanceTicks;

    /// <summary>
    /// Control-tick check: engaged but no guidance update within <see cref="GuidanceStaleLimit"/>
    /// → disengage here (so the very next PGN 254 carries status 0 and the motor stops, even
    /// if the UI thread is the thing that's stuck) and raise <see cref="GuidanceLost"/> once.
    /// Steering stays off until the operator re-engages. Free Drive has no guidance and is
    /// exempt. Exposed for tests with an explicit clock.
    /// </summary>
    internal bool CheckGuidanceFreshness(long nowTicks)
    {
        if (!_isEngaged || _state.IsInFreeDriveMode) return false;
        long last = Volatile.Read(ref _lastGuidanceTicks);
        if (Stopwatch.GetElapsedTime(last, nowTicks) <= GuidanceStaleLimit) return false;

        _isEngaged = false;
        _state.IsAutoSteerEngaged = false;
        GuidanceLost?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Disengage()
    {
        _isEngaged = false;
        _state.IsAutoSteerEngaged = false;
    }

    public void SetSteerPaused(bool paused) => _state.IsSteerPaused = paused;

    public void SetSimulatorHoldsSteering(bool hold) => _state.SimulatorHoldsSteering = hold;

    private volatile bool _simulatorIsSource;

    public void SetSimulatorIsSource(bool on) => _simulatorIsSource = on;

    // ═══════════════════════════════════════════════════════════════════════
    // Free Drive Mode
    // ═══════════════════════════════════════════════════════════════════════

    public void EnableFreeDrive()
    {
        _state.IsInFreeDriveMode = true;
        _state.FreeDriveSteerAngle = 0;
    }

    /// <summary>How long after Free Drive ended the module's "not steering" may still be from before it answered to it.</summary>
    internal static readonly TimeSpan FreeDriveAnswerLimit = TimeSpan.FromSeconds(1);
    private long _freeDriveEndedTicks; // Stopwatch
    private volatile bool _freeDriveAnswerDue; // from the end of Free Drive until the module says it stopped (ProcessSteerData)

    /// <summary>The time now (Stopwatch ticks) the answers to Free Drive are judged by; the tests move it on.</summary>
    internal Func<long> FreeDriveTicks { get; set; } = Stopwatch.GetTimestamp;

    public bool IsAnsweringFreeDrive => _state.IsInFreeDriveMode || _freeDriveAnswerDue;

    public void DisableFreeDrive()
    {
        if (_state.IsInFreeDriveMode)
        {
            Volatile.Write(ref _freeDriveEndedTicks, FreeDriveTicks());
            _freeDriveAnswerDue = true; // before the mode goes: no moment between the two
        }
        _state.IsInFreeDriveMode = false;
        _state.FreeDriveSteerAngle = 0;
    }

    public void SetFreeDriveAngle(double angleDegrees)
    {
        // Held to the limit either way. It was ±40° (AgOpenGPS's free drive buttons), which the
        // max steer angle test hit before the lock: a lock past 40° measured as 40°.
        const double limit = IAutoSteerService.FreeDriveLimitDeg;
        _state.FreeDriveSteerAngle = Math.Clamp(angleDegrees, -limit, limit);
    }

    /// <summary>
    /// Set GPS drift compensation (offset fix). Applied to local coordinates
    /// before guidance and tool position calculations, so tractor + implement
    /// move together. Values in meters.
    /// </summary>
    public void SetDriftCompensation(double driftEasting, double driftNorthing)
    {
        _driftEasting = driftEasting;
        _driftNorthing = driftNorthing;
    }

    public void SendMachineConfig()
    {
        var config = _configStore.Machine;
        var pgn = PgnBuilder.BuildMachineConfigPgn(config);
        _udpService.SendToModules(pgn);
        // Rate controllers take the hydraulic lift times from it (AgOpenGPS SendPgnToLoop).
        _udpService.SendToLoopback(pgn);
    }

    /// <param name="force">Send even when it is the layout sent last: to a module that was not
    /// there to hear it.</param>
    /// <param name="loopback">Also to AgIO's loopback port, where rate controllers listen.</param>
    private void SendSectionDimensions(bool force = false, bool loopback = true)
    {
        // The settle timer and a profile save can race; one of them sends.
        lock (_sectionDimensionsLock)
        {
            var pgn = PgnBuilder.BuildSectionDimensionsPgn(_configStore.Tool, _configStore.NumSections);
            if (force || _lastSectionDimensions == null || !pgn.AsSpan().SequenceEqual(_lastSectionDimensions))
            {
                _udpService.SendToModules(pgn);
                if (loopback) _udpService.SendToLoopback(pgn);
                _lastSectionDimensions = pgn;
            }
        }
    }

    /// <summary>
    /// What a machine module keeps in its flash (PGN 238 machine config, 236 relay functions,
    /// 235 section widths), for one that is new or back. The rate controllers on the loopback
    /// heard the section widths already; they are not sent there again.
    /// </summary>
    private void SendMachineModuleSettings()
    {
        if (!_isEnabled) return;
        try
        {
            SendMachineConfig();
            SendMachinePinConfig();
            SendSectionDimensions(force: true, loopback: false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AutoSteerService] machine module settings failed: {ex.Message}");
        }
    }

    public void SendMachinePinConfig()
    {
        var config = _configStore.Machine;
        var pgn = PgnBuilder.BuildMachinePinsPgn(config);
        _udpService.SendToModules(pgn);
    }

    public void SetMachineState(ulong sectionBits, bool isInUTurn, byte hydLiftState = 0, bool outOfBounds = false,
        bool toolInHeadland = false)
    {
        _state.SectionStates = sectionBits;
        _state.IsInUTurn = isInUTurn;
        _state.HydLiftState = hydLiftState;
        _state.GeoStopState = outOfBounds ? (byte)1 : (byte)0; // PGN 239 byte 9 (#494)
        _toolInHeadland = toolInHeadland;
    }

    // The tool wholly in the headland: no tram lights (AgOpenGPS OpenGL.Designer.cs zeroes tram.controlByte).
    private bool _toolInHeadland;

    public void SetSectionBits(ulong sectionBits) => _state.SectionStates = sectionBits;

    // How fast the implement's tips go, in tenths of m/s as PGN 229 carries them (bytes 13 and 14): the left
    // tip (the left edge of section 1) in the low byte, the right tip (the right edge of the last section) in the high
    // byte. Written by the control tick in one write and read once, so a PGN 229 built on another thread (the GPS
    // cycle's loopback copy) never pairs one tick's left tip with another's right. Kept out of _state: a receiver's
    // sentence parsed aside while the simulator is the source copies _state and puts the copy back whole, which put
    // back the pair from before a tick written in between.
    private volatile ushort _toolTipSpeedTenths;

    /// <inheritdoc/>
    public void SetToolTipSpeeds(double leftMps, double rightMps)
        => _toolTipSpeedTenths = (ushort)(PgnBuilder.TipSpeedTenths(leftMps) | PgnBuilder.TipSpeedTenths(rightMps) << 8);

    /// <summary>
    /// Set the current track for guidance.
    /// Called by MainViewModel when active track changes.
    /// </summary>
    public void SetCurrentTrack(TrackModel? track)
    {
        _currentTrack = track;
    }

    public void UpdateGuidanceResults(double steerAngle, double crossTrackError)
    {
        Volatile.Write(ref _lastGuidanceTicks, Stopwatch.GetTimestamp());
        _state.CrossTrackError = crossTrackError;

        // Deadzone (AgOpenGPS Position.designer.cs): while steering forward and the wheel
        // is within Deadzone heading of the set angle for longer than Deadzone delay (s),
        // stop updating the steer angle sent in PGN 254, so the motor holds instead of
        // hunting. Off when not engaged, paused or reversing (#110).
        var a = _configStore.AutoSteer;
        bool first = _engagedAnew; // this engagement's first angle is always taken (the one sent until now is straight ahead)
        if (first) { _engagedAnew = steerAngle == 0; _deadZoneSince = null; } // 0 is what is sent already, and what a cycle begun before the engage gives
        bool steering = _state.IsAutoSteerEngaged && !_state.IsSteerPaused && !_isReverse;
        if (steering && !first && a.DeadzoneHeading > 0
            && Math.Abs(steerAngle - _state.ActualSteerAngle) < a.DeadzoneHeading)
        {
            _deadZoneSince ??= Stopwatch.GetTimestamp();
            IsInDeadZone = Stopwatch.GetElapsedTime(_deadZoneSince.Value).TotalSeconds > a.DeadzoneDelay;
        }
        else
        {
            _deadZoneSince = null;
            IsInDeadZone = false;
        }
        if (!IsInDeadZone) _state.SteerAngle = steerAngle;
    }

    private long? _deadZoneSince;
    private volatile bool _engagedAnew; // no angle of this engagement's guidance yet
    private bool _isReverse;

    /// <summary>True while the deadzone is holding the sent steer angle (#110).</summary>
    public bool IsInDeadZone { get; private set; }

    public void SetReverse(bool isReverse) => _isReverse = isReverse;

    /// <summary>
    /// Process incoming GPS buffer — entry point for the zero-copy pipeline.
    /// Called directly from the UDP receive callback.
    ///
    /// Phase B C4: this method does parse-and-return only. Coordinate
    /// conversion, guidance, PGN build, tram detection, notify, and latency
    /// recording all moved to the cycle worker, which calls
    /// <see cref="ProcessSimulatedPosition"/> once per tick with the
    /// cycle-computed coordinates and heading. Pre-C4, those steps ran here
    /// on the receive thread, violating the §0 invariant and emitting PGNs
    /// twice per packet (once here, once from the cycle).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void ProcessGpsBuffer(byte[] buffer, int length)
        => ProcessGpsDatagram(buffer.AsSpan(0, length), AgOpenWeb.Models.GPS.GpsSource.ModulePort);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void ProcessGpsDatagram(ReadOnlySpan<byte> datagram, AgOpenWeb.Models.GPS.GpsSource source)
    {
        if (!_isEnabled) return;

        // PERF-05 #7 (autosteer-RX). Cycle = one GPS datagram parsed.
        // Marker .perf_autosteer shared with TX. Emits [AutoSteerRx-PERF].
        bool perf = AgOpenWeb.Models.Diagnostics.DiagFlags.PerfAutoSteer;
        long perfT0 = perf ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        long perfA0 = perf ? GC.GetAllocatedBytesForCurrentThread() : 0;
        try
        {
            lock (_gpsIngestLock)
            {
                LastGpsSource = source;
                // Each whole line parses directly into VehicleState (zero-copy: the line is a
                // span into the receive buffer unless the splitter had to join it). The parser
                // marks its own parse-timing fields; no BeginNewCycle here because the cycle
                // owns timing now.
                foreach (var line in GpsLines.Lines(datagram, source))
                {
                    // While the simulator is the source, a receiver's sentence is parsed aside
                    // and kept only with a fix: a receiver with none (indoors, a HAT's GPS on
                    // the bench) sends position 0,0 at 10 Hz, which would be the tractor's
                    // position between the simulator's.
                    bool simulatorIsSource = _simulatorIsSource;
                    var probe = simulatorIsSource ? _state : default;
                    bool parsed = simulatorIsSource
                        ? NmeaParserServiceFast.TryParseIntoState(line, ref probe, _configStore, GpsEpochs, out var result)
                        : NmeaParserServiceFast.TryParseIntoState(line, ref _state, _configStore, GpsEpochs, out result);
                    GpsSentences.Record(line, result);
                    if (!parsed)
                    {
                        if (result != AgOpenWeb.Models.GPS.NmeaParseResult.EpochMember) _parseFailures++;
                        continue;
                    }
                    if (simulatorIsSource)
                    {
                        if (probe.FixQuality <= 0) continue;
                        _state = probe;
                    }

                    // A real fix parsed from inbound NMEA: mark the live-GPS gate so the
                    // internal simulator stays mutually exclusive with a live source (it stops,
                    // or can't be turned on). Only with a fix: a receiver with none made the
                    // simulator refuse to start and stop at once (the HAT on the bench,
                    // 2026-11-15). The sim feeds via GpsService.UpdateGpsData and never reaches
                    // this path.
                    if (_state.FixQuality > 0) _gpsService.MarkRealGpsParsed();

                    // Publish the parsed fix to GpsService. This is the sole event the
                    // cycle worker listens to; everything else runs there.
                    PublishGpsData();
                    // No position, no cycle (GpsData.HasPosition): the state's readers get the roll from here.
                    if (_state.FixQuality <= 0) NotifyStateUpdated();
                }
            }
        }
        finally
        {
            if (perf)
            {
                _perfRxTicks += System.Diagnostics.Stopwatch.GetTimestamp() - perfT0;
                _perfRxAllocs += GC.GetAllocatedBytesForCurrentThread() - perfA0;
                _perfRxCount++;
                EmitAutoSteerRxIfWindowElapsed();
            }
        }
    }

    /// <summary>
    /// Process simulated position data (bypass NMEA parsing).
    /// Used by simulator which already has parsed GPS data.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void ProcessSimulatedPosition(double latitude, double longitude, double altitude,
        double headingDegrees, double speedMps, int fixQuality, int satellites, double hdop,
        double easting, double northing, bool measuredBy)
    {
        if (!_isEnabled) return;

        // Mark cycle start
        _state.BeginNewCycle();

        // Set position directly (no parsing needed)
        _state.Latitude = latitude;
        _state.Longitude = longitude;
        _state.Altitude = altitude;
        _state.Heading = headingDegrees;
        _state.HeadingRadians = headingDegrees * Math.PI / 180.0;
        _state.Speed = speedMps;
        _state.FixQuality = fixQuality;
        _state.Satellites = satellites;
        _state.Hdop = hdop;
        _state.Easting = easting;
        _state.Northing = northing;
        _state.GpsValid = true;
        _state.MarkParseEnd(); // Mark parse complete (even though we skipped parsing)

        // Smart WAS keeps the pivot's path to judge its samples straight on: the two numbers of one fix, from this
        // thread, never read back from the state the receive thread would see half written. A place it may not
        // measure by (turned down by the fix checks) is a gap in that path.
        _smartWas?.AddPosition(easting, northing, measuredBy);

        // Calculate guidance if we have an active track
        if (_currentTrack != null && _currentTrack.Points.Count >= 2)
        {
            CalculateGuidance();
        }

        // Detect tram line wheel positions for PGN 239
        UpdateTramState();

        // PGN sends now happen on the host control loop (#313 commit 4 of 11)
        // at 100 Hz, matching the firmware autosteer task cadence. State mutation
        // here still happens at GPS rate; the loop reads the latest state on
        // each tick.
        _state.MarkPgnSent();
        RecordLatency(_state.TotalLatencyMs);

        // Notify UI (creates snapshot copy)
        NotifyStateUpdated();

        _cycleCount++;
    }

    /// <inheritdoc />
    public void SendCorrectedPosition(double latitude, double longitude, double headingDegrees)
    {
        if (!_isEnabled) return;
        var pgn = PgnBuilder.BuildCorrectedPositionPgn(latitude, longitude, headingDegrees);
        _udpService.SendToModules(pgn);
        _udpService.SendToLoopback(pgn);
    }

    public void SendGpsData(GpsData data, bool toLoopback)
    {
        if (!_isEnabled) return;
        bool toTaskController = _udpService.IsTaskControllerHeard;
        if (!toLoopback && !toTaskController) return;
        var pgn = PgnBuilder.BuildGpsDataPgn(data);
        if (toLoopback) _udpService.SendGpsDataToLoopback(pgn);
        if (toTaskController) _udpService.SendToTaskController(pgn);
    }

    /// <summary>
    /// Mirror the parsed VehicleState fields onto a fresh GpsData and fire
    /// GpsService.UpdateGpsData — this is what kicks off the cycle worker.
    /// A fresh instance per packet is required: the event handler hands
    /// the reference to a background Task.Run (the cycle worker), and a
    /// reused instance would race with the next receive-thread mutation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PublishGpsData()
    {
        // No IMU heading in the sentence: a fresh one from the steer module or IMU module.
        bool imuValid = _state.ImuValid;
        double imuHeading = _state.ImuHeading;
        if (!imuValid && TryFreshImuHeading(out double moduleHeading))
        {
            imuValid = true;
            imuHeading = moduleHeading;
        }

        var gpsData = new GpsData
        {
            CurrentPosition = new Position
            {
                Latitude = _state.Latitude,
                Longitude = _state.Longitude,
                Altitude = _state.Altitude,
                Heading = _state.Heading,
                Speed = _state.Speed,
            },
            FixQuality = _state.FixQuality,
            SatellitesInUse = _state.Satellites,
            Hdop = _state.Hdop,
            DifferentialAge = _state.DifferentialAge,
            ImuRoll = FixRoll(),
            ImuPitch = _state.Pitch,
            ImuYawRate = _state.YawRate,
            ImuHeading = imuHeading,
            ImuValid = imuValid,
            HasDualHeading = _state.HasDualHeading,
            SentenceType = _state.SentenceType,
            Timestamp = DateTime.UtcNow,
        };
        _gpsService.UpdateGpsData(gpsData);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void UpdateTramState()
    {
        if (_tramLineService != null && _tramLineService.HasTramLines &&
            _configStore.Tram.DisplayMode != Models.Configuration.TramDisplayMode.Off)
        {
            // The wheels are checked where the tool is, as AgOpenGPS reads its control byte
            // off the pixels under the tool: the tool position service's point and heading
            // (the same ones the sections and the coverage use), not a projection from the
            // pivot. A projection here once ran the hitch length ahead of the tractor instead
            // of behind it, so the lights came on as the tractor crossed a tram, not the
            // implement (#541). Before the first control tick there is no tool position.
            var tool = _toolPositionService;
            _state.TramState = tool != null && tool.HasPosition && !_toolInHeadland
                ? _tramLineService.DetectTramWheels(tool.ToolPosition, tool.ToolHeading, 0.5)
                : (byte)0;
        }
        else
        {
            _state.TramState = 0;
            // AgOpenGPS: turning the tram display off clears the manual overrides.
            if (_tramLineService != null)
                _tramLineService.IsLeftManualOn = _tramLineService.IsRightManualOn = false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CalculateGuidance()
    {
        // Build guidance input from current state
        _guidanceInput.Track = _currentTrack!;
        _guidanceInput.PivotPosition = new Vec3(_state.Easting, _state.Northing, _state.Heading);
        _guidanceInput.SteerPosition = new Vec3(_state.Easting, _state.Northing, _state.Heading);
        _guidanceInput.FixHeading = _state.HeadingRadians;

        // Calculate guidance
        var output = _guidanceService.CalculateGuidance(_guidanceInput);

        // Update state with guidance results
        _state.CrossTrackError = output.DistanceFromLinePivot;
        _state.SteerAngle = output.SteerAngle;
        _state.IsOnTrack = Math.Abs(output.DistanceFromLinePivot) < 1.0; // Within 1 meter
        _state.MarkGuidanceEnd();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SendPgns()
    {
        // Always send PGN 254 - the engage status is a bit in the status byte
        // This keeps the module informed of current position/speed even when not engaged
        var pgn = PgnBuilder.BuildAutoSteerPgn(ref _state);
        SendSteerPgn(pgn);

        // PGN 239 (Machine Data: sections, speed, lift, tram) on the tick it changes, and every
        // KeepaliveTicks while it does not (#802, see SendWhenDue).
        var machine = BuildMachinePgn();
        if (_machineSent.Due(machine)) _udpService.SendToModules(machine);

        // PGN 229 (64-section on/off) goes with every 239 while a field is open, whatever the
        // section count, as AgOpenGPS sends it on every fix with a job started. The ISOBUS task
        // controller (AOG-TaskController) reads the sections from 229 only, so with 16 sections or
        // fewer it got none and an ISOBUS implement never followed AgOpenWeb (#696's harness); it
        // also takes the first 229 for a field opened and switches section control on, so none
        // goes with no field (#1164), and one with every section off when the field closes. The
        // AiO machine firmware doesn't listen for 229; the HAT prefers a fresh 229 over 254 and
        // goes back to 254 a second after the last one.
        // Sent as 239 is: on the tick it changes and every KeepaliveTicks (#802).
        if (_fieldOpen)
        {
            var sections = PgnBuilder.BuildSection64Pgn(ref _state, _toolTipSpeedTenths);
            if (_sections64Sent.Due(sections)) _udpService.SendToModules(sections);
        }
        else
        {
            // No 229 with no field: the first of the next field goes at once.
            _sections64Sent.Forget();
            if (_sectionsOffPending)
            {
                _sectionsOffPending = false;
                _udpService.SendToModules(PgnBuilder.BuildSection64Pgn(0, _toolTipSpeedTenths));
            }
        }
    }

    /// <summary>
    /// Control ticks between two sends of a PGN 239 or 229 that has not changed: 10 ticks, 100 ms at
    /// the 100 Hz loop, the rate AgOpenGPS sends them at (once a fix).
    /// </summary>
    internal const int KeepaliveTicks = 10;

    // The control tick's (SendPgns): what was last sent of PGN 239 and 229.
    private SentPgn _machineSent = new(PgnBuilder.MACHINE_PGN_SIZE);
    private SentPgn _sections64Sent = new(PgnBuilder.SECTIONS_64_PGN_SIZE);

    /// <summary>
    /// When a PGN to the modules goes out (#802): on the tick its bytes change, so a section edge
    /// decided between two fixes reaches the valves within one tick (#311), and every
    /// <see cref="KeepaliveTicks"/> while they do not, so a module's watchdog and one just switched on
    /// hear it at AgOpenGPS's rate. Sent on every tick, 239 and 229 were 200 broadcast packets a second
    /// that changed about 10 times: every board on the network reads each one (an ENC28J60 filters
    /// broadcasts by Ethernet address, not port), and AgOpenGPS's Nano modules overflowed their
    /// receive buffer beside AgOpenWeb and not beside AgOpenGPS.
    /// </summary>
    private struct SentPgn(int size)
    {
        private readonly byte[] _last = new byte[size];
        private int _ticksSince;
        private bool _any;

        /// <summary>True when <paramref name="pgn"/> is to go out on this tick; it is then kept as the last sent.</summary>
        public bool Due(byte[] pgn)
        {
            if (_any && ++_ticksSince < KeepaliveTicks && pgn.AsSpan().SequenceEqual(_last)) return false;
            pgn.AsSpan().CopyTo(_last);
            _ticksSince = 0;
            _any = true;
            return true;
        }

        /// <summary>Nothing counts as sent: the next one goes at once.</summary>
        public void Forget() => _any = false;
    }

    // Written by the host loop (SetFieldOpen, through the GPS pipeline), read by the control tick.
    // The pending flag is set before the open flag clears, so the tick that sees the field closed sees it.
    private volatile bool _fieldOpen;
    private volatile bool _sectionsOffPending;

    /// <summary>
    /// Control ticks (10 ms each) during which a PGN 254 with the same status as the last one sent
    /// is held back after the status changed. The AgOpenGPS reference firmware (AIO v4,
    /// Autosteer.ino) takes the engage from the tablet as an edge: every PGN 254 sets
    /// guidanceStatusChanged = (status != previous status), and its control block reads that flag
    /// only every 25 ms (LOOP_TIME) without clearing it. AgOpenGPS sends PGN 254 once per fix
    /// (10 Hz), so the flag always lasts until the block runs; at our 100 Hz the next, unchanged
    /// packet cleared it after 10 ms and the firmware missed about 60 % of engages (the screen said
    /// steering, the motor never ran; AioV4EngageEdgeTests). Three ticks, 30 ms, outlast one 25 ms
    /// pass. A packet with a different status (a disengage) is never held.
    /// </summary>
    internal const int SteerStatusHoldTicks = 3;

    private byte _lastSentSteerStatus;
    private int _steerStatusHold;

    private void SendSteerPgn(byte[] pgn)
    {
        byte status = pgn[7];
        if (status != _lastSentSteerStatus)
        {
            _lastSentSteerStatus = status;
            _steerStatusHold = SteerStatusHoldTicks;
            _udpService.SendToModules(pgn);
            return;
        }
        if (_steerStatusHold > 0)
        {
            _steerStatusHold--;
            return;
        }
        _udpService.SendToModules(pgn);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte[] BuildMachinePgn() =>
        PgnBuilder.BuildMachinePgn(ref _state,
            uturn: _state.IsInUTurn ? (byte)1 : (byte)0,
            hydLift: _state.HydLiftState,
            tram: _state.TramState,
            geoStop: _state.GeoStopState);

    /// <inheritdoc />
    public void SetFieldOpen(bool open)
    {
        if (open == _fieldOpen) return;
        _sectionsOffPending = !open;
        _fieldOpen = open;
    }

    /// <inheritdoc />
    public void SendLoopbackPgns(bool hasActiveField)
    {
        if (!_isEnabled) return;
        _udpService.SendToLoopback(PgnBuilder.BuildAutoSteerPgn(ref _state));

        // AgOpenGPS sends 239 and 229 only with a job started, and 229 whatever the section
        // count: a rate controller reads sections 1-16 from either.
        if (hasActiveField)
        {
            _udpService.SendToLoopback(BuildMachinePgn());
            _udpService.SendToLoopback(PgnBuilder.BuildSection64Pgn(ref _state, _toolTipSpeedTenths));
        }
    }

    /// <summary>
    /// Build PGN 254, 239 and 229 from the current vehicle state and send what is due.
    /// Called by the host control loop (#313) on every tick (100 Hz). PGN 254 goes on every
    /// tick, so the firmware autosteer task, which also runs at 100 Hz, sees a fresh one every
    /// cycle; PGN 239 and 229 go on the tick they change and every
    /// <see cref="KeepaliveTicks"/> unchanged (#802). Reads <c>_state</c> without locking; concurrent
    /// updates from the GPS pipeline thread may produce a torn read on
    /// individual fields, which the firmware tolerates by acting on
    /// whatever bits it has at its next loop iteration.
    /// </summary>
    public void SendPgnsForControlTick()
    {
        if (!_isEnabled) return;
        // PERF-05 #7 (autosteer-TX). Cycle = one PGN-send tick (outbound
        // steering / config / hello). Emits [AutoSteerTx-PERF].
        bool perf = AgOpenWeb.Models.Diagnostics.DiagFlags.PerfAutoSteer;
        long perfT0 = perf ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        long perfA0 = perf ? GC.GetAllocatedBytesForCurrentThread() : 0;
        try
        {
            SendBaselineIfPending();
            CheckGuidanceFreshness(Stopwatch.GetTimestamp());
            SendPgns();
        }
        finally
        {
            if (perf)
            {
                _perfTxTicks += System.Diagnostics.Stopwatch.GetTimestamp() - perfT0;
                _perfTxAllocs += GC.GetAllocatedBytesForCurrentThread() - perfA0;
                _perfTxCount++;
                EmitAutoSteerTxIfWindowElapsed();
            }
        }
    }

    // PERF-05 #7 accumulators (gated by DiagFlags.PerfAutoSteer).
    private long _perfRxTicks, _perfRxAllocs;
    private int _perfRxCount;
    private DateTime _perfRxWindowStart = DateTime.UtcNow;
    private long _perfTxTicks, _perfTxAllocs;
    private int _perfTxCount;
    private DateTime _perfTxWindowStart = DateTime.UtcNow;

    private void EmitAutoSteerRxIfWindowElapsed()
    {
        var elapsed = (DateTime.UtcNow - _perfRxWindowStart).TotalSeconds;
        if (elapsed < 1.0 || _perfRxCount == 0) return;
        double ticksPerUs = System.Diagnostics.Stopwatch.Frequency / 1_000_000.0;
        Console.WriteLine(
            $"[AutoSteerRx-PERF] cycles={_perfRxCount}"
            + $" us/cycle={(_perfRxTicks / ticksPerUs / _perfRxCount):F1}"
            + $" alloc/cycle={(_perfRxAllocs / _perfRxCount)}B"
            + $" total_us={(long)(_perfRxTicks / ticksPerUs)}"
            + $" total_alloc={_perfRxAllocs}B"
            + $" window={elapsed:F2}s");
        _perfRxTicks = 0; _perfRxAllocs = 0; _perfRxCount = 0;
        _perfRxWindowStart = DateTime.UtcNow;
    }

    private void EmitAutoSteerTxIfWindowElapsed()
    {
        var elapsed = (DateTime.UtcNow - _perfTxWindowStart).TotalSeconds;
        if (elapsed < 1.0 || _perfTxCount == 0) return;
        double ticksPerUs = System.Diagnostics.Stopwatch.Frequency / 1_000_000.0;
        Console.WriteLine(
            $"[AutoSteerTx-PERF] cycles={_perfTxCount}"
            + $" us/cycle={(_perfTxTicks / ticksPerUs / _perfTxCount):F1}"
            + $" alloc/cycle={(_perfTxAllocs / _perfTxCount)}B"
            + $" total_us={(long)(_perfTxTicks / ticksPerUs)}"
            + $" total_alloc={_perfTxAllocs}B"
            + $" window={elapsed:F2}s");
        _perfTxTicks = 0; _perfTxAllocs = 0; _perfTxCount = 0;
        _perfTxWindowStart = DateTime.UtcNow;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RecordLatency(double latencyMs)
    {
        _latencySamples[_latencySampleIndex] = latencyMs;
        _latencySampleIndex = (_latencySampleIndex + 1) % _latencySamples.Length;
    }

    private void NotifyStateUpdated()
    {
        var snapshot = CreateSnapshot();
        _latestSnapshot = snapshot;
        StateUpdated?.Invoke(this, snapshot);
    }

    private VehicleStateSnapshot CreateSnapshot()
    {
        return new VehicleStateSnapshot
        {
            Latitude = _state.Latitude,
            Longitude = _state.Longitude,
            Altitude = _state.Altitude,
            Speed = _state.Speed,
            Heading = _state.Heading,
            FixQuality = _state.FixQuality,
            Satellites = _state.Satellites,
            Hdop = _state.Hdop,
            DifferentialAge = _state.DifferentialAge,
            Roll = FixRoll(),
            Pitch = _state.Pitch,
            YawRate = _state.YawRate,
            Easting = _state.Easting,
            Northing = _state.Northing,
            CrossTrackError = _state.CrossTrackError,
            SteerAngle = _state.SteerAngle,
            DistanceToTurn = _state.DistanceToTurn,
            DistanceToEnd = _state.DistanceToEnd,
            IsOnTrack = _state.IsOnTrack,
            IsAutoSteerEngaged = _state.IsAutoSteerEngaged,
            SectionStates = _state.SectionStates,
            MasterSectionOn = _state.MasterSectionOn,
            TramState = _state.TramState,
            TotalLatencyMs = _state.TotalLatencyMs,
            ParseLatencyMs = _state.ParseLatencyMs,
            GuidanceLatencyMs = _state.GuidanceLatencyMs,
            GpsValid = _state.GpsValid,
            GuidanceValid = _state.GuidanceValid,
            ImuValid = _state.ImuValid
        };
    }

    public AutoSteerLatencyMetrics GetLatencyMetrics()
    {
        double sum = 0;
        double max = 0;
        int count = 0;

        for (int i = 0; i < _latencySamples.Length; i++)
        {
            if (_latencySamples[i] > 0)
            {
                sum += _latencySamples[i];
                if (_latencySamples[i] > max) max = _latencySamples[i];
                count++;
            }
        }

        double avg = count > 0 ? sum / count : 0;
        int lastIndex = (_latencySampleIndex - 1 + _latencySamples.Length) % _latencySamples.Length;

        return new AutoSteerLatencyMetrics
        {
            LastTotalLatencyMs = _latencySamples[lastIndex],
            AvgTotalLatencyMs = avg,
            MaxTotalLatencyMs = max,
            LastParseLatencyMs = _state.ParseLatencyMs,
            LastGuidanceLatencyMs = _state.GuidanceLatencyMs,
            CycleCount = _cycleCount,
            ParseFailures = _parseFailures
        };
    }
}
