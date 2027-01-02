// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

using AgOpenWeb.Services.Interfaces;

using CommunityToolkit.Mvvm.Input;
using AgOpenWeb.Models.Configuration;

namespace AgOpenWeb.ViewModels.Wizards.SteerWizard;

/// <summary>
/// Phase progression for the max-steering-angle measurement step.
/// </summary>
public enum MaxSteeringAnglePhase
{
    /// <summary>Waiting for the operator to start the test.</summary>
    WaitingToStart,

    /// <summary>Driving the wheels to full right lock and reading the plateau.</summary>
    MeasuringRight,

    /// <summary>Driving the wheels to full left lock and reading the plateau.</summary>
    MeasuringLeft,

    /// <summary>Final results captured, awaiting operator confirmation.</summary>
    Complete
}

/// <summary>
/// Drives the steering to full lock both directions and captures the
/// natural plateau angle from the WAS feedback. Split out from the
/// motor-direction step so the operator gets a distinct page for the
/// stress-style test — full lock pulses the hydraulics harder than
/// the small Phase A discovery sweep and deserves its own warnings.
///
/// The plateau detector watches WAS deltas between samples; once the
/// magnitude of change drops below <see cref="PlateauThresholdDeg"/>
/// for <see cref="PlateauStableSamples"/> consecutive samples, we
/// snapshot the angle. This works with both real-world steering
/// (which plateaus on hydraulic stops) and the simulator (which clamps
/// the simulated wheel angle at a configurable max — see Issue L).
/// </summary>
public class MaxSteeringAngleStepViewModel : SwitchGatedWizardStep
{
    /// <summary>Past any lock, and the most the service lets a free drive command ask for.</summary>
    private const double CommandedFullLockDeg = IAutoSteerService.FreeDriveLimitDeg;
    private const double PlateauThresholdDeg = 0.2;
    private const int PlateauStableSamples = 5;
    private const int PollIntervalMs = 100;
    private const int PlateauTimeoutMs = 6000;
    /// <summary>Settle at centre between the two locks; the end of the test waits for centre.</summary>
    private const int CenterReturnSettleMs = 800;
    /// <summary>
    /// Each side must move at least this far from the start angle to count as a real lock
    /// reading (AgOpenGPS rejects max steer angles under 5°). Stationary wheels "plateau"
    /// immediately, so without this the current angle was saved for both sides (#170).
    /// </summary>
    internal const double MinLockMovementDeg = 5.0;

    /// <summary>
    /// Wheels moving this far AWAY from the commanded side stop the test at once: the motor
    /// direction is wrong (the motor test was skipped, or the motor was rewired), and going
    /// on drives them into the opposite lock and holds them there.
    /// </summary>
    internal const double WrongWayLimitDeg = 3.0;

    /// <summary>
    /// A push that ran out of time with the wheels still moving at its last reading, and this
    /// much further on than a second before, was cut off on the way, not stopped: its last
    /// reading is no lock.
    /// </summary>
    internal const double StillTurningDeg = 1.0;

    /// <summary>Where a push ended, and whether its time ran out with the wheels still turning.</summary>
    private readonly record struct Push(double Angle, bool StillTurning);

    internal const string WrongWayText =
        "The wheels turned the wrong way, so the test stopped and left them where they are. " +
        "Run the motor test first (Back): it finds the motor direction.";

    private HardwareInstalledStepViewModel? _hardwareStep;

    /// <summary>
    /// Injectable WAS reader. Production reads from
    /// <see cref="IAutoSteerService.LastSteerData"/>.
    /// </summary>
    internal Func<double>? ReadWasAngle { get; set; }

    public override string Title => "Maximum Steering Angle";

    public override string Description =>
        "Find the physical limits of the steering by briefly driving the " +
        "wheels to full lock in both directions. If your vehicle has " +
        "power steering that resists stationary turning, do this on level " +
        "ground at idle. Keep hands clear of the steering wheel.";

    public override bool ShouldSkip => _hardwareStep?.HardwareLevel == 0;

    public void SetHardwareStep(HardwareInstalledStepViewModel step) => _hardwareStep = step;

    public MaxSteeringAngleStepViewModel(IConfigurationService configService,
        IUiDispatcher dispatcher, IAutoSteerService? autoSteerService = null)
        : base(configService, autoSteerService, dispatcher)
    {
        StartTestCommand = new AsyncRelayCommand(RunMaxAngleMeasurementAsync, () => CanStartTest);
        RedoCommand = new AsyncRelayCommand(Redo);
    }

