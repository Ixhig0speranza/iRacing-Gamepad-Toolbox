namespace IRacingGamepadToolbox.Core.Models;

public enum EffectTarget
{
    LeftTrigger = 0,
    RightTrigger = 1,
    BodyRumble = 2
}

/// <summary>
/// Single-node evaluation result prior to mixing and mastering.
/// </summary>
public readonly record struct EffectOutput
{
    public static EffectOutput Zero => default;

    /// <summary>Normalized live level for UI meters [0, 1].</summary>
    public float MeterLevel { get; init; }

    /// <summary>Low-frequency body motor contribution [0, 1] (body nodes).</summary>
    public float BodyLow { get; init; }

    /// <summary>High-frequency body motor contribution [0, 1] (body nodes).</summary>
    public float BodyHigh { get; init; }

    /// <summary>Trigger vibration amplitude [0, 1] (trigger nodes).</summary>
    public float TriggerVibrationAmplitude { get; init; }

    /// <summary>Preferred trigger vibration frequency in Hz (DS5 native; Xbox adapts pulse duty).</summary>
    public float TriggerVibrationFrequencyHz { get; init; }

    /// <summary>Preferred trigger vibration start travel [0, 1].</summary>
    public float TriggerStartPosition { get; init; }

    /// <summary>Trigger resistance/damping intensity [0, 1] (DS5 only).</summary>
    public float TriggerResistanceStrength { get; init; }

    /// <summary>Optional progressive end-of-travel resistance intensity [0, 1] (DS5 only).</summary>
    public float TriggerResistanceEndStrength { get; init; }

    /// <summary>Priority weight for resolving simultaneous trigger vibrations.</summary>
    public int Priority { get; init; }
}

/// <summary>
/// Per-effect settings for a trigger vibration card (L2/LT or R2/RT).
/// </summary>
public sealed record TriggerVibrationEffectConfig
{
    public bool Enabled { get; init; } = true;
    /// <summary>Gain in [0.0, 2.0] (0% - 200%).</summary>
    public float Gain { get; init; } = 1.0f;
    /// <summary>Activation threshold in [0.0, 0.95].</summary>
    public float Threshold { get; init; } = 0.08f;
    public float MinFrequencyHz { get; init; } = 14f;
    public float MaxFrequencyHz { get; init; } = 36f;
    /// <summary>Optional pulse duration in milliseconds (used by gear shift kick).</summary>
    public float PulseDurationMs { get; init; } = 90f;
}

/// <summary>
/// DualSense-only trigger physical damping / resistance configuration.
/// Automatically ignored and grayed out in UI on Xbox One / XInput devices.
/// </summary>
public sealed record TriggerDampingConfig
{
    public bool Enabled { get; init; } = true;
    /// <summary>Base resistance strength [0, 1].</summary>
    public float BaseStrength { get; init; } = 0.25f;
    /// <summary>Trigger travel start position [0, 0.8].</summary>
    public float StartPosition { get; init; } = 0.10f;
    /// <summary>Dynamic stiffening ratio driven by brake pressure/decel or cornering grip limit [0, 1.5].</summary>
    public float DynamicStiffening { get; init; } = 0.55f;
}

/// <summary>
/// Per-effect settings for a body rumble mixer channel.
/// </summary>
public sealed record BodyEffectConfig
{
    public bool Enabled { get; init; } = true;
    /// <summary>Channel gain in [0.0, 2.0].</summary>
    public float Gain { get; init; } = 1.0f;
    /// <summary>Motor balance: 0.0 = 100% left low-freq motor, 0.5 = balanced, 1.0 = 100% right high-freq motor.</summary>
    public float HighLowBalance { get; init; } = 0.5f;
}

public sealed record LeftTriggerEffectsConfig
{
    public TriggerVibrationEffectConfig AbsPulse { get; init; } = new() { MinFrequencyHz = 12f, MaxFrequencyHz = 22f, Threshold = 0.05f };
    public TriggerVibrationEffectConfig NonAbsLockup { get; init; } = new() { MinFrequencyHz = 10f, MaxFrequencyHz = 20f, Threshold = 0.10f };
    public TriggerVibrationEffectConfig BrakeOnKerb { get; init; } = new() { MinFrequencyHz = 14f, MaxFrequencyHz = 26f, Threshold = 0.12f, Gain = 0.85f };
    public TriggerDampingConfig ProgressiveDamping { get; init; } = new() { BaseStrength = 0.34f, StartPosition = 0.06f, DynamicStiffening = 0.85f };
}

public sealed record RightTriggerEffectsConfig
{
    public TriggerVibrationEffectConfig TractionControl { get; init; } = new() { MinFrequencyHz = 16f, MaxFrequencyHz = 32f, Threshold = 0.05f };
    public TriggerVibrationEffectConfig Wheelspin { get; init; } = new() { MinFrequencyHz = 14f, MaxFrequencyHz = 30f, Threshold = 0.12f };
    public TriggerVibrationEffectConfig PowerOversteer { get; init; } = new() { MinFrequencyHz = 18f, MaxFrequencyHz = 35f, Threshold = 0.18f };
    public TriggerVibrationEffectConfig GearShiftKick { get; init; } = new() { MinFrequencyHz = 24f, MaxFrequencyHz = 24f, Threshold = 0.01f, PulseDurationMs = 150f, Gain = 1.15f };
    public TriggerVibrationEffectConfig RedlineCue { get; init; } = new() { MinFrequencyHz = 30f, MaxFrequencyHz = 40f, Threshold = 0.86f, Gain = 0.65f };
    public TriggerDampingConfig ThrottleDamping { get; init; } = new() { BaseStrength = 0.16f, StartPosition = 0.12f, DynamicStiffening = 0.45f };
}

