// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading;
using System.Threading.Tasks;

using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.ViewModels.Wizards.SteerWizard;

/// <summary>
/// Base for steer-wizard steps that drive the steering themselves through Free Drive
/// (motor calibration, maximum steering angle). It owns the Free Drive lifecycle so every
/// test starts and ends the same way (#154):
/// <list type="bullet">
/// <item><see cref="BeginFreeDriveAsync"/> turns Free Drive on at 0°, waits
/// <see cref="ArmSettleMs"/>, then checks the module is armed — the steer switch is on. PGN 253
/// byte 11 bit 1 (SteerSwitchActive, AgOpenGPS steerSwitchHigh) is set when the module is NOT
/// steering. AIO v4 also reports "not steering" whenever the app sends status 0, so the bit
/// only means "switch off" once Free Drive (status 1) has been going for a moment; it is never
/// judged before Start. AgOpenGPS only jogs when its steer circle is yellow (module armed,
/// AutoSteer off) — FormSteerWiz CheckSteerSwitch.</item>
/// <item><see cref="EndFreeDriveAsync"/> holds 0° until the WAS is back near centre (or
/// <see cref="CenterHoldTimeoutMs"/> passes), then <see cref="ReleaseFreeDrive"/> hands PGN 254
/// back with AgOpenWeb's AutoSteer off — never to an engaged AutoSteer, whose guidance angle
/// could be full lock.</item>
/// </list>
/// AgOpenWeb's own AutoSteer is never needed (or allowed) here: MainViewModel keeps it off
/// while the wizard is open.
/// </summary>
public abstract class SwitchGatedWizardStep : WizardStepViewModel
{
    /// <summary>How long Free Drive runs before the module's arming is first judged.</summary>
    internal const int ArmSettleMs = 500;
    /// <summary>How long one Free Drive attempt waits for the module to arm.</summary>
    internal const int ArmTimeoutMs = 1500;
    internal const int ArmPollMs = 100;
    /// <summary>Pause with Free Drive off between the first attempt and the retry.</summary>
    internal const int ArmRetryGapMs = 300;
    /// <summary>End of a test: give up waiting for the wheels to centre after this long.</summary>
    internal const int CenterHoldTimeoutMs = 3000;
    /// <summary>End of a test: the wheels count as centred within this many degrees.</summary>
    internal const double CenterToleranceDeg = 1.0;
    private const int CenterPollMs = 100;
    /// <summary>With no answer (PGN 253) from the module for this long its last one says nothing of the wheels now.</summary>
    internal const int ModuleSilentMs = 1000;

    internal const string NotArmedText =
        "The steer module isn't steering — turn on the steer switch, then try again.";
    internal const string ModuleSilentText =
        "The steer module stopped answering, so the test stopped. Check its power and network, then try again.";

    /// <summary>The module stopped answering in the middle of a test.</summary>
    protected sealed class ModuleSilentException : Exception;

    protected IConfigurationService ConfigService { get; }
    protected IAutoSteerService? AutoSteerService { get; }

    private readonly IUiDispatcher _dispatcher;
    private bool _gateSubscribed;
    private CancellationTokenSource? _testCts;
    private bool _freeDriveOn;
    private bool _armSettled;
    private string _lastHint = "";

    protected SwitchGatedWizardStep(IConfigurationService configService,
        IAutoSteerService? autoSteerService, IUiDispatcher dispatcher)
    {
        ConfigService = configService;
        AutoSteerService = autoSteerService;
        _dispatcher = dispatcher;
    }

    /// <summary>Injectable delay function for testing. Production uses Task.Delay.</summary>
    internal Func<int, CancellationToken, Task> DelayFunc { get; set; } = Task.Delay;

    /// <summary>True when hardware is connected and sending data.</summary>
    public bool HasHardware => AutoSteerService != null;

    /// <summary>
    /// Gate for the Start button. It no longer waits on the steer switch: the module's arming
    /// can only be read once Free Drive is on, so Start checks it and says why it stopped.
    /// </summary>
    public bool CanStartTest => HasHardware;

