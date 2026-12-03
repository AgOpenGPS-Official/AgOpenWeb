// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.ComponentModel;

namespace AgOpenWeb.Models.Configuration;

/// <summary>
/// AutoSteer module configuration.
/// Settings sent to the steering module via PGN 251/252.
/// </summary>
public class AutoSteerConfig : ObservableObject
{
    // Tab 1 (Pure Pursuit / Stanley), the look-ahead speed factor and U-turn
    // compensation live on GuidanceConfig — the values the guidance pipeline
    // actually steers with (#99). The web AutoSteer panel edits them there.

    // ============================================
    // Tab 2: Steering Sensor Calibration
    // ============================================

    private int _wasOffset = 3;
    /// <summary>
    /// Wheel Angle Sensor zero offset (raw counts).
    /// Used to zero the WAS when wheels are straight.
    /// </summary>
    public int WasOffset
    {
        get => _wasOffset;
        set => SetProperty(ref _wasOffset, value);
    }

    private double _countsPerDegree = 110;
    /// <summary>
    /// WAS counts per degree of steering angle.
    /// Range: 1 - 255
    /// </summary>
    public double CountsPerDegree
    {
        get => _countsPerDegree;
        set => SetProperty(ref _countsPerDegree, value);
    }

    private int _ackermann = 100;
    /// <summary>
    /// Ackermann steering geometry correction.
    /// 100 = neutral, less = more correction.
    /// Range: 0 - 200
    /// </summary>
    public int Ackermann
    {
        get => _ackermann;
        set => SetProperty(ref _ackermann, value);
    }

    // Max steer angle lives on VehicleConfig — the value guidance clamps with (#106).

    // ============================================
    // Tab 3: Deadzone / Timing
    // ============================================

    private double _deadzoneHeading = 0.1;
    /// <summary>
    /// Dead zone around guidance line (degrees).
    /// No steering correction within this zone.
    /// Range: 0.0 - 5.0
    /// </summary>
    public double DeadzoneHeading
    {
        get => _deadzoneHeading;
        set => SetProperty(ref _deadzoneHeading, value);
    }

    private int _deadzoneDelay = 5;
    /// <summary>
    /// Counter delay before activating dead zone.
    /// Range: 0 - 50
    /// </summary>
    public int DeadzoneDelay
    {
        get => _deadzoneDelay;
        set => SetProperty(ref _deadzoneDelay, value);
    }

    private double _acquireFactor = 0.9;
    /// <summary>
    /// Acquire distance factor.
    /// Maps to goalPointAcquireFactor.
    /// Range: 0.5 - 1.0
    /// </summary>
    public double AcquireFactor
    {
        get => _acquireFactor;
        set => SetProperty(ref _acquireFactor, value);
    }

    // ============================================
    // Tab 4: Gain / PWM Settings
    // ============================================

    private int _proportionalGain = 50;
    /// <summary>
    /// Proportional gain (Kp) for steering PID.
    /// Range: 1 - 200 (AgOpenGPS's slider)
    /// </summary>
    public int ProportionalGain
    {
        get => _proportionalGain;
        set => SetProperty(ref _proportionalGain, value);
    }

    private int _maxPwm = 180;
    /// <summary>
    /// Maximum PWM output (high steer PWM).
    /// Range: 50 - 255
    /// </summary>
    public int MaxPwm
    {
        get => _maxPwm;
        set => SetProperty(ref _maxPwm, value);
    }

    private int _minPwm = 25;
    /// <summary>
    /// Minimum PWM to overcome static friction.
    /// Range: 1 - 200 (AgOpenGPS's slider)
    /// </summary>
    public int MinPwm
    {
        get => _minPwm;
        set => SetProperty(ref _minPwm, value);
    }

    /// <summary>The most either left / right value can be, either way (the firmware holds them there too).</summary>
    public const int SideLimit = 50;

