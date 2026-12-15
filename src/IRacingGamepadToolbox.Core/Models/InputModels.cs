namespace IRacingGamepadToolbox.Core.Models;

[Flags]
public enum GamepadButtons : uint
{
    None = 0,
    DPadUp = 1u << 0,
    DPadDown = 1u << 1,
    DPadLeft = 1u << 2,
    DPadRight = 1u << 3,
    Start = 1u << 4,
    Back = 1u << 5,
    LeftThumb = 1u << 6,
    RightThumb = 1u << 7,
    LeftShoulder = 1u << 8,
    RightShoulder = 1u << 9,
    Guide = 1u << 10,
    A = 1u << 12,
    B = 1u << 13,
    X = 1u << 14,
    Y = 1u << 15,

    // DualSense / DualSense Edge extended hardware buttons (upper non-XInput bits)
    TouchpadClick = 1u << 16,
    MicMute = 1u << 17,
    DualSenseFnLeft = 1u << 18,
    DualSenseFnRight = 1u << 19,
    DualSensePaddleLeft = 1u << 20,
    DualSensePaddleRight = 1u << 21
}

/// <summary>
/// Raw normalized physical controller state read at >=250 Hz.
/// Sticks are in [-1, 1]; triggers are in [0, 1].
/// </summary>
public readonly record struct RawGamepadState(
    float LeftStickX,
    float LeftStickY,
    float RightStickX,
    float RightStickY,
    float LeftTrigger,
    float RightTrigger,
    GamepadButtons Buttons,
    long TimestampTicks);

/// <summary>
/// Post-calibration, deadzone, smoothing, and curve-mapped state sent to ViGEmBus virtual X360.
/// </summary>
public readonly record struct RemappedGamepadState(
    float LeftStickX,
    float LeftStickY,
    float RightStickX,
    float RightStickY,
    float LeftTrigger,
    float RightTrigger,
    GamepadButtons Buttons,
    long TimestampTicks)
{
    public static RemappedGamepadState Neutral { get; } = new(0f, 0f, 0f, 0f, 0f, 0f, GamepadButtons.None, 0L);
}

public readonly record struct CurvePoint(double X, double Y);

public enum DeadzoneMode
{
    Radial = 0,
    Axial = 1
}

public enum CurveMode
{
    Linear = 0,
    Power = 1,
    SCurve = 2,
    CustomPchip = 3
}

public sealed record AxisCurveSettings
{
    public CurveMode Mode { get; init; } = CurveMode.CustomPchip;
    public double Gamma { get; init; } = 1.0;
    public double SCurveStrength { get; init; } = 0.35;
    public IReadOnlyList<CurvePoint> ControlPoints { get; init; } =
    [
        new CurvePoint(0.0, 0.0),
        new CurvePoint(0.25, 0.25),
        new CurvePoint(0.50, 0.50),
        new CurvePoint(0.75, 0.75),
        new CurvePoint(1.0, 1.0)
    ];
}

public sealed record StickTuningConfig
{
    public float CenterOffsetX { get; init; }
    public float CenterOffsetY { get; init; }
    public float InnerDeadzone { get; init; } = 0.04f;
    public float OuterSaturation { get; init; } = 0.98f;
    public DeadzoneMode DeadzoneMode { get; init; } = DeadzoneMode.Radial;
    public float AntiDeadzone { get; init; }
    public float Smoothing { get; init; }
    public float SensitivityScaleX { get; init; } = 1.0f;
    public float SensitivityScaleY { get; init; } = 1.0f;

    /// <summary>
    /// Pure manual maximum X-axis output ceiling in [0.15, 1.0] (15% - 100%).
    /// Smoothly caps full-lock steering output so pushing the stick to its stop reaches exactly this fraction.
    /// </summary>
    public float MaxOutputX { get; init; } = 1.0f;

    /// <summary>
    /// Pure manual speed-proportional steering gain attenuation in [0, 0.80] (0 = off, LMU-style high-speed steadiness).
    /// Strictly scales user stick magnitude only; NEVER injects automatic countersteer.
    /// </summary>
    public float SpeedSensitivity { get; init; }
    public float SpeedSensitivityReferenceKph { get; init; } = 220f;

    /// <summary>
    /// Optional steering slew-rate limiter in stick units per second (0 = unlimited). Smooths thumb snap without auto-steering.
    /// </summary>
    public float SteeringRateLimit { get; init; }
    public float SteeringReturnRateMultiplier { get; init; } = 1.0f;

    public AxisCurveSettings Curve { get; init; } = new();
}

public sealed record TriggerAxisTuningConfig
{
    public float InnerDeadzone { get; init; } = 0.02f;
    public float OuterSaturation { get; init; } = 0.98f;
    public float AntiDeadzone { get; init; }
    public float Smoothing { get; init; }
    public AxisCurveSettings Curve { get; init; } = new();
}

public sealed record InputRemapperConfig
{
    /// <summary>When false, software runs in Haptics-Only Mode without opening ViGEmBus virtual gamepad.</summary>
    public bool EnableVirtualRemapper { get; init; }
    public int TargetPollRateHz { get; init; } = 250;
    public StickTuningConfig LeftStick { get; init; } = new();
    public StickTuningConfig RightStick { get; init; } = new();
    public TriggerAxisTuningConfig LeftTrigger { get; init; } = new();
    public TriggerAxisTuningConfig RightTrigger { get; init; } = new();
}
