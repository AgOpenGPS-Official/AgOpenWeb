// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.Windows.Input;
using AgOpenWeb.Models.Configuration;

using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Interfaces;


using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgOpenWeb.ViewModels;

/// <summary>
/// View-model for the Smart WAS calibration dialog. Subscribes to
/// the calibration service's SnapshotChanged event (which fires on
/// the UDP receive thread) and marshals each update onto the UI
/// thread before mutating INPC properties.
/// </summary>
public partial class SmartWasViewModel : ObservableObject
{
    private const int MIN_SAMPLES_FOR_VALID = 200;

    private readonly ISmartWasCalibrationService _smartWas;
    private readonly IConfigurationService _configService;
    private readonly IUdpCommunicationService _udpService;
    private readonly IAutoSteerService _autoSteerService;
    private readonly IUiDispatcher _dispatcher;

    public SmartWasViewModel(
        ISmartWasCalibrationService smartWas,
        IConfigurationService configService,
        IUdpCommunicationService udpService,
        IAutoSteerService autoSteerService,
        IUiDispatcher dispatcher)
    {
        _smartWas = smartWas;
        _configService = configService;
        _udpService = udpService;
        _autoSteerService = autoSteerService;
        _dispatcher = dispatcher;

        StartCommand = new RelayCommand(() => _smartWas.Start());
        StopCommand = new RelayCommand(() => _smartWas.Stop());
        ResetCommand = new RelayCommand(() => _smartWas.Reset());
        ApplyCommand = new RelayCommand(Apply, () => _hasValidCalibration);

        _smartWas.SnapshotChanged += OnSnapshotChanged;

        // Pull initial state in case samples have already accumulated.
        OnSnapshotChanged(this, _smartWas.GetSnapshot());
    }

    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand ResetCommand { get; }
    public ICommand ApplyCommand { get; }

    // ────────────────────────────────────────────────────────────────────
    // Display properties (set on the UI thread from OnSnapshotChanged)
    // ────────────────────────────────────────────────────────────────────

    private bool _isCollecting;
    public bool IsCollecting
    {
        get => _isCollecting;
        private set => SetProperty(ref _isCollecting, value);
    }

    private int _sampleCount;
    public int SampleCount
    {
        get => _sampleCount;
        private set
        {
            if (SetProperty(ref _sampleCount, value))
            {
                OnPropertyChanged(nameof(SampleCountText));
                OnPropertyChanged(nameof(StatusMessage));
            }
        }
    }

    public string SampleCountText =>
        string.Format(CultureInfo.InvariantCulture, "{0} / {1} min", _sampleCount, MIN_SAMPLES_FOR_VALID);

    private double _mean;
    public double Mean
    {
        get => _mean;
        private set => SetProperty(ref _mean, value);
    }

    private double _median;
    public double Median
    {
        get => _median;
        private set => SetProperty(ref _median, value);
    }

    private double _stdDev;
    public double StdDev
    {
        get => _stdDev;
        private set => SetProperty(ref _stdDev, value);
    }

    private double _recommendedOffsetDegrees;
    public double RecommendedOffsetDegrees
    {
        get => _recommendedOffsetDegrees;
        private set
        {
            if (SetProperty(ref _recommendedOffsetDegrees, value))
                OnPropertyChanged(nameof(RecommendedOffsetCounts));
        }
    }

    public int RecommendedOffsetCounts
    {
        get
        {
            var cpd = _configService.Store.AutoSteer.CountsPerDegree;
            return cpd > 0
                ? (int)Math.Round(_recommendedOffsetDegrees * cpd)
                : 0;
        }
    }

    private double _confidence;
    public double Confidence
    {
        get => _confidence;
        private set => SetProperty(ref _confidence, value);
    }

    private bool _hasValidCalibration;
    public bool HasValidCalibration
    {
        get => _hasValidCalibration;
        private set
        {
            if (SetProperty(ref _hasValidCalibration, value))
                ((RelayCommand)ApplyCommand).NotifyCanExecuteChanged();
        }
    }