/// <summary>
/// Independent Xbox One / Series X|S Impulse Trigger eccentric-motor shaping and pedal-load mapping settings.
/// Completely decoupled from DualSense adaptive-gear damping parameters.
/// </summary>
public sealed record XboxOneTriggerConfig
{
    /// <summary>Independent LT brake trigger motor master gain [0.0, 3.0] (0% - 300%).</summary>
    public float LeftTriggerGain { get; init; } = 1.50f;
    /// <summary>Independent RT throttle trigger motor master gain [0.0, 3.0] (0% - 300%).</summary>
    public float RightTriggerGain { get; init; } = 1.45f;
    /// <summary>Eccentric motor startup deadzone compensation [0.0, 0.45] so tiny Xbox trigger motors spin up crisply.</summary>
    public float MotorStartupFloor { get; init; } = 0.30f;
    /// <summary>Nonlinear motor response curve exponent [0.4, 2.0] (<1 punchier, >1 progressive).</summary>
    public float ResponseGamma { get; init; } = 0.80f;
    /// <summary>Pulse contrast [0.0, 1.0] for ABS/TC/lockup hard-gated beat (>=0.70 drops trough to true 0%).</summary>
    public float PulseContrast { get; init; } = 0.85f;
    /// <summary>Maps heavy braking pedal load/decel into smooth progressive LT rumble (independent of DS5 PureVibrationMode).</summary>
    public bool EnableBrakeLoadRumble { get; init; } = true;
    /// <summary>Brake pedal load rumble gain [0.0, 1.5].</summary>
    public float BrakeLoadGain { get; init; } = 0.75f;
    /// <summary>Maps cornering grip limit while on throttle into progressive RT rumble.</summary>
    public bool EnableThrottleGripLimitRumble { get; init; } = true;
    /// <summary>Throttle grip limit rumble gain [0.0, 1.5].</summary>
    public float ThrottleGripLimitGain { get; init; } = 0.70f;
}

public sealed record TriggerHapticsConfig
{
    public bool MasterEnabled { get; init; } = true;
    public float MasterGain { get; init; } = 1.0f;
    /// <summary>When true, disables all base & dynamic resistance damping while preserving pure vibration effects.</summary>
    public bool PureVibrationMode { get; init; }
    public LeftTriggerEffectsConfig LeftTrigger { get; init; } = new();
    public RightTriggerEffectsConfig RightTrigger { get; init; } = new();
    /// <summary>Independent Xbox One impulse trigger motor shaper & pedal-load rumble configuration.</summary>
    public XboxOneTriggerConfig XboxOne { get; init; } = new();
}

public sealed record BodyRumbleConfig
{
    public bool MasterEnabled { get; init; } = true;
    public float MasterGain { get; init; } = 1.0f;
    public float LeftLowMotorGain { get; init; } = 1.0f;
    public float RightHighMotorGain { get; init; } = 1.25f;
    public float ResponseGamma { get; init; } = 1.0f;
    public float SmoothingTimeMs { get; init; } = 22f;
    public float LowSpeedMuteKph { get; init; } = 3.0f;
    /// <summary>Gain for direct 360 Hz -> 48 kHz iRacing sub-tick road &amp; steering-rack micro-detail [0.0, 2.0].</summary>
    public float RoadDetailGain { get; init; } = 1.0f;

    // Independent Left/Right grip spatial panning for kerbs, suspension impacts, and tire slip.
    // Straight-line symmetric cues keep pure Low-Mass / High-Detail motor separation;
    // one-sided kerbs, bumps, and cornering tire slip isolate crisply onto the active Left or Right grip.
    public bool EnableLeftRightSpatialPan { get; init; } = true;
    /// <summary>Spatial pan blend for tire slip / scrub / understeer / oversteer / lockup [0, 1].</summary>
    public float TireSlipPanStrength { get; init; } = 0.95f;
    /// <summary>Spatial pan blend for left/right kerb & suspension impact [0, 1].</summary>
    public float KerbImpactPanStrength { get; init; } = 0.92f;
    /// <summary>Perceptual balance multiplier boosting lighter high-freq motor relative to heavy low-freq motor [0.5, 1.5].</summary>
    public float AsymmetricMotorCompensation { get; init; } = 1.15f;

    public BodyEffectConfig GripTension { get; init; } = new() { Gain = 0.85f, HighLowBalance = 0.25f };
    public BodyEffectConfig Understeer { get; init; } = new() { Gain = 1.30f, HighLowBalance = 0.80f };
    public BodyEffectConfig Oversteer { get; init; } = new() { Gain = 1.35f, HighLowBalance = 0.45f };
    public BodyEffectConfig BrakeLockupAbs { get; init; } = new() { Gain = 0.35f, HighLowBalance = 0.50f };
    public BodyEffectConfig Wheelspin { get; init; } = new() { Gain = 0.75f, HighLowBalance = 0.80f };
    public BodyEffectConfig TireScrub { get; init; } = new() { Gain = 0.55f, HighLowBalance = 0.35f };
    public BodyEffectConfig KerbAndOffTrack { get; init; } = new() { Gain = 1.85f, HighLowBalance = 0.55f };
    public BodyEffectConfig SuspensionImpact { get; init; } = new() { Gain = 2.00f, HighLowBalance = 0.15f };
    // Disabled by default so flat straightaway cruising stays silent (especially on sensitive DS5 voice-coil actuators)
    // and never masks left/right tire-slip separation. Users can enable manually in Body Rumble if desired.
    public BodyEffectConfig EngineRpm { get; init; } = new() { Enabled = false, Gain = 0.20f, HighLowBalance = 0.45f };
    public BodyEffectConfig BrakePitchLoad { get; init; } = new() { Gain = 0.60f, HighLowBalance = 0.20f };
}