    private int _sideBalance;
    /// <summary>
    /// Left / right balance, for steering that turns faster one way at the same PWM (a single-rod
    /// cylinder). +n: the drive to the right above its Minimum To Move is (100 - n) %; -n: the
    /// same for the left. -50 to 50, 0 = both sides the same. Sent in PGN 251 byte 10, where
    /// AgOpenGPS sends 0 (Docs/PGN.md); a module that does not read it ignores it.
    /// </summary>
    public int SideBalance
    {
        get => _sideBalance;
        set => SetProperty(ref _sideBalance, Math.Clamp(value, -SideLimit, SideLimit));
    }

    private int _sideMinExtra;
    /// <summary>
    /// Minimum To Move of one side above the other's, for a valve that needs more to start one
    /// way. +n: the right side's Minimum To Move is <see cref="MinPwm"/> + n; -n: the left side's.
    /// -50 to 50, 0 = both sides the same. Sent in PGN 251 byte 11, as <see cref="SideBalance"/>.
    /// </summary>
    public int SideMinExtra
    {
        get => _sideMinExtra;
        set => SetProperty(ref _sideMinExtra, Math.Clamp(value, -SideLimit, SideLimit));
    }

    /// <summary>The Minimum To Move to the right, as the Gain tab shows it: <see cref="MinPwm"/>, plus <see cref="SideMinExtra"/> when that is the right side's.</summary>
    public int MinPwmRight => MinPwm + Math.Max(SideMinExtra, 0);

    /// <summary>The Minimum To Move to the left, as <see cref="MinPwmRight"/>.</summary>
    public int MinPwmLeft => MinPwm - Math.Min(SideMinExtra, 0);

    /// <summary>The most the lower side's Minimum To Move can be: Min PWM's own range (PGN 252, AgOpenGPS's 0 to 200).</summary>
    public const int MaxLowerSideMinPwm = 200;

    /// <summary>
    /// The values one side's Minimum To Move can take beside the other side's <paramref name="other"/>:
    /// within <see cref="SideLimit"/> of it, at least 1, and the lower of the two never above
    /// <see cref="MaxLowerSideMinPwm"/>. So the side that needs more goes up to 250 (Min PWM at 200 and the extra at 50, as a profile can
    /// hold them), and is kept when either side is changed. The
    /// Gain tab's sliders take this range too (<c>cfgSideRange</c> in <c>js/cfg-controls.js</c>), so a
    /// slider never asks for a value the host would not keep.
    /// </summary>
    public static (int Min, int Max) SideMinPwmRange(int other) =>
        (Math.Max(1, other - SideLimit), other <= MaxLowerSideMinPwm ? other + SideLimit : MaxLowerSideMinPwm);

    /// <summary>
    /// Sets one side's Minimum To Move and keeps the other's (the Gain tab's two sliders). The lower of
    /// the two is <see cref="MinPwm"/>, which PGN 252 carries and a module that does not read PGN 251
    /// byte 11 uses for both sides; the difference is <see cref="SideMinExtra"/>. The side set is held
    /// to <see cref="SideMinPwmRange"/>.
    /// </summary>
    public void SetSideMinPwm(bool right, int value)
    {
        int other = right ? MinPwmLeft : MinPwmRight;
        var (lo, hi) = SideMinPwmRange(other);
        int v = Math.Clamp(value, lo, hi);
        MinPwm = Math.Min(v, other);
        SideMinExtra = right ? v - other : other - v;
    }

    // ============================================
    // Tab 5: Turn Sensors
    // ============================================

    private bool _turnSensorEnabled = false;
    /// <summary>
    /// Enable encoder-based turn sensor.
    /// </summary>
    public bool TurnSensorEnabled
    {
        get => _turnSensorEnabled;
        set => SetProperty(ref _turnSensorEnabled, value);
    }

    private bool _pressureSensorEnabled = false;
    /// <summary>
    /// Enable pressure-based turn sensor.
    /// </summary>
    public bool PressureSensorEnabled
    {
        get => _pressureSensorEnabled;
        set => SetProperty(ref _pressureSensorEnabled, value);
    }

    private bool _currentSensorEnabled = false;
    /// <summary>
    /// Enable current-based turn sensor.
    /// </summary>
    public bool CurrentSensorEnabled
    {
        get => _currentSensorEnabled;
        set => SetProperty(ref _currentSensorEnabled, value);
    }

