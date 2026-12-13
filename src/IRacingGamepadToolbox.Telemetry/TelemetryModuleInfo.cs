namespace IRacingGamepadToolbox.Telemetry;

/// <summary>
/// Telemetry assembly metadata. Stage 2 adds the clean-room iRacing shared-memory reader
/// and the offline scripted track scenario simulator.
/// </summary>
public static class TelemetryModuleInfo
{
    public const string SharedMemoryMapName = @"Local\IRSDKMemMapFileName";
    public const string DataValidEventName = @"Local\IRSDKDataValidEvent";
}