    /// <summary>Live module feedback; steps with an injectable reader override this.</summary>
    protected virtual SteerModuleData CurrentModuleData =>
        AutoSteerService?.LastSteerData ?? SteerModuleData.Empty;

    /// <summary>Live WAS angle; steps with an injectable reader override this.</summary>
    protected virtual double CurrentWasAngle => CurrentModuleData.ActualSteerAngle;

    /// <summary>When the module's last answer (PGN 253) came; MinValue before its first.</summary>
    private DateTime AnsweredAt => AutoSteerService?.LastSteerDataUtc ?? DateTime.MinValue;

    /// <summary>The time now; the tests' own goes on with their delays.</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    private bool ModuleSilent => AutoSteerService != null && (UtcNow() - AnsweredAt).TotalMilliseconds > ModuleSilentMs;

    /// <summary>
    /// Whether the module has answered again since <paramref name="seen"/>, which then is this answer: the same one read
    /// again says nothing of wheels standing still. True with no service to say.
    /// </summary>
    protected bool IsNewAnswer(ref DateTime seen)
    {
        var at = AnsweredAt;
        bool isNew = at != seen || AutoSteerService == null;
        seen = at;
        return isNew;
    }

    /// <summary>A wait of a test, which goes no further on the last answer of a module gone silent (#1365).</summary>
    protected async Task WaitAsync(int ms, CancellationToken token)
    {
        await DelayFunc(ms, token);
        if (ModuleSilent)
            throw new ModuleSilentException();
    }

    /// <summary>PGN 253 says the module isn't steering (steer switch off / not armed).</summary>
    private bool ModuleNotSteering => CurrentModuleData.SteerSwitchActive;

    /// <summary>
    /// Live warning under Start: during a test the module reports it isn't steering, so the
    /// wheels won't follow (switch turned off, or a kickout).
    /// </summary>
    public string RecordHint =>
        _freeDriveOn && _armSettled && ModuleNotSteering ? NotArmedText : "";

    /// <summary>Fresh cancellation for a test run; <see cref="StopFreeDriveTest"/> cancels it.</summary>
    protected CancellationToken NewTestToken()
    {
        _testCts = new CancellationTokenSource();
        return _testCts.Token;
    }

    /// <summary>
    /// Free Drive on, holding the wheels' current angle, then wait for the module to arm: first judged after
    /// <see cref="ArmSettleMs"/>, polled until <see cref="ArmTimeoutMs"/>. If it has not armed,
    /// Free Drive is dropped for <see cref="ArmRetryGapMs"/> and raised once more: a module
    /// that armed only on the second press of Start made the first press fail with "turn on
    /// the steer switch" although nothing needed turning on (#240). Returns false (Free Drive
    /// already released) when it never arms — the caller reports <see cref="NotArmedText"/>. Not turned on at all for a
    /// module that does not answer: before its first answer "steering" was read from none.
    /// Callers must run this inside the try whose finally calls <see cref="EndFreeDriveAsync"/>.
    /// </summary>
    protected async Task<bool> BeginFreeDriveAsync(CancellationToken token)
    {
        if (ModuleSilent)
            throw new ModuleSilentException();
        for (int attempt = 0; attempt < 2; attempt++)
        {
            _armSettled = false;
            _freeDriveOn = true;
            AutoSteerService?.EnableFreeDrive(); // status 1
            // Hold the wheels where they are while the module arms. Arming at 0° turned
            // wheels left a few degrees off centre back at once, and with the motor wired
            // the other way (unknown before the motor test) drove them into the lock.
            AutoSteerService?.SetFreeDriveAngle(CurrentWasAngle);
            await WaitAsync(ArmSettleMs, token);
            for (int elapsed = ArmSettleMs; ; elapsed += ArmPollMs)
            {
                if (!ModuleNotSteering)
                {
                    _armSettled = true;
                    return true;
                }
                if (elapsed >= ArmTimeoutMs)
                    break;
                await WaitAsync(ArmPollMs, token);
            }
            if (attempt == 0)
            {
                AutoSteerService?.DisableFreeDrive(); // status 0: a second rising edge follows
                await WaitAsync(ArmRetryGapMs, token);
            }
        }
        ReleaseFreeDrive();
        return false;
    }

