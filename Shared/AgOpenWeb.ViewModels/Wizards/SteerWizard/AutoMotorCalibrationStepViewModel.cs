// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;

using CommunityToolkit.Mvvm.Input;

namespace AgOpenWeb.ViewModels.Wizards.SteerWizard;

/// <summary>
/// Calibration phases for the auto motor calibration step.
/// </summary>
public enum CalibrationPhase
{
    /// <summary>Phase A0: Waiting for the operator to start the Kp-ramp test.</summary>
    WaitingToStart,

    /// <summary>Phase A1: Ramping Kp at a fixed +5° setpoint, watching for first WAS motion.</summary>
    RampingPWM,

    /// <summary>Phase A result: Motor direction + observed MinPWM captured.</summary>
    RampResult,

    /// <summary>All calibration complete, showing final results.</summary>
    Complete
}

/// <summary>
/// Combined auto motor calibration step. Phase A holds a small fixed
/// angle setpoint (start + 5°) and ramps the module's proportional gain
/// (Kp) until the wheel breaks static friction. The PWM the module is
/// reporting at the moment of first motion is the real MinPWM; we don't
/// guess it from a synthetic loop counter. If the wheel turns the wrong
/// way, we flip InvertMotor in ConfigStore (which re-emits PGN 251 via
/// the existing emit-on-change subscription) and re-run the ramp.
/// The max steer angle is the next step's job (MaxSteeringAngleStepViewModel).
/// </summary>
public class AutoMotorCalibrationStepViewModel : SwitchGatedWizardStep
{
    private const int KpRampStartInclusive = 5;
    private const int KpRampEndInclusive = 200;
    private const int KpRampStep = 5;
    private const int KpRampSettleMs = 200;
    private const double TargetAngleDeltaDeg = 5.0;
    private const double MotionThresholdDeg = 1.0;
    private const double RunawayLimitDeg = 15.0;
    /// <summary>
    /// Ramp steps at the module's maximum PWM with the wheels not moving before the test
    /// stops: hands on the wheel, the wheels against a stop, or a motor not driving. The ramp
    /// used to go on to Kp 200 (8 s at full power against the operator's hands).
    /// </summary>
    internal const int HeldAtFullPowerSteps = 5;

    /// <summary>
    /// The minimum PWM the ramp runs on (or the operator's own, if lower). The module's PWM is
    /// the gain times the error plus its minimum PWM, so on the operator's value nothing under
    /// it can be read: with 64 set, a valve that moves from 48 read 64 on every run and was
    /// refused as stalled (a tester's proportional valve, 18 Nov 2026).
    /// </summary>
    internal const int RampMinPwm = 5;

    /// <summary>
    /// A reading of this share of the maximum PWM or more is a stall, not the minimum. It was
    /// half: a proportional valve held to its coil's current has its whole range between about
    /// 45 and 90 to 105, so its true minimum read as stalled (42 to 47 of Max Limit 89 on one
    /// tractor, 48 of 105 on another).
    /// </summary>
    internal const double StalledShare = 2.0 / 3.0;

    /// <summary>True when a minimum PWM read is too near the maximum to be the minimum.</summary>
    internal static bool IsStalledReading(int pwm, int maxPwm) => pwm >= maxPwm * StalledShare;

    /// <summary>The operator's minimum PWM while the ramp runs on <see cref="RampMinPwm"/>.</summary>
    private int _operatorMinPwm;

    /// <summary>The operator's gain while the ramp runs on its own.</summary>
    private int _operatorKp;

    /// <summary>The ramp's own gain and minimum PWM are in the settings (see <see cref="RestoreOperatorSettings"/>).</summary>
    private bool _rampHoldsSettings;

    /// <summary>The ramp read a minimum PWM and kept it: it is not put back.</summary>
    private bool _rampMinPwmSaved;

    // The operator's Invert Motor, and whether the ramp has seen the wheels turn the right way with the one in the
    // settings now: turned round for the second try and not confirmed, it goes back (RestoreOperatorSettings).
    private bool _operatorInvertMotor;
    private bool _rampDirectionConfirmed;

    private readonly IConfigurationService _configService;
    private readonly IAutoSteerService? _autoSteerService;
    private HardwareInstalledStepViewModel? _hardwareStep;

