// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models;

namespace AgOpenWeb.Services.Interfaces;

/// <summary>
/// Zero-copy AutoSteer pipeline coordinator.
/// Owns the VehicleState and coordinates GPS→Parse→Guidance→PGN flow.
/// Runs synchronously with GPS at 10Hz for minimum latency.
/// </summary>
public interface IAutoSteerService
{
    /// <summary>What the GPS module last sent (raw sentences, rate, missed), for the
    /// System Data card.</summary>
    AgOpenWeb.Services.Gps.GpsSentenceMonitor GpsSentences { get; }

    /// <summary>The line splitter in front of the parser: how many lines a bridge cut
    /// across datagrams, and bytes that belonged to no line (System Data card).</summary>
    AgOpenWeb.Services.Gps.NmeaLineSplitter GpsLines { get; }

    /// <summary>The port the last GPS datagram came in on (Network IO names it).</summary>
    AgOpenWeb.Models.GPS.GpsSource LastGpsSource { get; }

    /// <summary>The epoch assembler for receivers that spread a fix over standard sentences
    /// (GGA/GNS + VTG + HPR/HDT/THS): the learned family and the incomplete-epoch count.</summary>
    AgOpenWeb.Services.Gps.NmeaEpochAssembler GpsEpochs { get; }

    /// <summary>
    /// Event fired when the control cycle completes (for UI updates).
    /// Note: UI should not rely on this for control - it's purely observational.
    /// </summary>
    event EventHandler<VehicleStateSnapshot>? StateUpdated;

    /// <summary>A module sent a text message (PGN 221, e.g. AiO board): text, seconds to
    /// show it, and whether it's a warning (AgOpenGPS: byte 6 == 0 → salmon) (#110).</summary>
    event Action<string, int, bool>? HardwareMessageReceived;

    /// <summary>
    /// PGN 234 (remote section switches) arrived: its switch bytes, indexed as AgOpenGPS
    /// <c>mc.ss</c> (1 = main … 8 = off group 1; 0 unused). Raised on the socket thread.
    /// </summary>
    event Action<byte[]>? RemoteSwitchesReceived;

    /// <summary>
    /// AutoSteer was engaged but guidance stopped updating for longer than
    /// <c>AutoSteerService.GuidanceStaleLimit</c> (GPS input or the pipeline stalled), so the
    /// service stopped steering on its own (#169). Raised once per stall, on the control-loop
    /// thread; the handler should marshal to the UI and take AutoSteer off.
    /// </summary>
    event EventHandler? GuidanceLost;

    /// <summary>
    /// The pressure or current sensor (PGN 250) reached its trip point while AutoSteer was
    /// engaged, or the wheels ran away from the set point (<see cref="AutoSteer.SteerRunawayDetector"/>),
    /// so the service stopped steering. Raised once per kickout, on the UDP receive
    /// thread, with the reason; the handler should marshal to the UI and take AutoSteer off.
    /// </summary>
    event EventHandler<string>? SensorKickout;

    /// <summary>
    /// Whether auto-steer is enabled and processing GPS data.
    /// </summary>
    bool IsEnabled { get; }

    /// <summary>
    /// Whether the vehicle is currently being auto-steered.
    /// </summary>
    bool IsEngaged { get; }

    /// <summary>
    /// Start the AutoSteer service.
    /// </summary>
    void Start();

    /// <summary>
    /// Stop the AutoSteer service.
    /// </summary>
    void Stop();

    /// <summary>
    /// Process incoming GPS data buffer.
    /// This is the entry point for the zero-copy pipeline.
    /// Called directly from UDP receive handler.
    /// </summary>
    /// <param name="buffer">Raw UDP receive buffer (no copy)</param>
    /// <param name="length">Valid bytes in buffer</param>
    void ProcessGpsBuffer(byte[] buffer, int length);