    private int _turnSensorCounts = 255;
    /// <summary>
    /// Turn sensor pulse counts threshold.
    /// </summary>
    public int TurnSensorCounts
    {
        get => _turnSensorCounts;
        set => SetProperty(ref _turnSensorCounts, Math.Clamp(value, 0, 255));
    }

    private int _pressureTripPoint = 0;
    /// <summary>
    /// Pressure sensor trip point percentage (0-99%).
    /// </summary>
    public int PressureTripPoint
    {
        get => _pressureTripPoint;
        set => SetProperty(ref _pressureTripPoint, Math.Clamp(value, 0, 99));
    }

    private int _currentTripPoint = 0;
    /// <summary>
    /// Current sensor trip point percentage (0-99%).
    /// </summary>
    public int CurrentTripPoint
    {
        get => _currentTripPoint;
        set => SetProperty(ref _currentTripPoint, Math.Clamp(value, 0, 99));
    }

    // ============================================
    // Tab 6: Hardware Configuration
    // ============================================

    private bool _danfossEnabled = false;
    /// <summary>
    /// Enable Danfoss valve mode.
    /// </summary>
    public bool DanfossEnabled
    {
        get => _danfossEnabled;
        set => SetProperty(ref _danfossEnabled, value);
    }

    private bool _invertWas = false;
    /// <summary>
    /// Invert wheel angle sensor direction.
    /// </summary>
    public bool InvertWas
    {
        get => _invertWas;
        set => SetProperty(ref _invertWas, value);
    }

    /// <summary>
    /// Turn Invert WAS on or off and keep the centre: the firmware applies the offset with the
    /// opposite sign for an inverted sensor, so the offset is negated with the toggle
    /// (<see cref="WasCalibration.OffsetForInvert"/>). Without this, a sensor zeroed and then
    /// inverted read twice the offset off straight ahead and had to be zeroed again. Every
    /// operator toggle goes through here; loading settings sets <see cref="InvertWas"/> directly.
    /// </summary>
    /// <returns>True when the setting changed.</returns>
    public bool SetInvertWasKeepingCentre(bool invert)
    {
        if (invert == _invertWas)
            return false;
        InvertWas = invert;
        WasOffset = WasCalibration.OffsetForInvert(WasOffset);
        return true;
    }

    private bool _invertMotor = false;
    /// <summary>
    /// Invert motor direction.
    /// </summary>
    public bool InvertMotor
    {
        get => _invertMotor;
        set => SetProperty(ref _invertMotor, value);
    }

    private bool _invertRelays = false;
    /// <summary>
    /// Invert relay output polarity.
    /// </summary>
    public bool InvertRelays
    {
        get => _invertRelays;
        set => SetProperty(ref _invertRelays, value);
    }

    private int _motorDriver = 1;
    /// <summary>
    /// Motor driver type: 0 = IBT2, 1 = Cytron
    /// </summary>
    public int MotorDriver
    {
        get => _motorDriver;
        set => SetProperty(ref _motorDriver, value);
    }

    private int _adConverter = 1;
    /// <summary>
    /// A/D converter type: 0 = Differential, 1 = Single
    /// </summary>
    public int AdConverter
    {
        get => _adConverter;
        set => SetProperty(ref _adConverter, value);
    }

    private int _imuAxisSwap = 0;
    /// <summary>
    /// IMU axis: 0 = X, 1 = Y
    /// </summary>
    public int ImuAxisSwap
    {
        get => _imuAxisSwap;
        set => SetProperty(ref _imuAxisSwap, value);
    }

    private int _externalEnable = 0;
    /// <summary>
    /// External enable mode: 0 = None, 1 = Switch, 2 = Button
    /// </summary>
    public int ExternalEnable
    {
        get => _externalEnable;
        set => SetProperty(ref _externalEnable, value);
    }

    // ============================================
    // Tab 7: Steering Algorithm Settings
    // ============================================