    public string StatusMessage
    {
        get
        {
            if (!_isCollecting)
                return _sampleCount > 0
                    ? string.Format(CultureInfo.InvariantCulture, "Stopped — {0} samples", _sampleCount)
                    : "Stopped";

            if (!_autoSteerService.IsEngaged)
                return "Waiting for autosteer engage...";

            if (_sampleCount < MIN_SAMPLES_FOR_VALID)
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "Collecting — need {0} samples, have {1}",
                    MIN_SAMPLES_FOR_VALID, _sampleCount);

            return "Collecting";
        }
    }

    // ────────────────────────────────────────────────────────────────────
    // Snapshot subscription — marshalled to UI thread (PR #320 hazard)
    // ────────────────────────────────────────────────────────────────────

    private void OnSnapshotChanged(object? sender, SmartWasSnapshot snap)
    {
        if (_dispatcher.CheckAccess())
            ApplySnapshot(snap);
        else
            _dispatcher.Post(() => ApplySnapshot(snap));
    }

    // The version of the last snapshot shown: an older one published late is left.
    private long _snapshotVersion;

    private void ApplySnapshot(SmartWasSnapshot snap)
    {
        if (snap.Version < _snapshotVersion) return;
        _snapshotVersion = snap.Version;
        IsCollecting = snap.IsCollecting;
        SampleCount = snap.SampleCount;
        Mean = snap.Mean;
        Median = snap.Median;
        StdDev = snap.StdDev;
        RecommendedOffsetDegrees = snap.RecommendedOffset;
        Confidence = snap.Confidence;
        HasValidCalibration = snap.HasValidCalibration;
        OnPropertyChanged(nameof(StatusMessage));
    }

    // ────────────────────────────────────────────────────────────────────
    // Apply: push offset into config + module + persist + start again with no samples
    // ────────────────────────────────────────────────────────────────────

    // Counts per degree a reading can be turned into counts by: a finite number above 0.
    private static bool UsableScale(double countsPerDegree) =>
        double.IsFinite(countsPerDegree) && countsPerDegree > 0;

    // A WAS zero the setting takes (SettingRules: the AutoSteer panel's range, inside the signed 16-bit number PGN 252
    // carries). The store refuses any other (#1098).
    private static bool FitsPgn(double wasOffset) =>
        SettingRules.Why(SettingRules.For(typeof(AutoSteerConfig), nameof(AutoSteerConfig.WasOffset))!, wasOffset) == null;

    private void Apply()
    {
        var autoSteer = _configService.Store.AutoSteer;
        // A scale that is no number, infinite, 0 or less is no scale: refused before the calibration is taken, so it is
        // still there once the counts per degree are put right.
        double cpdInUse = autoSteer.CountsPerDegree;
        if (!UsableScale(cpdInUse)) return;
        int before = autoSteer.WasOffset;
        // The new zero must be one the setting takes (and so PGN 252 carries). Checked before the calibration is taken
        // with the largest correction a valid one gives, either way, so one refused is still there; the take refuses a
        // set-up whose zero or scale changed since these were read.
        double reach = SmartWasCalibrationService.LargestOffsetDeg * PgnBuilder.SentCountsPerDegree(cpdInUse);
        if (!FitsPgn(before - reach) || !FitsPgn(before + reach)) return;
        // Taken and let go in one step: a second press finds nothing, and one of another set-up is not applied.
        if (!_smartWas.TakeForApply(out var snap)) return;
        // Turned into counts by the set-up the samples were taken in, which the take checked is the one in use, not by
        // a value read before it. Checked again as a guard: the checks above hold for it. The module measured the
        // angles with the counts per degree PGN 252 carries (a whole number, 1 to 255), not the setting as it is, so
        // they are turned back into counts by that one.
        double cpd = snap.CountsPerDegree;
        if (!UsableScale(cpd)) return;
        double after = before + Math.Round(snap.RecommendedOffset * PgnBuilder.SentCountsPerDegree(cpd));
        if (!FitsPgn(after)) return;

        autoSteer.WasOffset = (int)after;
        _configService.Store.MarkChanged();

        // Push PGN 252 with the new WasOffset
        var pgn = AgOpenWeb.Services.AutoSteer.PgnBuilder.BuildSteerSettingsPgn(autoSteer);
        _udpService.SendToModules(pgn);

        // Persist the active vehicle/tool pair so the WAS calibration
        // change lands in the right files when names diverge.
        var store = _configService.Store;
        if (!string.IsNullOrEmpty(store.ActiveVehicleProfileName))
            _configService.SaveProfiles(store.ActiveVehicleProfileName, store.ActiveToolProfileName);
    }
}