    private MaxSteeringAnglePhase _phase = MaxSteeringAnglePhase.WaitingToStart;
    public MaxSteeringAnglePhase Phase
    {
        get => _phase;
        set
        {
            if (SetProperty(ref _phase, value))
            {
                OnPropertyChanged(nameof(IsWaiting));
                OnPropertyChanged(nameof(IsMeasuring));
                OnPropertyChanged(nameof(IsComplete));
                OnPropertyChanged(nameof(PhaseDescription));
            }
        }
    }

    public bool IsWaiting => Phase == MaxSteeringAnglePhase.WaitingToStart;
    public bool IsMeasuring => Phase == MaxSteeringAnglePhase.MeasuringRight
                            || Phase == MaxSteeringAnglePhase.MeasuringLeft;
    public bool IsComplete => Phase == MaxSteeringAnglePhase.Complete;

    public string PhaseDescription => Phase switch
    {
        MaxSteeringAnglePhase.WaitingToStart =>
            "When you press Start, the wheels will turn fully right then " +
            "fully left. Each direction holds for a moment so the angle " +
            "can settle, then we capture the steady-state reading.",
        MaxSteeringAnglePhase.MeasuringRight =>
            "Measuring right lock... Keep hands clear.",
        MaxSteeringAnglePhase.MeasuringLeft =>
            "Measuring left lock... Keep hands clear.",
        MaxSteeringAnglePhase.Complete =>
            "Maximum steering angle captured.",
        _ => ""
    };

    private double _progress;
    public double Progress
    {
        get => _progress;
        set => SetProperty(ref _progress, value);
    }

    private string _phaseResult = "";
    public string PhaseResult
    {
        get => _phaseResult;
        set => SetProperty(ref _phaseResult, value);
    }

    private double _detectedMaxAngleRight;
    public double DetectedMaxAngleRight
    {
        get => _detectedMaxAngleRight;
        set => SetProperty(ref _detectedMaxAngleRight, value);
    }

    private double _detectedMaxAngleLeft;
    public double DetectedMaxAngleLeft
    {
        get => _detectedMaxAngleLeft;
        set => SetProperty(ref _detectedMaxAngleLeft, value);
    }

    private int _maxSteerAngle;
    /// <summary>
    /// Final max steer angle as a raw WAS value. Conservative:
    /// <c>min(left, right) * 0.9</c>.
    /// </summary>
    [SettingOf(typeof(VehicleConfig), nameof(VehicleConfig.MaxSteerAngle))]
    public int MaxSteerAngle
    {
        get => _maxSteerAngle;
        set => SetProperty(ref _maxSteerAngle, value);
    }

    private bool _calibrationCompleted;
    public bool CalibrationCompleted
    {
        get => _calibrationCompleted;
        set => SetProperty(ref _calibrationCompleted, value);
    }

    /// <summary>The max angle test ran to its end in this wizard (the Finish page lists the tests not run).</summary>
    public bool TestDone { get; internal set; }

    private double _liveSteerAngle;
    public double LiveSteerAngle
    {
        get => _liveSteerAngle;
        set => SetProperty(ref _liveSteerAngle, value);
    }

    public ICommand StartTestCommand { get; }
    public ICommand RedoCommand { get; }