    private double _sideHillCompensation = 0.0;
    /// <summary>
    /// Side hill per degree compensation.
    /// Range: 0.0 - 1.0
    /// </summary>
    public double SideHillCompensation
    {
        get => _sideHillCompensation;
        set => SetProperty(ref _sideHillCompensation, value);
    }

    private bool _steerInReverse = false;
    /// <summary>
    /// Allow steering while driving in reverse.
    /// </summary>
    public bool SteerInReverse
    {
        get => _steerInReverse;
        set => SetProperty(ref _steerInReverse, value);
    }

    // ============================================
    // Tab 8: Speed Limits
    // ============================================

    private bool _manualTurnsEnabled = false;
    /// <summary>
    /// Enable manual turns feature.
    /// </summary>
    public bool ManualTurnsEnabled
    {
        get => _manualTurnsEnabled;
        set => SetProperty(ref _manualTurnsEnabled, value);
    }

    private double _manualTurnsSpeed = 12.0;
    /// <summary>
    /// Speed threshold for manual turns (km/h).
    /// </summary>
    public double ManualTurnsSpeed
    {
        get => _manualTurnsSpeed;
        set => SetProperty(ref _manualTurnsSpeed, value);
    }

    private double _minSteerSpeed = 0.0;
    /// <summary>
    /// Minimum speed to enable steering (km/h).
    /// </summary>
    public double MinSteerSpeed
    {
        get => _minSteerSpeed;
        set => SetProperty(ref _minSteerSpeed, value);
    }

    private double _maxSteerSpeed = 15.0;
    /// <summary>
    /// Maximum speed for full steering (km/h).
    /// </summary>
    public double MaxSteerSpeed
    {
        get => _maxSteerSpeed;
        set => SetProperty(ref _maxSteerSpeed, value);
    }

    // ============================================
    // Tab 9: Display Settings
    // ============================================

    private int _lineWidth = 2;
    /// <summary>
    /// Guidance line width in pixels.
    /// </summary>
    public int LineWidth
    {
        get => _lineWidth;
        set => SetProperty(ref _lineWidth, value);
    }

    private int _nudgeDistance = 20;
    /// <summary>
    /// Nudge distance in centimeters.
    /// </summary>
    public int NudgeDistance
    {
        get => _nudgeDistance;
        set => SetProperty(ref _nudgeDistance, value);
    }

    private int _refNudgeDistance = 5;
    /// <summary>
    /// Step of the Ref Nudge panel in centimeters (AgOpenGPS setAS_snapDistanceRef): moves the
    /// reference line itself, apart from <see cref="NudgeDistance"/>, which offsets the guidance line.
    /// </summary>
    public int RefNudgeDistance
    {
        get => _refNudgeDistance;
        set => SetProperty(ref _refNudgeDistance, Math.Clamp(value, 1, 500));
    }

    private double _nextGuidanceTime = 1.5;
    /// <summary>
    /// Next guidance line look-ahead time in seconds.
    /// </summary>
    public double NextGuidanceTime
    {
        get => _nextGuidanceTime;
        set => SetProperty(ref _nextGuidanceTime, value);
    }

    private int _cmPerPixel = 5;
    /// <summary>
    /// Centimeters per pixel for light bar.
    /// </summary>
    public int CmPerPixel
    {
        get => _cmPerPixel;
        set => SetProperty(ref _cmPerPixel, value);
    }

    private bool _lightbarEnabled = true;
    /// <summary>
    /// Enable light bar display.
    /// </summary>
    public bool LightbarEnabled
    {
        get => _lightbarEnabled;
        set => SetProperty(ref _lightbarEnabled, value);
    }

    private bool _steerBarEnabled = false;
    /// <summary>
    /// Enable steering bar display.
    /// </summary>
    public bool SteerBarEnabled
    {
        get => _steerBarEnabled;
        set => SetProperty(ref _steerBarEnabled, value);
    }

    private bool _guidanceBarOn = true;
    /// <summary>
    /// Guidance bar master on/off.
    /// </summary>
    public bool GuidanceBarOn
    {
        get => _guidanceBarOn;
        set => SetProperty(ref _guidanceBarOn, value);
    }

