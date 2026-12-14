using System.Text.Json;
using System.Text.Json.Serialization;

namespace IRacingGamepadToolbox.Core.Models;

[JsonConverter(typeof(PreferredTriggerRouteJsonConverter))]
public enum PreferredTriggerRoute
{
    Auto = 0,
    DualSenseNativeHid = 1,
    DsxUdp = 2,
    XboxOneNative = 3,
    XInputFallback = 5
}

/// <summary>
/// Backward-compatible JSON converter that transparently migrates legacy v0.1-v0.3 route values
/// (DsxUdp -> Auto, XboxOneAuto / XboxOneBluetoothHid / XboxOneGameInput -> XboxOneNative).
/// </summary>
public sealed class PreferredTriggerRouteJsonConverter : JsonConverter<PreferredTriggerRoute>
{
    public override PreferredTriggerRoute Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
        {
            return num switch
            {
                1 => PreferredTriggerRoute.DualSenseNativeHid,
                2 => PreferredTriggerRoute.DsxUdp,
                3 or 4 or 6 => PreferredTriggerRoute.XboxOneNative,
                5 => PreferredTriggerRoute.XInputFallback,
                _ => PreferredTriggerRoute.Auto
            };
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            string? text = reader.GetString()?.Trim();
            if (string.IsNullOrEmpty(text))
                return PreferredTriggerRoute.Auto;

            if (text.Equals("DualSenseNativeHid", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("DS5", StringComparison.OrdinalIgnoreCase))
                return PreferredTriggerRoute.DualSenseNativeHid;

            if (text.Equals("DsxUdp", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("DS5Wireless", StringComparison.OrdinalIgnoreCase))
                return PreferredTriggerRoute.DsxUdp;

            if (text.Equals("XboxOneNative", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("XboxOneAuto", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("XboxOneBluetoothHid", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("XboxOneGameInput", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("XboxOne", StringComparison.OrdinalIgnoreCase))
                return PreferredTriggerRoute.XboxOneNative;

            if (text.Equals("XInputFallback", StringComparison.OrdinalIgnoreCase))
                return PreferredTriggerRoute.XInputFallback;

            return PreferredTriggerRoute.Auto;
        }

        return PreferredTriggerRoute.Auto;
    }

    public override void Write(Utf8JsonWriter writer, PreferredTriggerRoute value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

/// <summary>
/// Complete tunable profile persisted as JSON and hot-swapped atomically into real-time loops.
/// </summary>
public sealed record AppProfile
{
    public string Id { get; init; } = "gt3-abs";
    public string Name { get; init; } = "GT3 / 带 ABS 默认";
    public string Description { get; init; } = string.Empty;
    /// <summary>Case-insensitive substrings matched against iRacing CarPath or CarScreenName.</summary>
    public IReadOnlyList<string> CarMatchKeywords { get; init; } = [];
    public InputRemapperConfig Input { get; init; } = new();
    public TriggerHapticsConfig Triggers { get; init; } = new();
    /// <summary>
    /// Dedicated trigger parameters auto-selected whenever an Xbox One / XInput controller is detected.
    /// When null (older JSON files), automatically derived from <see cref="Triggers"/> with Xbox-calibrated defaults.
    /// </summary>
    public TriggerHapticsConfig? XboxTriggers { get; init; }
    public BodyRumbleConfig Body { get; init; } = new();

    public TriggerHapticsConfig GetEffectiveTriggers(ControllerFamily family)
    {
        if (family is ControllerFamily.XboxOne or ControllerFamily.GenericXInput)
            return XboxTriggers ?? BuildDefaultXboxTriggers(Triggers);
        return Triggers;
    }

    public AppProfile WithTriggersForFamily(ControllerFamily family, TriggerHapticsConfig updated)
    {
        if (family is ControllerFamily.XboxOne or ControllerFamily.GenericXInput)
            return this with { XboxTriggers = updated };
        return this with { Triggers = updated };
    }

    public static TriggerHapticsConfig BuildDefaultXboxTriggers(TriggerHapticsConfig ds5Base) => new()
    {
        MasterEnabled = ds5Base.MasterEnabled,
        MasterGain = Math.Clamp(Math.Max(ds5Base.MasterGain, 1.35f), 0f, 2.5f),
        PureVibrationMode = true,
        LeftTrigger = new LeftTriggerEffectsConfig
        {
            AbsPulse = ds5Base.LeftTrigger.AbsPulse with { Gain = Math.Clamp(Math.Max(ds5Base.LeftTrigger.AbsPulse.Gain, 1.25f), 0f, 2f) },
            NonAbsLockup = ds5Base.LeftTrigger.NonAbsLockup with { Gain = Math.Clamp(Math.Max(ds5Base.LeftTrigger.NonAbsLockup.Gain, 1.25f), 0f, 2f) },
            BrakeOnKerb = ds5Base.LeftTrigger.BrakeOnKerb with { Gain = Math.Clamp(Math.Max(ds5Base.LeftTrigger.BrakeOnKerb.Gain, 0.95f), 0f, 2f) },
            ProgressiveDamping = ds5Base.LeftTrigger.ProgressiveDamping with { Enabled = false }
        },
        RightTrigger = new RightTriggerEffectsConfig
        {
            TractionControl = ds5Base.RightTrigger.TractionControl with { Gain = Math.Clamp(Math.Max(ds5Base.RightTrigger.TractionControl.Gain, 1.25f), 0f, 2f) },
            Wheelspin = ds5Base.RightTrigger.Wheelspin with { Gain = Math.Clamp(Math.Max(ds5Base.RightTrigger.Wheelspin.Gain, 1.20f), 0f, 2f) },
            PowerOversteer = ds5Base.RightTrigger.PowerOversteer with { Gain = Math.Clamp(Math.Max(ds5Base.RightTrigger.PowerOversteer.Gain, 1.20f), 0f, 2f) },
            GearShiftKick = ds5Base.RightTrigger.GearShiftKick with
            {
                Gain = Math.Clamp(Math.Max(ds5Base.RightTrigger.GearShiftKick.Gain, 1.25f), 0f, 2f),
                PulseDurationMs = Math.Max(ds5Base.RightTrigger.GearShiftKick.PulseDurationMs, 140f)
            },
            RedlineCue = ds5Base.RightTrigger.RedlineCue with { Gain = Math.Clamp(Math.Max(ds5Base.RightTrigger.RedlineCue.Gain, 0.75f), 0f, 2f) },
            ThrottleDamping = ds5Base.RightTrigger.ThrottleDamping with { Enabled = false }
        },
        XboxOne = ds5Base.XboxOne ?? new XboxOneTriggerConfig()
    };
}

/// <summary>
/// Application-wide settings persisted alongside user profiles.
/// </summary>
public sealed record AppSettings
{
    public PreferredTriggerRoute TriggerRoute { get; init; } = PreferredTriggerRoute.Auto;
    public bool AutoSwitchProfileByCar { get; init; } = true;
    public string ActiveProfileId { get; init; } = "iracing-native";
    public bool MinimizeToTray { get; init; }
    public bool StartWithWindows { get; init; }
    public string? CustomIconPath { get; init; }
    /// <summary>When true, wired DualSense / DualSense Edge uses 48 kHz 4-channel WASAPI voice-coil direct drive (with automatic HID fallback).</summary>
    public bool EnableUsbHdHaptics { get; init; } = true;
    /// <summary>When true, holding DualSense Edge Fn + D-Pad adjusts master gain (Up/Down) or cycles presets (Left/Right) blind in-game.</summary>
    public bool EnableDseFnShortcuts { get; init; } = true;
    /// <summary>UI display language ("zh-CN" or "en-US").</summary>
    public string Language { get; init; } = "zh-CN";
    /// <summary>DSX v3 UDP target host for DS5 Wireless route.</summary>
    public string DsxHost { get; init; } = "127.0.0.1";
    /// <summary>DSX v3 UDP incoming port (default 6969).</summary>
    public int DsxPort { get; init; } = 6969;
    /// <summary>DSX controller index (default 0).</summary>
    public int DsxControllerIndex { get; init; }
}

/// <summary>
/// Lock-free immutable snapshot published at 60-120 Hz for the 30-60 Hz WPF UI thread.
/// </summary>
public sealed record RuntimeSnapshot
{
    public static RuntimeSnapshot Empty { get; } = new();

    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public bool TelemetryConnected { get; init; }
    public string TelemetrySourceName { get; init; } = "Disconnected";
    public SessionMetadata Session { get; init; } = SessionMetadata.Empty;
    public TelemetryFrame Telemetry { get; init; }
    public DynamicsState Dynamics { get; init; }
    public HapticFrame OutputFrame { get; init; } = HapticFrame.Zero;

    public string ActiveBackendName { get; init; } = "未连接";
    public bool BackendConnected { get; init; }
    public HapticCapabilities BackendCapabilities { get; init; } = HapticCapabilities.None;
    /// <summary>
    /// Controller parameter family currently active (automatically switched between DualSense and XboxOne).
    /// </summary>
    public ControllerFamily ActiveParameterFamily { get; init; } = ControllerFamily.DualSense;

    public bool RemapperActive { get; init; }
    public int VirtualXInputSlot { get; init; } = -1;
    public string ActiveInputReaderName { get; init; } = "未绑定";
    public string RemapperStatusMessage { get; init; } = "未启用（仅力反馈模式）";
    public bool ViGEmAvailable { get; init; }
    public bool HidHideDetected { get; init; }
    public bool HidHideSelfWhitelisted { get; init; }
    public bool HidHidePhysicalCloaked { get; init; }
    public int HidHideCloakedCount { get; init; }
    public RawGamepadState RawInput { get; init; }
    public RemappedGamepadState RemappedInput { get; init; } = RemappedGamepadState.Neutral;

    public IReadOnlyDictionary<string, float> NodeMeters { get; init; } = new Dictionary<string, float>();
    public string ActiveProfileId { get; init; } = string.Empty;
    public double InputLoopHz { get; init; }
    public double HapticsLoopHz { get; init; }
}