    /// <summary>
    /// Run a full-lock pulse in both directions, capturing each side's
    /// natural plateau. Stops before moving anything if the module isn't
    /// armed; on every exit path returns to centre and hands PGN 254 back
    /// with AutoSteer off (#154).
    /// </summary>
    internal async Task RunMaxAngleMeasurementAsync()
    {
        var token = NewTestToken();

        double startAngle = CurrentWasAngle;
        Progress = 0;
        PhaseResult = "";
        bool wrongWay = false;

        try
        {
            if (!await BeginFreeDriveAsync(token))
            {
                // Back to the start text: a "captured" line left from an earlier run
                // sat above this error (#240).
                Phase = MaxSteeringAnglePhase.WaitingToStart;
                PhaseResult = NotArmedText;
                return;
            }

            Phase = MaxSteeringAnglePhase.MeasuringRight;
            if (await DriveToPlateauAsync(+CommandedFullLockDeg, token) is not { } rightPush)
            {
                wrongWay = true;
                Phase = MaxSteeringAnglePhase.WaitingToStart;
                Progress = 0;
                PhaseResult = WrongWayText;
                return;
            }
            Progress = 0.5;

            // Return through center with a short settle so the next
            // direction starts from a stable anchor.
            AutoSteerService?.SetFreeDriveAngle(0);
            await WaitAsync(CenterReturnSettleMs, token);

            Phase = MaxSteeringAnglePhase.MeasuringLeft;
            if (await DriveToPlateauAsync(-CommandedFullLockDeg, token) is not { } leftPush)
            {
                wrongWay = true;
                Phase = MaxSteeringAnglePhase.WaitingToStart;
                Progress = 0;
                PhaseResult = WrongWayText;
                return;
            }
            Progress = 1.0;

            await EndFreeDriveAsync();

            double right = rightPush.Angle, left = leftPush.Angle;
            // A push cut off by its time with the wheels still on their way read no lock.
            string cutOff = StillTurningNote(rightPush.StillTurning, leftPush.StillTurning);

            if (LockMovementError(startAngle, right, left) is { } error)
            {
                // Nothing measured — don't complete and don't save (#170).
                Phase = MaxSteeringAnglePhase.WaitingToStart;
                Progress = 0;
                PhaseResult = error + cutOff + " Max steer angle not changed.";
                return;
            }

            if (cutOff.Length > 0)
            {
                // Cut off on the way to a lock: say so and keep the setting. A steering that
                // needs more than the test's time from one lock to the other read the far side
                // short (36° right, 25° left at 10°/s), and 90 % of that was saved.
                Phase = MaxSteeringAnglePhase.WaitingToStart;
                Progress = 0;
                PhaseResult =
                    string.Create(CultureInfo.InvariantCulture, $"Right max: {Math.Abs(right):F1}\nLeft max: {Math.Abs(left):F1}\n") +
                    "The wheels did not reach the lock in the test's time." + cutOff +
                    " Max steer angle not changed.\n" +
                    "The angle can be typed in AutoSteer, Steering Sensor, Max Steer Angle.";
                return;
            }
            DetectedMaxAngleRight = Math.Abs(right);
            DetectedMaxAngleLeft = Math.Abs(left);

            // Conservative: 90 % of the smaller side. Treating asymmetric
            // mechanical limits as if they were symmetric would push past
            // the tighter stop on every guidance correction.
            MaxSteerAngle = (int)(Math.Min(DetectedMaxAngleRight, DetectedMaxAngleLeft) * 0.9);

            CalibrationCompleted = true;
            TestDone = true;
            Phase = MaxSteeringAnglePhase.Complete;
            PhaseResult =
                $"Right max: {DetectedMaxAngleRight:F1}\n" +
                $"Left max: {DetectedMaxAngleLeft:F1}\n" +
                $"Max steer angle (raw WAS): {MaxSteerAngle}";
        }
        catch (OperationCanceledException)
        {
            // finally restores free-drive state.
        }
        catch (ModuleSilentException)
        {
            Phase = MaxSteeringAnglePhase.WaitingToStart;
            Progress = 0;
            PhaseResult = ModuleSilentText + " Max steer angle not changed.";
        }
        finally
        {
            await EndFreeDriveAsync(centre: !wrongWay);
        }
    }

