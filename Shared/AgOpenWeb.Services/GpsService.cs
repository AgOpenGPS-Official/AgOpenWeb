// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services;

/// <summary>
/// Implementation of GPS service for data processing
/// </summary>
public class GpsService : IGpsService
{
    public event EventHandler<GpsData>? GpsDataUpdated;

    public GpsData CurrentData { get; private set; } = new();

    public bool IsConnected { get; private set; }

    private DateTime _lastGpsDataReceived = DateTime.MinValue;
    private long _lastPositionTicks = long.MinValue; // the last position by the monotonic clock: a clock set back never makes it newer
    private DateTime _lastImuDataReceived = DateTime.MinValue;
    private const int GPS_TIMEOUT_MS = 300; // 10Hz data = 100ms cycle, allow 300ms
    private const int IMU_TIMEOUT_MS = 300; // 10Hz data = 100ms cycle, allow 300ms

    // Real-GPS-live gate: stamped ONLY on a successful parse of inbound NMEA
    // (AutoSteerService.ProcessGpsBuffer). The internal simulator feeds via
    // UpdateGpsData and never parses, so this signal is real-source-only — used
    // to keep the sim and a live GPS source mutually exclusive.
    private DateTime _lastRealGpsParseTime = DateTime.MinValue;
    private const int GPS_LIVE_TIMEOUT_MS = 2000; // wider than GPS_TIMEOUT_MS so the gate doesn't flap on a dropped packet

    public void Start()
    {
        IsConnected = true;
    }

    public void Stop()
    {
        IsConnected = false;
    }

    /// <summary>
    /// Mark that a real GPS fix was just parsed from inbound NMEA (real source
    /// only — the simulator never reaches this path). Drives <see cref="IsGpsLive"/>.
    /// </summary>
    public void MarkRealGpsParsed() => _lastRealGpsParseTime = Clock.Current.Now;

    private DateTime _lastWithoutPosition = DateTime.MinValue; // written as _lastGpsDataReceived is

    /// <inheritdoc/>
    public bool HasNoPosition => !CurrentData.HasPosition // the newest reading, whatever a cycle applied late says
        && (Clock.Current.Now - _lastWithoutPosition).TotalMilliseconds < GPS_LIVE_TIMEOUT_MS;

    /// <inheritdoc/>
    public string WhyNoFix(string otherwise) =>
        HasNoPosition ? "the receiver has no position (it sees no satellites: look at its antenna)" : otherwise;

    /// <summary>
    /// True when real (parsed-from-NMEA) GPS data has arrived recently. Used to
    /// gate the internal simulator so the two can't drive the pipeline at once.
    /// </summary>
    public bool IsGpsLive =>
        (Clock.Current.Now - _lastRealGpsParseTime).TotalMilliseconds < GPS_LIVE_TIMEOUT_MS;

    public void ProcessNmeaSentence(string sentence)
    {
        if (string.IsNullOrWhiteSpace(sentence))
            return;

        // Called by the parser after a sentence is parsed.
        // Just trigger event notification
        GpsDataUpdated?.Invoke(this, CurrentData);
    }

    /// <summary>
    /// Update GPS data directly (called by NMEA parser).
    /// Stores the raw antenna position. Antenna-to-pivot transform is
    /// applied by GpsPipelineService.ProcessCycle (step 1b) so it lives
    /// in one place and runs consistently — the previous transform here
    /// was skipped on (0,0) ticks (sim sitting at field origin) but ran
    /// once N became non-zero, producing a discontinuous antenna offset
    /// that the heading fusion read as a 90° east jump on the very first
    /// non-zero-speed tick. (See diag in /tmp/flip.log.)
    /// </summary>
    public void UpdateGpsData(GpsData newData)
    {
        CurrentData = newData;
        // With no position in it, it is no fix: "GPS data lost" comes as with nothing heard.
        if (newData.HasPosition)
        {
            _lastGpsDataReceived = Clock.Current.Now;
            Interlocked.Exchange(ref _lastPositionTicks, Clock.Current.GetTimestamp());
        }
        else _lastWithoutPosition = Clock.Current.Now;
        IsConnected = newData.IsValid;
        GpsDataUpdated?.Invoke(this, CurrentData);
    }

    /// <summary>
    /// Update IMU data timestamp (called when IMU data received)
    /// </summary>
    public void UpdateImuData()
    {
        _lastImuDataReceived = Clock.Current.Now;
    }

    /// <summary>
    /// Check if GPS data is flowing (10Hz expected)
    /// </summary>
    public void MarkGpsReceived()
    {
        _lastGpsDataReceived = Clock.Current.Now;
        IsConnected = true;
    }

    /// <inheritdoc/>
    public bool IsPositionStale => Interlocked.Read(ref _lastPositionTicks) is var last
        && (last == long.MinValue
            || Clock.Current.ElapsedSeconds(last, Clock.Current.GetTimestamp()) > AutoSteer.AutoSteerService.GuidanceStaleLimit.TotalSeconds);

    public bool IsGpsDataOk()
    {
        bool ok = (Clock.Current.Now - _lastGpsDataReceived).TotalMilliseconds < GPS_TIMEOUT_MS;

        if (!ok && IsConnected)
        {
            IsConnected = false;
        }

        return ok;
    }

    /// <summary>
    /// Check if IMU data is flowing (10Hz expected)
    /// </summary>
    public bool IsImuDataOk()
    {
        return (Clock.Current.Now - _lastImuDataReceived).TotalMilliseconds < IMU_TIMEOUT_MS;
    }
}