    /// <summary>
    /// As <see cref="ProcessGpsBuffer"/>, for a datagram from any GPS port: every whole line
    /// in it goes through the parser (one line per datagram is the normal case and stays
    /// zero-copy; a bridge that batches or cuts lines is handled by the splitter).
    /// </summary>
    void ProcessGpsDatagram(ReadOnlySpan<byte> datagram, AgOpenWeb.Models.GPS.GpsSource source);

    /// <summary>
    /// Process simulated position data (bypass NMEA parsing).
    /// Used by simulator which already has parsed GPS data.
    /// </summary>
    /// <param name="measuredBy">The place is where the receiver puts the tractor, so Smart WAS may judge its path on it:
    /// false for a fix the fix checks turned down for its quality, HDOP or satellites (the cycle goes on with it) and for
    /// the first one after the Offset Fix or the plane changed; true for one turned down only for its corrections' age
    /// (<c>GpsFixQualityValidator.TurnedDownOnlyForCorrectionsAge</c>).</param>
    void ProcessSimulatedPosition(double latitude, double longitude, double altitude,
        double headingDegrees, double speedMps, int fixQuality, int satellites, double hdop,
        double easting, double northing, bool measuredBy);

    /// <summary>
    /// Send PGN 100 (corrected position) to the module subnet and to AgIO's loopback
    /// port, once per fix, as AgOpenGPS does. Seed monitors and rate controllers use it.
    /// </summary>
    void SendCorrectedPosition(double latitude, double longitude, double headingDegrees);

    /// <summary>
    /// Copy PGN 254 to AgIO's loopback port, and with a field open PGN 239 and 229 too,
    /// once per fix: AgOpenGPS sends every module PGN there, where rate controllers listen
    /// for speed and section states. The modules keep getting theirs from the 100 Hz control
    /// loop; this copy goes at the fix rate, as AgOpenGPS's does.
    /// </summary>
    void SendLoopbackPgns(bool hasActiveField);

    /// <summary>
    /// A field opened or closed (the GPS pipeline's flag). The control loop sends PGN 229 to the
    /// modules only while a field is open, as AgOpenGPS sends it only with a job started, and one with
    /// every section off when it closes: the ISOBUS task controller takes the first 229 for a field
    /// opened and switches section control on (#1164). Any thread.
    /// </summary>
    void SetFieldOpen(bool open);

    /// <summary>
    /// Send PGN 214, the fix as the receiver (or the simulator) gave it: to AgIO's GPS
    /// loopback port when <paramref name="toLoopback"/>, as AgIO does after parsing each
    /// sentence (GPS_Out needs it, #364), and to the ISOBUS task controller while one is heard,
    /// which tells the implements the fix quality from it.
    /// </summary>
    void SendGpsData(GpsData data, bool toLoopback);

    /// <summary>
    /// Update guidance results from external calculation (e.g. ViewModel guidance).
    /// Used so chart data reflects the actual steering behavior.
    /// </summary>
    void UpdateGuidanceResults(double steerAngle, double crossTrackError);

    /// <summary>
    /// Build PGN 254, 239 and 229 from the current vehicle state and send what is due.
    /// Called by the host control loop (#313) on every tick (100 Hz). PGN 254 goes on every
    /// tick, so the firmware autosteer task, which also runs at 100 Hz, sees a fresh one every
    /// cycle; PGN 239 and 229 go on the tick they change and every 10 ticks unchanged (#802).
    /// </summary>
    void SendPgnsForControlTick();

    /// <summary>
    /// Engage auto-steer (start sending steering commands to hardware).
    /// </summary>
    void Engage();

    /// <summary>
    /// Disengage auto-steer (stop sending steering commands).
    /// </summary>
    void Disengage();

    /// <summary>Stop steering this cycle without disengaging: PGN 254 status 0 while
    /// reversing with Steer in reverse off, or while a direction change is unclear (#125).</summary>
    void SetSteerPaused(bool paused);

    /// <summary>The internal simulator is the GPS source and may not steer the module: PGN 254
    /// status stays 0, engaged or not, so a simulated drive does not move the real steering
    /// of a module on the network. Free Drive still does.</summary>
    void SetSimulatorHoldsSteering(bool hold);