    // ============================================
    // PGN 251 Bitfield Helpers
    // ============================================

    /// <summary>
    /// Build Setting 0 byte for PGN 251.
    /// Bit 0: InvertWAS
    /// Bit 1: InvertRelays
    /// Bit 2: InvertMotor
    /// Bit 3: ADConverter (0=Diff, 1=Single)
    /// Bit 4: MotorDriver (0=IBT2, 1=Cytron)
    /// Bit 5-6: ExternalEnable (0=None, 1=Switch, 2=Button)
    /// Bit 7: TurnSensorEnabled
    /// </summary>
    public byte GetSetting0Byte()
    {
        byte result = 0;
        if (InvertWas) result |= 0x01;
        if (InvertRelays) result |= 0x02;
        if (InvertMotor) result |= 0x04;
        if (AdConverter == 1) result |= 0x08;
        if (MotorDriver == 1) result |= 0x10;
        result |= (byte)((ExternalEnable & 0x03) << 5);
        if (TurnSensorEnabled) result |= 0x80;
        return result;
    }

    /// <summary>
    /// Build Setting 1 byte for PGN 251.
    /// Bit 0: DanfossEnabled
    /// Bit 1: PressureSensorEnabled
    /// Bit 2: CurrentSensorEnabled
    /// Bit 3: ImuAxisSwap (0=X, 1=Y)
    /// </summary>
    public byte GetSetting1Byte()
    {
        byte result = 0;
        if (DanfossEnabled) result |= 0x01;
        if (PressureSensorEnabled) result |= 0x02;
        if (CurrentSensorEnabled) result |= 0x04;
        if (ImuAxisSwap == 1) result |= 0x08;
        return result;
    }

    /// <summary>
    /// Parse Setting 0 byte from PGN 251.
    /// </summary>
    public void SetFromSetting0Byte(byte value)
    {
        InvertWas = (value & 0x01) != 0;
        InvertRelays = (value & 0x02) != 0;
        InvertMotor = (value & 0x04) != 0;
        AdConverter = (value & 0x08) != 0 ? 1 : 0;
        MotorDriver = (value & 0x10) != 0 ? 1 : 0;
        ExternalEnable = (value >> 5) & 0x03;
        TurnSensorEnabled = (value & 0x80) != 0;
    }

    /// <summary>
    /// Parse Setting 1 byte from PGN 251.
    /// </summary>
    public void SetFromSetting1Byte(byte value)
    {
        DanfossEnabled = (value & 0x01) != 0;
        PressureSensorEnabled = (value & 0x02) != 0;
        CurrentSensorEnabled = (value & 0x04) != 0;
        ImuAxisSwap = (value & 0x08) != 0 ? 1 : 0;
    }

    // ============================================
    // Serialization (for profile persistence)
    // ============================================

    /// <summary>
    /// Create a DTO for JSON serialization.
    /// </summary>
    public AutoSteerConfigDto ToDto()
    {
        return new AutoSteerConfigDto
        {
            WasOffset = WasOffset,
            CountsPerDegree = CountsPerDegree,
            Ackermann = Ackermann,
            DeadzoneHeading = DeadzoneHeading,
            DeadzoneDelay = DeadzoneDelay,
            AcquireFactor = AcquireFactor,
            ProportionalGain = ProportionalGain,
            MaxPwm = MaxPwm,
            MinPwm = MinPwm,
            SideBalance = SideBalance,
            SideMinExtra = SideMinExtra,
            TurnSensorEnabled = TurnSensorEnabled,
            PressureSensorEnabled = PressureSensorEnabled,
            CurrentSensorEnabled = CurrentSensorEnabled,
            TurnSensorCounts = TurnSensorCounts,
            PressureTripPoint = PressureTripPoint,
            CurrentTripPoint = CurrentTripPoint,
            DanfossEnabled = DanfossEnabled,
            InvertWas = InvertWas,
            InvertMotor = InvertMotor,
            InvertRelays = InvertRelays,
            MotorDriver = MotorDriver,
            AdConverter = AdConverter,
            ImuAxisSwap = ImuAxisSwap,
            ExternalEnable = ExternalEnable,
            SideHillCompensation = SideHillCompensation,
            SteerInReverse = SteerInReverse,
            ManualTurnsEnabled = ManualTurnsEnabled,
            ManualTurnsSpeed = ManualTurnsSpeed,
            MinSteerSpeed = MinSteerSpeed,
            MaxSteerSpeed = MaxSteerSpeed,
            LineWidth = LineWidth,
            NudgeDistance = NudgeDistance,
            RefNudgeDistance = RefNudgeDistance,
            NextGuidanceTime = NextGuidanceTime,
            CmPerPixel = CmPerPixel,
            LightbarEnabled = LightbarEnabled,
            SteerBarEnabled = SteerBarEnabled,
            GuidanceBarOn = GuidanceBarOn
        };
    }

