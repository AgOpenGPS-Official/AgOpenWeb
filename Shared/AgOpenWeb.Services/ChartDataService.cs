// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services;

/// <summary>
/// Collects real-time data from AutoSteerService state updates
/// and stores rolling time-series for diagnostic chart display.
/// </summary>
public class ChartDataService : IChartDataService
{
    private readonly IAutoSteerService _autoSteerService;
    private long _startTimestamp = Clock.Current.GetTimestamp();
    private bool _isRunning;

    // Colors: ARGB uint values -- saturated for visibility on both light and dark bg
    private const uint ColorOrangeRed = 0xFFE05020;   // Steer: set angle
    private const uint ColorBlue = 0xFF2080E0;        // Steer: actual angle
    private const uint ColorTeal = 0xFF00A080;        // Steer: PWM
    private const uint ColorRed = 0xFFDD3333;         // Heading: error
    private const uint ColorDarkOrange = 0xFFD07020;  // Heading: IMU
    private const uint ColorDarkCyan = 0xFF0088AA;    // Heading: GPS
    private const uint ColorMagenta = 0xFFC020C0;     // XTE

    public double TimeWindowSeconds { get; set; } = 20.0;
    public bool IsRunning => _isRunning;
    public double CurrentTime => _isRunning
        ? Clock.Current.ElapsedSeconds(_startTimestamp, Clock.Current.GetTimestamp())
        : 0.0;

    // Steer chart series
    public ChartSeries SetSteerAngle { get; }
    public ChartSeries ActualSteerAngle { get; }
    public ChartSeries PwmOutput { get; }

    // Heading chart series
    public ChartSeries HeadingError { get; }
    public ChartSeries ImuHeading { get; }
    public ChartSeries GpsHeading { get; }

    // XTE chart series
    public ChartSeries CrossTrackError { get; }

    public ChartDataService(IAutoSteerService autoSteerService)
    {
        _autoSteerService = autoSteerService;

        SetSteerAngle = new ChartSeries("Set Angle", ColorOrangeRed);
        ActualSteerAngle = new ChartSeries("Actual Angle", ColorBlue);
        PwmOutput = new ChartSeries("PWM", ColorTeal);

        HeadingError = new ChartSeries("Heading Error", ColorRed);
        ImuHeading = new ChartSeries("IMU Heading", ColorDarkOrange);
        GpsHeading = new ChartSeries("GPS Heading", ColorDarkCyan);

        CrossTrackError = new ChartSeries("XTE", ColorMagenta);
    }

    public void Start()
    {
        if (_isRunning) return;
        _isRunning = true;
        // Time starts again at zero: points of a run before are in another time.
        foreach (var series in new[] { SetSteerAngle, ActualSteerAngle, PwmOutput, HeadingError, ImuHeading, GpsHeading, CrossTrackError })
            series.Clear();
        _startTimestamp = Clock.Current.GetTimestamp();
        _autoSteerService.StateUpdated += OnStateUpdated;
    }

    public void Stop()
    {
        if (!_isRunning) return;
        _isRunning = false;
        _autoSteerService.StateUpdated -= OnStateUpdated;
    }

    private void OnStateUpdated(object? sender, VehicleStateSnapshot snapshot)
    {
        double t = Clock.Current.ElapsedSeconds(_startTimestamp, Clock.Current.GetTimestamp());
        double trimTime = t - TimeWindowSeconds - 2.0; // keep 2s extra buffer

        // Steer data
        SetSteerAngle.AddPoint(t, snapshot.SteerAngle);
        ActualSteerAngle.AddPoint(t, _autoSteerService.LastSteerData.ActualSteerAngle);
        PwmOutput.AddPoint(t, _autoSteerService.LastSteerData.PwmDisplay);

        // Heading data
        HeadingError.AddPoint(t, snapshot.CrossTrackError != 0 ? ComputeHeadingError(snapshot) : 0);
        ImuHeading.AddPoint(t, _autoSteerService.LastSteerData.ImuHeading);
        GpsHeading.AddPoint(t, snapshot.Heading);

        // XTE data
        CrossTrackError.AddPoint(t, snapshot.CrossTrackError);

        // Trim old data
        if (trimTime > 0)
        {
            SetSteerAngle.TrimBefore(trimTime);
            ActualSteerAngle.TrimBefore(trimTime);
            PwmOutput.TrimBefore(trimTime);
            HeadingError.TrimBefore(trimTime);
            ImuHeading.TrimBefore(trimTime);
            GpsHeading.TrimBefore(trimTime);
            CrossTrackError.TrimBefore(trimTime);
        }
    }

    /// <summary>
    /// Compute heading error from the guidance state.
    /// The SteerAngle from guidance represents the correction needed,
    /// which serves as a proxy for heading error relative to the track.
    /// </summary>
    private static double ComputeHeadingError(VehicleStateSnapshot snapshot)
    {
        // SteerAngle is the guidance-computed steering correction.
        // When on-track with no heading error, this approaches zero.
        return snapshot.SteerAngle;
    }
}