    /// <summary>The internal simulator is the chosen GPS source: a receiver's sentence without a
    /// fix is left out (it would put the tractor at 0,0 between the simulator's positions), and one
    /// with a fix takes over as before.</summary>
    void SetSimulatorIsSource(bool on);

    /// <summary>Reverse state for the deadzone, which is off in reverse (#110).</summary>
    void SetReverse(bool isReverse);

    /// <summary>True while the deadzone is holding the sent steer angle (#110).</summary>
    bool IsInDeadZone { get; }

    /// <summary>
    /// Get current latency metrics (for diagnostics display).
    /// </summary>
    AutoSteerLatencyMetrics GetLatencyMetrics();

    // ═══════════════════════════════════════════════════════════════════════
    // Free Drive Mode (for config panel testing)
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Whether free drive (test) mode is active.
    /// When true, PGN 254 uses FreeDriveSteerAngle instead of guidance angle.
    /// </summary>
    bool IsInFreeDriveMode { get; }

    /// <summary>
    /// Whether the module's "steering" may be its answer to Free Drive: while that is on, and for a second after it ended,
    /// as the last answer is read after the end. It is no one's press of the steer switch or button.
    /// </summary>
    bool IsAnsweringFreeDrive { get; }

    /// <summary>
    /// Current free drive steer angle in degrees (within ±<see cref="FreeDriveLimitDeg"/>).
    /// </summary>
    double FreeDriveSteerAngle { get; }

    /// <summary>
    /// Enable free drive mode for motor testing.
    /// Overrides guidance with manual steer angle control.
    /// </summary>
    void EnableFreeDrive();

    /// <summary>
    /// Disable free drive mode and return to normal operation.
    /// </summary>
    void DisableFreeDrive();

    /// <summary>
    /// The most a free drive command asks for, in degrees, either way: past any tractor's lock,
    /// so the max steer angle test, which commands this and reads where the wheels stop, reads
    /// the lock (±40° read a 38° lock, 42° as the left side reports it, as 40°). The operator's
    /// own free drive is held to the vehicle's max steer angle by its view model.
    /// </summary>
    const double FreeDriveLimitDeg = 60;

    /// <summary>
    /// Set the free drive steer angle.
    /// Only effective when IsInFreeDriveMode is true.
    /// </summary>
    /// <param name="angleDegrees">Target steer angle, held within ±<see cref="FreeDriveLimitDeg"/></param>
    void SetFreeDriveAngle(double angleDegrees);

    /// <summary>
    /// Set GPS drift compensation (offset fix). Applied to local coordinates
    /// before guidance/tool calculations so tractor + implement move together.
    /// </summary>
    void SetDriftCompensation(double driftEasting, double driftNorthing);

    /// <summary>
    /// Send PGN 238 (Machine Config) to machine module.
    /// Contains hydraulic lift timing, relay invert, and user values.
    /// </summary>
    void SendMachineConfig();

    /// <summary>
    /// Send PGN 236 (Machine Pin Config) to machine module.
    /// Contains 24 relay pin function assignments.
    /// </summary>
    void SendMachinePinConfig();

    /// <summary>
    /// Update machine control state sent via PGN 239 (low 16 sections) and,
    /// when more than 16 sections are configured, PGN 229 (all 64 sections).
    /// Called by ViewModel after section control updates.
    /// </summary>
    void SetMachineState(ulong sectionBits, bool isInUTurn, byte hydLiftState = 0, bool outOfBounds = false,
        bool toolInHeadland = false);

    /// <summary>
    /// Update only the section bits carried by PGN 254, 239 and 229. Called by the
    /// host control loop on every tick, right after section control ran, so a section
    /// edge decided between two GPS fixes goes out with that tick's PGNs (#311).
    /// </summary>
    void SetSectionBits(ulong sectionBits);