    /// <summary>
    /// Command full lock in the requested direction and poll the WAS
    /// at <see cref="PollIntervalMs"/> until the angle change between
    /// successive samples stays below <see cref="PlateauThresholdDeg"/>
    /// for <see cref="PlateauStableSamples"/> consecutive samples. If
    /// no plateau materialises within <see cref="PlateauTimeoutMs"/>
    /// the last sample is returned, marked as still turning when the wheels were still moving
    /// at it and moved on <see cref="StillTurningDeg"/> or more in the last second. Returns
    /// null, at once, when the wheels move <see cref="WrongWayLimitDeg"/> the other way.
    /// </summary>
    private async Task<Push?> DriveToPlateauAsync(double commandedAngleDeg, CancellationToken token)
    {
        double start = CurrentWasAngle;
        AutoSteerService?.SetFreeDriveAngle(commandedAngleDeg);

        double previous = start;
        int stableCount = 0;
        int elapsed = 0;
        DateTime answer = default;
        IsNewAnswer(ref answer); // the one the start was read from
        var lastSecond = new Queue<double>();

        while (elapsed < PlateauTimeoutMs)
        {
            token.ThrowIfCancellationRequested();
            await WaitAsync(PollIntervalMs, token);
            elapsed += PollIntervalMs;
            // Five looks at the last answer before the module went quiet were taken for the lock (#1365).
            if (!IsNewAnswer(ref answer))
                continue;

            double sample = CurrentWasAngle;
            LiveSteerAngle = Math.Round(sample, 1);

            if (Math.Sign(commandedAngleDeg) * (sample - start) < -WrongWayLimitDeg)
                return null;

            if (Math.Abs(sample - previous) < PlateauThresholdDeg)
            {
                if (++stableCount >= PlateauStableSamples)
                    return new Push(sample, StillTurning: false);
            }
            else
            {
                stableCount = 0;
            }
            previous = sample;

            lastSecond.Enqueue(sample);
            if (lastSecond.Count > 1000 / PollIntervalMs + 1)
                lastSecond.Dequeue();
        }

        // Wheels that stopped just before the time ran out (their last readings already under
        // the plateau threshold, too few to make a plateau) read their lock: the approach is
        // still in the last second, so that alone is no sign of wheels on their way.
        bool stillTurning = stableCount == 0 && lastSecond.Count > 0
            && Math.Sign(commandedAngleDeg) * (previous - lastSecond.Peek()) >= StillTurningDeg;
        return new Push(previous, stillTurning);
    }

    /// <summary>
    /// The sentence (with its leading space) saying which push ran out of time with the wheels
    /// still turning, or "" when both ended with the wheels stopped.
    /// </summary>
    internal static string StillTurningNote(bool right, bool left)
    {
        if (!right && !left)
            return "";
        int seconds = PlateauTimeoutMs / 1000;
        return right && left
            ? string.Create(CultureInfo.InvariantCulture, $" They were still turning when the {seconds} s for each side ran out.")
            : string.Create(CultureInfo.InvariantCulture, $" They were still turning {(right ? "right" : "left")} when the {seconds} s for that side ran out.");
    }

    /// <summary>
    /// Why the readings don't show the wheels reaching a lock each way, or null when they do.
    /// </summary>
    internal static string? LockMovementError(double start, double right, double left)
    {
        double movedRight = right - start, movedLeft = start - left;
        if (movedRight >= MinLockMovementDeg && movedLeft >= MinLockMovementDeg)
            return null;
        if (movedRight <= -MinLockMovementDeg && movedLeft <= -MinLockMovementDeg)
            return $"The wheels moved the opposite way (right {right:F1}°, left {left:F1}°) — check the WAS and motor direction.";
        // Arming was checked before the test started, so the switch isn't the cause here.
        return $"The wheels didn't move (start {start:F1}°, right {right:F1}°, left {left:F1}°). " +
               "The module was steering: check the valve or motor, its power, and the WAS.";
    }

    private Task Redo()
    {
        Phase = MaxSteeringAnglePhase.WaitingToStart;
        Progress = 0;
        DetectedMaxAngleRight = 0;
        DetectedMaxAngleLeft = 0;
        MaxSteerAngle = 0;
        PhaseResult = "";
        CalibrationCompleted = false;
        return Task.CompletedTask;
    }

    protected override double CurrentWasAngle => ReadWasAngle?.Invoke() ?? base.CurrentWasAngle;

    protected override void OnEntering()
    {
        Phase = MaxSteeringAnglePhase.WaitingToStart;
        Progress = 0;
        PhaseResult = "";
        CalibrationCompleted = false;

        MaxSteerAngle = (int)Math.Round(ConfigService.Store.Vehicle.MaxSteerAngle);

        if (AutoSteerService != null)
            AutoSteerService.StateUpdated += OnStateUpdated;

        SubscribeToSwitchGate();
    }

    protected override void OnLeaving()
    {
        StopFreeDriveTest();

        if (AutoSteerService != null)
            AutoSteerService.StateUpdated -= OnStateUpdated;

        UnsubscribeFromSwitchGate();

        if (CalibrationCompleted)
            ConfigService.Store.Vehicle.MaxSteerAngle = MaxSteerAngle; // what guidance clamps with (#106)
    }

    private void OnStateUpdated(object? sender, VehicleStateSnapshot snapshot)
    {
        if (AutoSteerService != null)
            LiveSteerAngle = Math.Round(AutoSteerService.LastSteerData.ActualSteerAngle, 1);
    }

    public override Task<bool> ValidateAsync()
    {
        ClearValidation();
        return Task.FromResult(true);
    }
}