    /// <summary>
    /// Injectable accessor for the live module feedback so tests can
    /// drive the ramp deterministically without standing up a UDP loop.
    /// Production reads from <see cref="IAutoSteerService.LastSteerData"/>.
    /// </summary>
    internal Func<SteerModuleData>? ReadModuleData { get; set; }

    public override string Title => "Auto Motor Calibration";

    public override string Description =>
        "Automatically detects motor direction and minimum PWM by holding a small " +
        "setpoint and increasing steering strength until the wheels respond. " +
        "Keep hands clear of the steering wheel during testing.";

    public override bool ShouldSkip => _hardwareStep?.HardwareLevel == 0;

    public void SetHardwareStep(HardwareInstalledStepViewModel step) => _hardwareStep = step;

    // =========================================================================
    // State
    // =========================================================================

    private CalibrationPhase _phase = CalibrationPhase.WaitingToStart;
    public CalibrationPhase Phase
    {
        get => _phase;
        set
        {
            if (SetProperty(ref _phase, value))
            {
                OnPropertyChanged(nameof(IsPhaseA0));
                OnPropertyChanged(nameof(IsPhaseA1));
                OnPropertyChanged(nameof(IsPhaseAResult));
                OnPropertyChanged(nameof(IsComplete));
                OnPropertyChanged(nameof(PhaseDescription));
            }
        }
    }

    public bool IsPhaseA0 => Phase == CalibrationPhase.WaitingToStart;
    public bool IsPhaseA1 => Phase == CalibrationPhase.RampingPWM;
    public bool IsPhaseAResult => Phase == CalibrationPhase.RampResult;
    public bool IsComplete => Phase == CalibrationPhase.Complete;

    public string PhaseDescription => Phase switch
    {
        CalibrationPhase.WaitingToStart =>
            "We'll command a small turn and gradually increase steering strength " +
            "until the wheels respond. This finds the minimum drive level and the " +
            "motor direction.\n\n" +
            "WARNING: Keep hands clear of the steering wheel.",
        CalibrationPhase.RampingPWM =>
            "Testing motor response... Keep hands clear.",
        CalibrationPhase.RampResult =>
            "Motor direction and minimum PWM detected.",
        CalibrationPhase.Complete =>
            "Calibration complete. Review the results below.",
        _ => ""
    };

    private string _phaseResult = "";
    public string PhaseResult
    {
        get => _phaseResult;
        set => SetProperty(ref _phaseResult, value);
    }

    private double _progress;
    public double Progress
    {
        get => _progress;
        set => SetProperty(ref _progress, value);
    }

    // =========================================================================
    // Results
    // =========================================================================

    private int _detectedMinPwm;
    /// <summary>
    /// PWM the module reported at the moment the WAS first registered
    /// motion during the Kp ramp. This is the duty cycle the firmware
    /// is actually running at when the motor breaks static friction —
    /// the value persisted into <c>AutoSteerConfig.MinPwm</c>.
    /// </summary>
    public int DetectedMinPwm
    {
        get => _detectedMinPwm;
        set => SetProperty(ref _detectedMinPwm, value);
    }

    private bool _detectedInvertMotor;
    public bool DetectedInvertMotor
    {
        get => _detectedInvertMotor;
        set => SetProperty(ref _detectedInvertMotor, value);
    }

    private bool _noMovementDetected;
    public bool NoMovementDetected
    {
        get => _noMovementDetected;
        set => SetProperty(ref _noMovementDetected, value);
    }

    private bool _calibrationCompleted;
    /// <summary>Whether a full calibration has been completed (both phases).</summary>
    public bool CalibrationCompleted
    {
        get => _calibrationCompleted;
        set => SetProperty(ref _calibrationCompleted, value);
    }

    /// <summary>A motor test ran to its end in this wizard (the Finish page lists the tests not run).</summary>
    public bool TestDone { get; internal set; }

    // =========================================================================
    // Live feedback
    // =========================================================================

    private double _liveSteerAngle;
    public double LiveSteerAngle
    {
        get => _liveSteerAngle;
        set => SetProperty(ref _liveSteerAngle, value);
    }

