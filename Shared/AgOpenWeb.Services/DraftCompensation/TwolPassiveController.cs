// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
// Adapted from Brian's Twol passive controller, commit cce4944fd60676525e8b802750510c757520c188.
using System;

namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>
/// Twol's interval-based implement feedback controller, adapted to AgOpenWeb's
/// implement-GPS input and guidance-line offset contract.
/// </summary>
public sealed class TwolPassiveController
{
    public double OffsetMeters { get; private set; }
    public double FilteredErrorMeters { get; private set; }
    public double ErrorRateMetersPerSecond { get; private set; }
    public string CorrectionReason { get; private set; } = "Waiting";

    private DateTime _lastUpdateUtc = DateTime.MinValue;
    private DateTime _lastCorrectionUtc = DateTime.MinValue;
    private double _errorAtCorrection;

    public void Reset()
    {
        OffsetMeters = FilteredErrorMeters = ErrorRateMetersPerSecond = _errorAtCorrection = 0;
        _lastUpdateUtc = _lastCorrectionUtc = DateTime.MinValue;
        CorrectionReason = "Waiting";
    }

    /// <summary>Update line correction using the Twol interval and early-correction logic.</summary>
    public double Update(DateTime nowUtc, double errorMeters, double previewSeconds,
        double intervalSeconds, double tracking, double motion, double acquire,
        double strength, double maximumOffsetMeters, bool earlyCorrection)
    {
        if (!Finite(errorMeters))
        {
            Reset();
            return 0;
        }

        double dt = _lastUpdateUtc == DateTime.MinValue ? 0 : (nowUtc - _lastUpdateUtc).TotalSeconds;
        if (dt < 0 || dt > 2)
        {
            Reset();
            dt = 0;
        }

        if (_lastUpdateUtc == DateTime.MinValue)
        {
            FilteredErrorMeters = errorMeters;
            _errorAtCorrection = errorMeters;
            _lastCorrectionUtc = nowUtc;
        }
        else if (dt > 0)
        {
            double previous = FilteredErrorMeters;
            FilteredErrorMeters += (errorMeters - FilteredErrorMeters) * dt / (0.25 + dt);
            ErrorRateMetersPerSecond += ((FilteredErrorMeters - previous) / dt
                - ErrorRateMetersPerSecond) * dt / (0.5 + dt);
        }

        _lastUpdateUtc = nowUtc;
        maximumOffsetMeters = Clamp(Finite(maximumOffsetMeters) ? maximumOffsetMeters : 1, 0.1, 3);
        OffsetMeters = Clamp(OffsetMeters, -maximumOffsetMeters, maximumOffsetMeters);
        if (dt <= 0) return OffsetMeters;

        intervalSeconds = Clamp(Finite(intervalSeconds) ? intervalSeconds : 0, 0, 25);
        double elapsed = (nowUtc - _lastCorrectionUtc).TotalSeconds;
        double absoluteError = Math.Abs(FilteredErrorMeters);
        double outwardRate = ErrorRateMetersPerSecond * Math.Sign(FilteredErrorMeters);

        // Remove an offset that is carrying the tool through the line without waiting for the
        // correction interval. Position-derived lateral motion also permits braking without heading.
        double approachSpeed = Clamp(ErrorRateMetersPerSecond, -0.5, 0.5);
        double releaseRate = 0.20 * Clamp(strength, 50, 200) / 100;
        double returnTime = Math.Abs(OffsetMeters) / releaseRate;
        double brakeWindow = returnTime + Clamp(motion, 50, 200) / 100
            + Clamp(Finite(previewSeconds) ? previewSeconds : 0, 0, 2);
        bool approaching = FilteredErrorMeters * approachSpeed < 0 && Math.Abs(approachSpeed) > 0.02;
        bool predictedCrossing = approaching
            && FilteredErrorMeters * (FilteredErrorMeters + approachSpeed * brakeWindow) <= 0;
        bool offsetPastLine = OffsetMeters * FilteredErrorMeters > 0 && absoluteError > 0.02;
        bool release = Math.Abs(OffsetMeters) > 0
            && (offsetPastLine || (OffsetMeters * FilteredErrorMeters < 0 && predictedCrossing));
        if (release)
        {
            OffsetMeters -= Math.Sign(OffsetMeters) * Math.Min(Math.Abs(OffsetMeters), releaseRate * dt);
            CorrectionReason = offsetPastLine ? "Release after crossing" : "Release approaching line";
            return OffsetMeters;
        }

        double minimumWait = Math.Max(0.8, Math.Min(2, intervalSeconds * 0.5));
        bool crossed = FilteredErrorMeters * _errorAtCorrection < 0 && absoluteError > 0.03;
        bool movingAway = outwardRate > 0.02 && absoluteError > Math.Abs(_errorAtCorrection) + 0.03;
        bool stalled = outwardRate >= -0.01 && absoluteError >= Math.Abs(_errorAtCorrection) - 0.02;
        bool early = earlyCorrection && elapsed >= minimumWait && absoluteError > 0.08
            && (crossed || movingAway || stalled);
        if (elapsed < intervalSeconds && !early) return OffsetMeters;

        double trackingGain = Clamp(tracking, 50, 200) / 100;
        double acquireGain = 1 + (Clamp(acquire, 50, 200) / 100 - 1)
            * Clamp((absoluteError - 0.10) / 0.40, 0, 1);
        double lateralSpeed = Clamp(ErrorRateMetersPerSecond, -0.5, 0.5);
        double motionTerm = lateralSpeed * Clamp(motion, 50, 200) / 100;
        double previewTerm = lateralSpeed * Clamp(Finite(previewSeconds) ? previewSeconds : 0, 0, 2);
        double demand = FilteredErrorMeters * trackingGain * acquireGain + motionTerm + previewTerm;
        if (absoluteError < 0.02 && Math.Abs(lateralSpeed) < 0.01) demand = 0;

        double gain = Clamp(absoluteError, 0.2, 0.6);
        double maxStep = 0.20 * Clamp(strength, 50, 200) / 100 * Math.Min(1, elapsed);
        double step = Clamp(-demand * gain * Math.Min(1, elapsed), -maxStep, maxStep);
        OffsetMeters = Clamp(OffsetMeters + step, -maximumOffsetMeters, maximumOffsetMeters);
        _lastCorrectionUtc = nowUtc;
        _errorAtCorrection = FilteredErrorMeters;
        CorrectionReason = early
            ? crossed ? "Crossed line" : movingAway ? "Moving away" : "Not improving"
            : "Interval";
        return OffsetMeters;
    }

    private static double Clamp(double value, double low, double high)
        => Math.Max(low, Math.Min(high, value));

    private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
