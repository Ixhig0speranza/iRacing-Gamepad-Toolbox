namespace IRacingGamepadToolbox.Core.Models;

public enum PreferredTriggerRoute
{
    Auto = 0,
    DualSenseNativeHid = 1,
    DsxUdp = 2,
    XboxOneAuto = 3,
    XboxOneGameInput = 4,
    XInputFallback = 5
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
    public BodyRumbleConfig Body { get; init; } = new();
}

/// <summary>
/// Application-wide settings persisted alongside user profiles.
/// </summary>
public sealed record AppSettings
{
    public PreferredTriggerRoute TriggerRoute { get; init; } = PreferredTriggerRoute.Auto;
    public string DsxHost { get; init; } = "127.0.0.1";
    public int DsxPort { get; init; } = 6969;
    public int DsxControllerIndex { get; init; }
    public bool AutoSwitchProfileByCar { get; init; } = true;
    public string ActiveProfileId { get; init; } = "iracing-native";
    public bool MinimizeToTray { get; init; }
    public bool StartWithWindows { get; init; }
    public string? CustomIconPath { get; init; }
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

    public bool RemapperActive { get; init; }
    public bool ViGEmAvailable { get; init; }
    public bool HidHideDetected { get; init; }
    public bool HidHideSelfWhitelisted { get; init; }
    public RawGamepadState RawInput { get; init; }
    public RemappedGamepadState RemappedInput { get; init; } = RemappedGamepadState.Neutral;

    public IReadOnlyDictionary<string, float> NodeMeters { get; init; } = new Dictionary<string, float>();
    public string ActiveProfileId { get; init; } = string.Empty;
    public double InputLoopHz { get; init; }
    public double HapticsLoopHz { get; init; }
}