    private int _currentKp;
    /// <summary>
    /// Current Kp value driven into ConfigStore during the ramp. The
    /// progress bar tracks this. Note: the host's PGN 252 builder
    /// clamps the wire-level value to 1..100, so display values past
    /// 100 reflect the wizard's intent but the firmware sees the
    /// saturation.
    /// </summary>
    public int CurrentKp
    {
        get => _currentKp;
        set => SetProperty(ref _currentKp, value);
    }

    private int _reportedModulePwm;
    /// <summary>
    /// Live PWM from the module's PGN 253 byte 7 (data-payload offset),
    /// updated on every <c>StateUpdated</c>. Distinct from
    /// <see cref="DetectedMinPwm"/>: this one moves second-to-second
    /// during the ramp, the other is the captured snapshot at trigger.
    /// </summary>
    public int ReportedModulePwm
    {
        get => _reportedModulePwm;
        set => SetProperty(ref _reportedModulePwm, value);
    }

    /// <summary>True when hardware is connected and sending data.</summary>
    public bool HasHardware => _autoSteerService != null;

    // =========================================================================
    // Commands
    // =========================================================================

    public ICommand StartTestCommand { get; }
    public ICommand RedoPhaseACommand { get; }

    public AutoMotorCalibrationStepViewModel(IConfigurationService configService,
        IUiDispatcher dispatcher, IAutoSteerService? autoSteerService = null)
        : base(configService, autoSteerService, dispatcher)
    {
        _configService = configService;
        _autoSteerService = autoSteerService;

        StartTestCommand = new AsyncRelayCommand(RunKpRampAsync, () => CanStartTest);
        RedoPhaseACommand = new AsyncRelayCommand(RedoPhaseA);
    }

    // =========================================================================
    // Phase A: Kp-ramp motor detection
    // =========================================================================