    /// <summary>
    /// End of a test: command 0° and hold it until the WAS is within
    /// <see cref="CenterToleranceDeg"/> of centre, <see cref="CenterHoldTimeoutMs"/> passes or the
    /// module stops answering, then release. Not cancellable — it is the cleanup path — but returns at once if
    /// Free Drive was already released (step left, wizard closed).
    /// With <paramref name="centre"/> false the wheels are released where they are: when the
    /// test saw them turn the wrong way (or never confirmed the motor direction), holding 0°
    /// drives them away from centre and pushes them against the lock until the timeout.
    /// </summary>
    protected async Task EndFreeDriveAsync(bool centre = true)
    {
        if (!_freeDriveOn)
            return;
        if (!centre)
        {
            ReleaseFreeDrive();
            return;
        }
        AutoSteerService?.SetFreeDriveAngle(0);
        for (int elapsed = 0; _freeDriveOn && elapsed < CenterHoldTimeoutMs; elapsed += CenterPollMs)
        {
            if (Math.Abs(CurrentWasAngle) <= CenterToleranceDeg || ModuleSilent)
                break;
            await DelayFunc(CenterPollMs, CancellationToken.None);
        }
        ReleaseFreeDrive();
    }

    /// <summary>
    /// Hand PGN 254 back to normal mode now. AgOpenWeb's AutoSteer goes off first: normal mode
    /// sends status + guidance angle, and an engaged AutoSteer off its line asks for full lock —
    /// the jerk to the right in #154. MainViewModel blocks engaging it while the wizard is
    /// open; this is the backstop.
    /// </summary>
    protected void ReleaseFreeDrive()
    {
        _freeDriveOn = false;
        _armSettled = false;
        if (AutoSteerService == null)
            return;
        if (AutoSteerService.IsEngaged)
            AutoSteerService.Disengage();
        AutoSteerService.SetFreeDriveAngle(0);
        AutoSteerService.DisableFreeDrive();
    }

    /// <summary>
    /// Stop a running test and release Free Drive at once (the step is being left or the
    /// wizard closed). The test's own cleanup then finds Free Drive already off.
    /// </summary>
    public void StopFreeDriveTest()
    {
        _testCts?.Cancel();
        if (_freeDriveOn || AutoSteerService?.IsInFreeDriveMode == true)
            ReleaseFreeDrive();
    }

    /// <summary>
    /// Follow PGN 253 so <see cref="RecordHint"/> refreshes for bindings. Idempotent — safe
    /// to call from OnEntering without a "first time" guard.
    /// </summary>
    protected void SubscribeToSwitchGate()
    {
        if (_gateSubscribed)
            return;
        _gateSubscribed = true;

        if (AutoSteerService != null)
            AutoSteerService.StateUpdated += OnSwitchGateStateUpdated;
    }

    /// <summary>
    /// Mirror of <see cref="SubscribeToSwitchGate"/>. Subclasses must call this from
    /// <c>OnLeaving</c> so the step doesn't leak handlers onto the singletons it observes.
    /// </summary>
    protected void UnsubscribeFromSwitchGate()
    {
        if (!_gateSubscribed)
            return;
        _gateSubscribed = false;

        if (AutoSteerService != null)
            AutoSteerService.StateUpdated -= OnSwitchGateStateUpdated;
    }

    private void OnSwitchGateStateUpdated(object? sender, VehicleStateSnapshot snapshot)
    {
        // StateUpdated fires on the control-loop / UDP thread at 100 Hz; raise on the UI
        // thread, and only when the hint actually changes.
        if (_dispatcher.CheckAccess())
            RefreshRecordHint();
        else
            _dispatcher.Post(RefreshRecordHint);
    }

    private void RefreshRecordHint()
    {
        string hint = RecordHint;
        if (hint == _lastHint)
            return;
        _lastHint = hint;
        OnPropertyChanged(nameof(RecordHint));
    }
}