    /// <summary>
    /// Apply values from a DTO (loaded from JSON).
    /// </summary>
    public void ApplyFromDto(AutoSteerConfigDto dto)
    {
        WasOffset = dto.WasOffset;
        CountsPerDegree = dto.CountsPerDegree;
        Ackermann = dto.Ackermann;
        DeadzoneHeading = dto.DeadzoneHeading;
        DeadzoneDelay = dto.DeadzoneDelay;
        AcquireFactor = dto.AcquireFactor;
        ProportionalGain = dto.ProportionalGain;
        MaxPwm = dto.MaxPwm;
        MinPwm = dto.MinPwm;
        SideBalance = dto.SideBalance;
        SideMinExtra = dto.SideMinExtra;
        TurnSensorEnabled = dto.TurnSensorEnabled;
        PressureSensorEnabled = dto.PressureSensorEnabled;
        CurrentSensorEnabled = dto.CurrentSensorEnabled;
        TurnSensorCounts = dto.TurnSensorCounts;
        PressureTripPoint = dto.PressureTripPoint;
        CurrentTripPoint = dto.CurrentTripPoint;
        DanfossEnabled = dto.DanfossEnabled;
        InvertWas = dto.InvertWas;
        InvertMotor = dto.InvertMotor;
        InvertRelays = dto.InvertRelays;
        MotorDriver = dto.MotorDriver;
        AdConverter = dto.AdConverter;
        ImuAxisSwap = dto.ImuAxisSwap;
        ExternalEnable = dto.ExternalEnable;
        SideHillCompensation = dto.SideHillCompensation;
        SteerInReverse = dto.SteerInReverse;
        ManualTurnsEnabled = dto.ManualTurnsEnabled;
        ManualTurnsSpeed = dto.ManualTurnsSpeed;
        MinSteerSpeed = dto.MinSteerSpeed;
        MaxSteerSpeed = dto.MaxSteerSpeed;
        LineWidth = dto.LineWidth;
        NudgeDistance = dto.NudgeDistance;
        RefNudgeDistance = dto.RefNudgeDistance;
        NextGuidanceTime = dto.NextGuidanceTime;
        CmPerPixel = dto.CmPerPixel;
        LightbarEnabled = dto.LightbarEnabled;
        SteerBarEnabled = dto.SteerBarEnabled;
        GuidanceBarOn = dto.GuidanceBarOn;
    }

    // ============================================
    // Reset to Defaults
    // ============================================

