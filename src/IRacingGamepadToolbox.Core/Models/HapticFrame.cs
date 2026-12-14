namespace IRacingGamepadToolbox.Core.Models;

public enum ControllerFamily
{
    Unknown = 0,
    DualSense = 1,
    XboxOne = 2,
    GenericXInput = 3
}

public enum ControllerTransport
{
    None = 0,
    UsbHid = 1,
    BluetoothHid = 2,
    DsxUdp = 3,
    GameInput = 4,
    XInput = 5
}

public enum TriggerResistanceMode
{
    Off = 0,
    Continuous = 1,
    Progressive = 2
}

/// <summary>
/// Hardware and transport capabilities reported honestly by an <see cref="Contracts.IHapticBackend"/>.
/// </summary>
public sealed record HapticCapabilities
{
    public static HapticCapabilities None { get; } = new();

    public ControllerFamily Family { get; init; } = ControllerFamily.Unknown;
    public ControllerTransport Transport { get; init; } = ControllerTransport.None;
    public bool HasBodyMotors { get; init; }
    public bool HasTriggerRumble { get; init; }
    public bool HasAdaptiveResistance { get; init; }
    public bool SupportsBackgroundTriggerHaptics { get; init; }
    public int? BatteryPercent { get; init; }
    public string CapabilityNote { get; init; } = string.Empty;
}

/// <summary>
/// Trigger vibration request (maps to DS5 0x26 frequency vibration or Xbox One impulse motor pulse/amplitude).
/// </summary>
public readonly record struct TriggerVibrationCommand(
    float Amplitude,
    float FrequencyHz,
    float StartPosition = 0.08f,
    float DutyCycle = 0.55f);

/// <summary>
/// Trigger physical resistance/damping request (DualSense adaptive gear mechanism only).
/// </summary>
public readonly record struct TriggerResistanceCommand(
    TriggerResistanceMode Mode,
    float StartPosition,
    float Strength,
    float EndStrength = 0f);

/// <summary>
/// Combined command for one trigger (L2/LT or R2/RT).
/// </summary>
public readonly record struct TriggerCommand(
    TriggerResistanceCommand Resistance,
    TriggerVibrationCommand Vibration)
{
    public static TriggerCommand Released { get; } = new(
        new TriggerResistanceCommand(TriggerResistanceMode.Off, 0f, 0f, 0f),
        new TriggerVibrationCommand(0f, 0f, 0f, 0f));
}

/// <summary>
/// Zero-allocation 6-sample 360 Hz sub-tick physical waveform slice captured from one 60 Hz iRacing tick.
/// </summary>
public readonly record struct SubTickWave6(
    float S0,
    float S1,
    float S2,
    float S3,
    float S4,
    float S5,
    bool IsValid = false)
{
    public float Sample(int index) => index switch
    {
        0 => S0,
        1 => S1,
        2 => S2,
        3 => S3,
        4 => S4,
        _ => S5
    };
}

/// <summary>
/// Per-channel physical dynamics snapshot carried alongside scalar motor levels so high-definition
/// 48 kHz voice-coil backends (DualSense / DualSense Edge USB Audio ch 3 &amp; 4) can synthesize distinct,
/// alias-free multi-band tactile textures AND directly replay iRacing's real 360 Hz sub-tick road/FFB waveforms.
/// </summary>
public readonly record struct HdHapticsSnapshot(
    bool HasRichChannels,
    float MasterGain,
    float LeftGripGain,
    float RightGripGain,
    float SpeedKph,
    float GripTension,
    float Understeer,
    float Oversteer,
    float TireScrub,
    float TireSlipBias,
    float KerbEnergy,
    float KerbPitchHz,
    float KerbSideBias,
    float OffTrackRoughness,
    float SuspensionImpact,
    float ImpactSideBias,
    float BrakeLockupAbs,
    bool AbsActive,
    float LockupSideBias,
    float Wheelspin,
    float ShiftKick,
    float BrakePitchLoad,
    float EngineRpm,
    float NormalizedRpm,
    bool EnableSpatialPan,
    float TireSlipPanStrength,
    float KerbImpactPanStrength,
    int TelemetryTick = 0,
    float GripUtilization = 0f,
    SubTickWave6 RoadWaveLeft360 = default,
    SubTickWave6 RoadWaveRight360 = default,
    SubTickWave6 SteerFfbWave360 = default,
    float RoadDetailGain = 1.0f);

/// <summary>
/// Unified 4-channel haptic output frame submitted to the active <see cref="Contracts.IHapticBackend"/>.
/// DualSense backends consume <see cref="LeftTrigger"/> / <see cref="RightTrigger"/> (gear damping + Hz vibration)
/// and optionally <see cref="HdHaptics"/> for 48 kHz USB Audio HD voice-coil synthesis;
/// Xbox One backends consume the independently shaped <see cref="LeftTriggerImpulse"/> / <see cref="RightTriggerImpulse"/>
/// eccentric motor intensities (when >= 0), keeping DS5 and Xbox One trigger pipelines strictly decoupled.
/// </summary>
public readonly record struct HapticFrame(
    float BodyLowMotor,
    float BodyHighMotor,
    TriggerCommand LeftTrigger,
    TriggerCommand RightTrigger,
    float LeftTriggerImpulse = -1f,
    float RightTriggerImpulse = -1f,
    HdHapticsSnapshot HdHaptics = default)
{
    public static HapticFrame Zero { get; } = new(0f, 0f, TriggerCommand.Released, TriggerCommand.Released, 0f, 0f, default);
}