    /// <summary>
    /// How fast the implement's left and right tips go, m/s, for PGN 229's bytes 13 and 14 (Lspeed, Rspeed), which a
    /// rate controller's turn compensation reads. Called by the host control loop on every tick, after section control
    /// ran (<c>ToolTipSpeeds</c>).
    /// </summary>
    void SetToolTipSpeeds(double leftMps, double rightMps);

    // ═══════════════════════════════════════════════════════════════════════
    // Module Feedback (PGN 253, 250)
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Latest steer data from module (PGN 253).
    /// Contains actual steer angle, switch states, PWM feedback.
    /// </summary>
    SteerModuleData LastSteerData { get; }

    /// <summary>
    /// When <see cref="LastSteerData"/> arrived (UTC); <see cref="DateTime.MinValue"/> before
    /// the first PGN 253. A calibration that reads the module (Zero WAS) checks it is recent:
    /// with the module unplugged the last reading stays, and a zero taken from it is wrong.
    /// </summary>
    DateTime LastSteerDataUtc => DateTime.MinValue;

    /// <summary>
    /// Latest sensor data from module (PGN 250).
    /// Contains pressure/current sensor reading.
    /// </summary>
    SensorModuleData LastSensorData { get; }

    /// <summary>
    /// Sensor reading as percentage (0-100).
    /// Derived from LastSensorData.SensorValue.
    /// </summary>
    double SensorPercent { get; }

    /// <summary>
    /// Latest vehicle state snapshot for UI/wizard consumption.
    /// Null if no state has been produced yet.
    /// </summary>
    VehicleStateSnapshot? LatestSnapshot { get; }
}

/// <summary>
/// Snapshot of VehicleState for UI consumption.
/// Copied from VehicleState when control cycle completes.
/// UI can hold this reference without affecting control path.
/// </summary>
public readonly struct VehicleStateSnapshot
{
    public double Latitude { get; init; }
    public double Longitude { get; init; }
    public double Altitude { get; init; }
    public double Speed { get; init; }
    public double SpeedKmh => Speed * 3.6;
    public double Heading { get; init; }
    public int FixQuality { get; init; }
    public int Satellites { get; init; }
    public double Hdop { get; init; }
    public double DifferentialAge { get; init; }

    public double Roll { get; init; }
    public double Pitch { get; init; }
    public double YawRate { get; init; }

    public double Easting { get; init; }
    public double Northing { get; init; }

    public double CrossTrackError { get; init; }
    public double SteerAngle { get; init; }
    public double DistanceToTurn { get; init; }
    public double DistanceToEnd { get; init; }
    public bool IsOnTrack { get; init; }
    public bool IsAutoSteerEngaged { get; init; }

    public ulong SectionStates { get; init; }
    public bool MasterSectionOn { get; init; }

    public byte TramState { get; init; }

    public double TotalLatencyMs { get; init; }
    public double ParseLatencyMs { get; init; }
    public double GuidanceLatencyMs { get; init; }

    public bool GpsValid { get; init; }
    public bool GuidanceValid { get; init; }
    public bool ImuValid { get; init; }
    public bool IsRtkFix => FixQuality >= 4;
}

/// <summary>
/// Latency metrics for diagnostics.
/// </summary>
public readonly struct AutoSteerLatencyMetrics
{
    /// <summary>Last cycle total latency (GPS receive to PGN send) in milliseconds.</summary>
    public double LastTotalLatencyMs { get; init; }

    /// <summary>Average total latency over last 10 cycles.</summary>
    public double AvgTotalLatencyMs { get; init; }

    /// <summary>Maximum total latency over last 10 cycles.</summary>
    public double MaxTotalLatencyMs { get; init; }

    /// <summary>Last parse latency in milliseconds.</summary>
    public double LastParseLatencyMs { get; init; }

    /// <summary>Last guidance calculation latency in milliseconds.</summary>
    public double LastGuidanceLatencyMs { get; init; }

    /// <summary>Number of cycles processed.</summary>
    public long CycleCount { get; init; }

    /// <summary>Number of parse failures.</summary>
    public long ParseFailures { get; init; }
}