    /// <summary>
    /// Reset all settings to factory defaults.
    /// </summary>
    /// <summary>The steer page back to AgOpenGPS's defaults (its Settings.cs values; FormSteer's own
    /// reset button sets max steer 45 and acquire 0.85, which its defaults don't): checklist 10.7.</summary>
    public void ResetToDefaults()
    {
        // Tab 2: Steering Sensor
        WasOffset = 3;
        CountsPerDegree = 110;
        Ackermann = 100;

        // Tab 3: Deadzone / Timing
        DeadzoneHeading = 0.1;
        DeadzoneDelay = 5;
        AcquireFactor = 0.9;

        // Tab 4: Gain / PWM
        ProportionalGain = 50;
        MaxPwm = 180;
        MinPwm = 25;
        SideBalance = 0;
        SideMinExtra = 0;

        // Tab 5: Turn Sensors
        TurnSensorEnabled = false;
        PressureSensorEnabled = false;
        CurrentSensorEnabled = false;
        TurnSensorCounts = 255;
        PressureTripPoint = 0;
        CurrentTripPoint = 0;

        // Tab 6: Hardware Config
        DanfossEnabled = false;
        InvertWas = false;
        InvertMotor = false;
        InvertRelays = false;
        MotorDriver = 0;
        AdConverter = 0;
        ImuAxisSwap = 0;
        ExternalEnable = 0;

        // Tab 7: Algorithm
        SideHillCompensation = 0.0;
        SteerInReverse = false;

        // Tab 8: Speed Limits
        ManualTurnsEnabled = false;
        ManualTurnsSpeed = 12.0;
        MinSteerSpeed = 0.0;
        MaxSteerSpeed = 15.0;

        // Tab 9: Display
        LineWidth = 2;
        NudgeDistance = 20;
        RefNudgeDistance = 5;
        NextGuidanceTime = 1.5;
        CmPerPixel = 5;
        LightbarEnabled = true;
        SteerBarEnabled = false;
        GuidanceBarOn = true;
    }
}

/// <summary>
/// DTO for AutoSteerConfig JSON serialization.
/// </summary>
public record AutoSteerConfigDto
{
    // Tab 2: Steering Sensor
    public int WasOffset { get; init; } = 3;
    public double CountsPerDegree { get; init; } = 110;
    public int Ackermann { get; init; } = 100;

    // Tab 3: Deadzone / Timing
    public double DeadzoneHeading { get; init; } = 0.1;
    public int DeadzoneDelay { get; init; } = 5;
    public double AcquireFactor { get; init; } = 0.9;

    // Tab 4: Gain / PWM
    public int ProportionalGain { get; init; } = 50;
    public int MaxPwm { get; init; } = 180;
    public int MinPwm { get; init; } = 25;
    /// <summary>Left / right balance (<see cref="AutoSteerConfig.SideBalance"/>); 0 in a file saved before it.</summary>
    public int SideBalance { get; init; }
    /// <summary>One side's extra Minimum To Move (<see cref="AutoSteerConfig.SideMinExtra"/>); 0 in a file saved before it.</summary>
    public int SideMinExtra { get; init; }

    // Tab 5: Turn Sensors
    public bool TurnSensorEnabled { get; init; } = false;
    public bool PressureSensorEnabled { get; init; } = false;
    public bool CurrentSensorEnabled { get; init; } = false;
    public int TurnSensorCounts { get; init; } = 255;
    public int PressureTripPoint { get; init; } = 0;
    public int CurrentTripPoint { get; init; } = 0;

    // Tab 6: Hardware Config
    public bool DanfossEnabled { get; init; } = false;
    public bool InvertWas { get; init; } = false;
    public bool InvertMotor { get; init; } = false;
    public bool InvertRelays { get; init; } = false;
    public int MotorDriver { get; init; } = 0;
    public int AdConverter { get; init; } = 0;
    public int ImuAxisSwap { get; init; } = 0;
    public int ExternalEnable { get; init; } = 0;

    // Tab 7: Algorithm
    public double SideHillCompensation { get; init; } = 0.0;
    public bool SteerInReverse { get; init; } = false;

    // Tab 8: Speed Limits
    public bool ManualTurnsEnabled { get; init; } = false;
    public double ManualTurnsSpeed { get; init; } = 12.0;
    public double MinSteerSpeed { get; init; } = 0.0;
    public double MaxSteerSpeed { get; init; } = 15.0;

    // Tab 9: Display
    public int LineWidth { get; init; } = 2;
    public int NudgeDistance { get; init; } = 20;
    public int RefNudgeDistance { get; init; } = 5;
    public double NextGuidanceTime { get; init; } = 1.5;
    public int CmPerPixel { get; init; } = 5;
    public bool LightbarEnabled { get; init; } = true;
    public bool SteerBarEnabled { get; init; } = false;
    public bool GuidanceBarOn { get; init; } = true;
}
