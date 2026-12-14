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
/// Unified 4-channel haptic output frame submitted to the active <see cref="Contracts.IHapticBackend"/>.
/// DualSense backends consume <see cref="LeftTrigger"/> / <see cref="RightTrigger"/> (gear damping + Hz vibration);
/// Xbox One backends consume the independently shaped <see cref="LeftTriggerImpulse"/> / <see cref="RightTriggerImpulse"/>
/// eccentric motor intensities (when >= 0), keeping DS5 and Xbox One trigger pipelines strictly decoupled.
/// </summary>
public readonly record struct HapticFrame(
    float BodyLowMotor,
    float BodyHighMotor,
    TriggerCommand LeftTrigger,
    TriggerCommand RightTrigger,
    float LeftTriggerImpulse = -1f,
    float RightTriggerImpulse = -1f)
{
    public static HapticFrame Zero { get; } = new(0f, 0f, TriggerCommand.Released, TriggerCommand.Released, 0f, 0f);
}