    /// <summary>
    /// Ramp the module's Kp at a fixed +5° setpoint until the WAS
    /// registers motion. The PWM the module is reporting at that moment
    /// is the observed MinPWM. If the wheel turns the wrong direction
    /// (negative delta), flip <see cref="AutoSteerConfig.InvertMotor"/>
    /// and re-run the ramp once. Restore the operator's original Kp on
    /// every exit path, and return to centre with AutoSteer off (#154).
    /// </summary>
    internal async Task RunKpRampAsync()
    {
        Phase = CalibrationPhase.RampingPWM;
        NoMovementDetected = false;
        PhaseResult = "";
        Progress = 0;
        CurrentKp = 0;

        var token = NewTestToken();

        var autoSteerConfig = _configService.Store.AutoSteer;
        _operatorKp = autoSteerConfig.ProportionalGain;
        int originalMinPwm = _operatorMinPwm = autoSteerConfig.MinPwm;
        _rampMinPwmSaved = false;
        _operatorInvertMotor = autoSteerConfig.InvertMotor;
        _rampDirectionConfirmed = false;
        _rampHoldsSettings = true;
        // Until the wheels have moved toward the target the motor direction is unknown:
        // nothing may hold or centre them at a real gain (a backwards motor runs away).
        bool directionConfirmed = false;

        try
        {
            // Arm at the bottom of the ramp, not the operator's gain: Free Drive holds the
            // wheels where they are while the module arms, and with the motor wired the
            // other way any hold drives them off.
            autoSteerConfig.ProportionalGain = KpRampStartInclusive;
            // And on a minimum PWM under any steering's own, so the PWM at rest is the
            // steering's minimum and not the value already set (see RampMinPwm).
            autoSteerConfig.MinPwm = Math.Min(originalMinPwm, RampMinPwm);
            if (!await BeginFreeDriveAsync(token))
            {
                Phase = CalibrationPhase.WaitingToStart;
                PhaseResult = NotArmedText;
                return;
            }

            // Two-pass: first try the configured direction; if the wheel
            // turns the wrong way at first motion, flip InvertMotor and
            // restart the ramp from the bottom with the freshly settled
            // start angle. A second wrong-way detection means the motor
            // reverses in both modes (hardware/wiring fault).
            bool invertTried = false;
            while (true)
            {
                token.ThrowIfCancellationRequested();

                // Re-anchor on entry: the previous pass may have left the
                // wheel slightly off-center, and the operator may have
                // touched it between passes.
                double startAngle = GetCurrentSteerAngle();
                double target = startAngle + TargetAngleDeltaDeg;
                _autoSteerService?.SetFreeDriveAngle(target);

                bool detected = false;
                bool wrongDirection = false;
                bool minPwmStalled = false;
                int heldAtFullPower = 0;

                for (int kp = KpRampStartInclusive; kp <= KpRampEndInclusive; kp += KpRampStep)
                {
                    token.ThrowIfCancellationRequested();

                    // Writing to ConfigStore.AutoSteer.ProportionalGain
                    // triggers the AutoSteerService emit-on-change
                    // subscription, which re-issues PGN 252 with the new
                    // Kp. The module's PID picks up the new gain on the
                    // next firmware tick and the duty cycle climbs.
                    DateTime answered = default;
                    IsNewAnswer(ref answered); // the one before this gain
                    autoSteerConfig.ProportionalGain = kp;
                    CurrentKp = kp;
                    Progress = (double)(kp - KpRampStartInclusive)
                               / (KpRampEndInclusive - KpRampStartInclusive);

                    // No higher, and nothing counted, until the module has said what this gain does.
                    do await WaitAsync(KpRampSettleMs, token);
                    while (!IsNewAnswer(ref answered));

                    var module = GetCurrentModuleData();
                    LiveSteerAngle = Math.Round(module.ActualSteerAngle, 1);
                    ReportedModulePwm = module.PwmDisplay;

                    double delta = module.ActualSteerAngle - startAngle;

                    // Runaway guard: if we've drifted way past the small
                    // setpoint, kill free-drive immediately rather than
                    // let the loop keep ramping Kp.
                    if (Math.Abs(delta) > RunawayLimitDeg)
                    {
                        NoMovementDetected = true;
                        PhaseResult =
                            "Runaway detected — the wheel moved more than " +
                            $"{RunawayLimitDeg:F0}° from the start position. " +
                            "Stopping for safety. Check WAS calibration and motor wiring.";
                        Phase = CalibrationPhase.RampResult;
                        return;
                    }

                    if (Math.Abs(delta) < MotionThresholdDeg)
                    {
                        // Full power and no movement: the wheels are held (hands, a stop) or
                        // the motor isn't driving. More Kp changes nothing; stop pushing.
                        heldAtFullPower = module.PwmDisplay >= autoSteerConfig.MaxPwm ? heldAtFullPower + 1 : 0;
                        if (heldAtFullPower >= HeldAtFullPowerSteps)
                        {
                            NoMovementDetected = true;
                            PhaseResult =
                                $"The wheels don't move at full power (PWM {module.PwmDisplay}). " +
                                "Hands on the wheel, the wheels against a stop, or the motor not driving? " +
                                "Free them and press Start again.";
                            Phase = CalibrationPhase.RampResult;
                            return;
                        }
                        continue;
                    }

                    // First motion. Snapshot the PWM the module is
                    // currently driving — that's the observed MinPWM.
                    if (delta > 0)
                    {
                        _rampDirectionConfirmed = true; // seen now: a test stopped while the wheels come to rest keeps it
                        module = await AtRestAsync(module, token);
                        DetectedMinPwm = module.PwmDisplay;
                        // Apply it now, as the CPD and Ackermann steps apply theirs, so Next
                        // keeps it. (The step once saved it only after a max angle part of
                        // its own, which the web wizard never ran; the max steer angle step
                        // does that now, and that part is gone.)
                        // Not a reading near the maximum PWM: wheels that move a little and
                        // then stall against a stop or a heavy load read near the maximum,
                        // and as the minimum that would kick every small correction at
                        // nearly full power.
                        minPwmStalled = IsStalledReading(DetectedMinPwm, autoSteerConfig.MaxPwm);
                        if (!minPwmStalled)
                        {
                            autoSteerConfig.MinPwm = DetectedMinPwm;
                            _rampMinPwmSaved = true;
                        }
                        DetectedInvertMotor = autoSteerConfig.InvertMotor;
                        detected = true;
                        directionConfirmed = true;
                    }
                    else
                    {
                        wrongDirection = true;
                    }
                    break;
                }

                if (detected)
                {
                    PhaseResult =
                        $"Motor direction: {(DetectedInvertMotor ? "Inverted" : "Normal")}\n" +
                        $"Minimum PWM: {DetectedMinPwm}" +
                        (minPwmStalled
                            ? string.Create(CultureInfo.InvariantCulture, $"\nNot saved: two thirds of the maximum PWM or more means the wheels stalled. Minimum PWM stays {originalMinPwm}. Free the wheels and run the test again.") +
                              " Standing still the tyres hold the wheels: run it at walking pace."
                            : "");
                    TestDone = true; // the ramp ran to its end: the Finish page won't list it
                    Phase = CalibrationPhase.RampResult;
                    return;
                }

                if (wrongDirection && !invertTried)
                {
                    // Stop driving first: Free Drive off drops the module's motor at once.
                    // Kept on while the flip was on its way (PGN 251 leaves after the
                    // config debounce), with the operator's gain put back, the motor went on
                    // driving the wrong way: 10° on the bench, the lock from 12° off centre.
                    ReleaseFreeDrive();
                    // Flip, not set: a motor calibrated as inverted and since rewired
                    // turns the wrong way with Invert Motor on, and needs it off.
                    autoSteerConfig.InvertMotor = !autoSteerConfig.InvertMotor;
                    DetectedInvertMotor = autoSteerConfig.InvertMotor;
                    invertTried = true;
                    autoSteerConfig.ProportionalGain = KpRampStartInclusive;
                    await DelayFunc(500, token);
                    // Arm again (holding where the wheels are) and restart the ramp from
                    // the bottom with a fresh start anchor.
                    if (!await BeginFreeDriveAsync(token))
                    {
                        Phase = CalibrationPhase.WaitingToStart;
                        PhaseResult = NotArmedText;
                        return;
                    }
                    continue;
                }

                if (wrongDirection)
                {
                    NoMovementDetected = true;
                    PhaseResult =
                        "The motor turns the wrong direction in both modes. " +
                        "This usually means the motor leads are swapped or the " +
                        "WAS direction (Invert WAS) is wrong. Re-check wiring " +
                        "and the WAS step.";
                    Phase = CalibrationPhase.RampResult;
                    return;
                }

                // Ramp completed with no motion at all.
                NoMovementDetected = true;
                PhaseResult =
                    $"No wheel movement detected up to Kp={KpRampEndInclusive}. " +
                    "Check motor wiring, MaxPWM, and supply voltage.";
                Phase = CalibrationPhase.RampResult;
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // Cooperative cancel; the finally block restores Kp and
            // disables free drive.
        }
        catch (ModuleSilentException)
        {
            Phase = CalibrationPhase.WaitingToStart;
            PhaseResult = ModuleSilentText;
        }
        finally
        {
            // Operator's Kp and minimum PWM back first, so the return to centre isn't at the
            // ramped gain.
            RestoreOperatorSettings();
            // Centre only a motor seen turning the right way; otherwise release in place.
            await EndFreeDriveAsync(centre: directionConfirmed);
        }
    }

    /// <summary>
    /// Put the operator's gain, minimum PWM and Invert Motor back in the settings (the minimum unless the
    /// ramp read one and kept it, Invert Motor unless the wheels were seen turning the right way with it:
    /// a test stopped after a first movement the wrong way, a hand on the wheel or a tyre that let go,
    /// left it turned round, and the profile was saved so). The ramp's finally does it, and leaving the step does it at
    /// once: a wizard closed mid-ramp (Cancel, the screen in control gone) leaves the step and
    /// saves the profile straight away (MainViewModel.EndRemoteSteerWizard), while the ramp's
    /// finally only runs on the host loop's next turn, so the ramp's own values were saved.
    /// </summary>
    private void RestoreOperatorSettings()
    {
        if (!_rampHoldsSettings)
            return;
        _rampHoldsSettings = false;
        var autoSteerConfig = _configService.Store.AutoSteer;
        autoSteerConfig.ProportionalGain = _operatorKp;
        if (!_rampMinPwmSaved)
            autoSteerConfig.MinPwm = _operatorMinPwm;
        if (!_rampDirectionConfirmed)
            DetectedInvertMotor = autoSteerConfig.InvertMotor = _operatorInvertMotor;
    }

    // =========================================================================
    // Redo commands
    // =========================================================================

    private Task RedoPhaseA()
    {
        Phase = CalibrationPhase.WaitingToStart;
        PhaseResult = "";
        Progress = 0;
        CurrentKp = 0;
        DetectedMinPwm = 0;
        DetectedInvertMotor = false;
        NoMovementDetected = false;
        CalibrationCompleted = false;
        return Task.CompletedTask;
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private SteerModuleData GetCurrentModuleData()
    {
        if (ReadModuleData != null)
            return ReadModuleData();
        return _autoSteerService?.LastSteerData ?? SteerModuleData.Empty;
    }

    private double GetCurrentSteerAngle() => GetCurrentModuleData().ActualSteerAngle;

    private const int RestSampleMs = 100;
    private const int RestMaxMs = 2000;
    private const double RestStillDeg = 0.1;

    /// <summary>
    /// The module's feedback once the wheels, moving toward the nudge, have come to rest
    /// short of it. While they move, the PWM is the gain times what is left of the nudge,
    /// not what the motor needs: armed at the bottom of the ramp they move at its first
    /// step, and that read 44 for a motor that moves from 28. They stop where the PWM
    /// falls below what moves them, so the PWM at rest is the minimum. At rest on the
    /// target itself (PWM 0: the ramp's own minimum PWM is already more than enough, so
    /// there is nothing to read) the operator's setting is kept.
    /// </summary>
    private async Task<SteerModuleData> AtRestAsync(SteerModuleData moving, CancellationToken token)
    {
        var last = moving;
        DateTime answer = default;
        IsNewAnswer(ref answer); // the one they were seen moving in
        for (int waited = 0; waited < RestMaxMs; waited += RestSampleMs)
        {
            await WaitAsync(RestSampleMs, token);
            if (!IsNewAnswer(ref answer))
                continue;
            var now = GetCurrentModuleData();
            LiveSteerAngle = Math.Round(now.ActualSteerAngle, 1);
            ReportedModulePwm = now.PwmDisplay;
            bool still = Math.Abs(now.ActualSteerAngle - last.ActualSteerAngle) < RestStillDeg;
            last = now;
            if (still) break;
        }
        return last.PwmDisplay > 0
            ? last
            : last with { PwmDisplay = (byte)Math.Clamp(_operatorMinPwm, 0, 255) };
    }

    protected override SteerModuleData CurrentModuleData => GetCurrentModuleData();

    // =========================================================================
    // Lifecycle
    // =========================================================================

    protected override void OnEntering()
    {
        Phase = CalibrationPhase.WaitingToStart;
        PhaseResult = "";
        Progress = 0;
        CalibrationCompleted = false;

        var autoSteer = _configService.Store.AutoSteer;
        DetectedMinPwm = autoSteer.MinPwm;
        DetectedInvertMotor = autoSteer.InvertMotor;

        SubscribeToSwitchGate();
        if (_autoSteerService != null)
            _autoSteerService.StateUpdated += OnStateUpdated;
    }

    protected override void OnLeaving()
    {
        // Cancel any running calibration and make sure free drive is off
        StopFreeDriveTest();
        // A ramp cut off here gives back the operator's values now, not on its way out.
        RestoreOperatorSettings();

        UnsubscribeFromSwitchGate();
        if (_autoSteerService != null)
            _autoSteerService.StateUpdated -= OnStateUpdated;

        // Save results if calibration was completed
        if (CalibrationCompleted)
        {
            var autoSteer = _configService.Store.AutoSteer;
            autoSteer.InvertMotor = DetectedInvertMotor;
            if (!IsStalledReading(DetectedMinPwm, autoSteer.MaxPwm)) // see the ramp
                autoSteer.MinPwm = DetectedMinPwm;
        }
    }

    private void OnStateUpdated(object? sender, VehicleStateSnapshot snapshot)
    {
        if (_autoSteerService == null)
            return;
        var steerData = _autoSteerService.LastSteerData;
        LiveSteerAngle = Math.Round(steerData.ActualSteerAngle, 1);
        ReportedModulePwm = steerData.PwmDisplay;
    }

    public override Task<bool> ValidateAsync()
    {
        ClearValidation();
        return Task.FromResult(true);
    }
}
