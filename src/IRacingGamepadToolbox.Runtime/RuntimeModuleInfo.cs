namespace IRacingGamepadToolbox.Runtime;

/// <summary>
/// Runtime orchestration constants defining real-time loop frequencies.
/// Stage 3 implements the isolated >=250 Hz input remapper thread, 60-120 Hz haptics thread,
/// lock-free RuntimeSnapshot publisher, and fail-safe exit release hooks.
/// </summary>
public static class RuntimeModuleInfo
{
    public const int DefaultInputLoopHz = 250;
    public const int DefaultHapticsLoopHz = 100;
    public const int DefaultUiRefreshHz = 60;
}
