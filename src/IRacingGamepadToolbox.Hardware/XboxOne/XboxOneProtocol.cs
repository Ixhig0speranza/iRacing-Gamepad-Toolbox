using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Hardware.XboxOne;

/// <summary>
/// Clean-room encoder for Xbox One / Xbox Series X|S &amp; compatible 3rd-party HID Output Report 0x03
/// driving all 4 independent rumble motors (Left Trigger, Right Trigger, Left Grip, Right Grip).
/// Works identically over native Bluetooth HID and Windows xinputhid (VID_045E&amp;PID_02FF) USB/2.4G GIP,
/// completely bypassing Windows foreground-focus restrictions while iRacing runs fullscreen.
/// </summary>
public static class XboxOneProtocol
{
    public const int OutputReportLength = 9;
    public const ushort MicrosoftXboxGipHidProductId = 0x02FF;
    public const ushort HidUsagePageGenericDesktop = 0x0001;
    public const ushort HidUsageGamepad = 0x0005;
    public const ushort HidUsageJoystick = 0x0004;

    /// <summary>
    /// Known Microsoft Xbox One / Series X|S Bluetooth &amp; native HID PIDs that accept Report 0x03.
    /// Windows xinputhid USB/2.4G GIP child HID (PID 0x02FF) is also accepted explicitly even though
    /// its HID descriptor reports OutputReportByteLength == 0.
    /// </summary>
    public static readonly ushort[] KnownProductIds =
    [
        0x02E0, // Xbox One S (BT old FW)
        0x02FD, // Xbox One S (BT new FW)
        0x0B05, // Xbox Elite Series 2 (BT)
        0x0B13, // Xbox Series X|S (BT)
        0x0B20, // Xbox One S (BT BLE)
        0x0B21, // Xbox Adaptive / BLE
        0x0B22, // Xbox Elite Series 2 (BT BLE)
        0x02EA, // Xbox One S (USB)
        0x02DD, // Xbox One (USB)
        0x0B00, // Xbox Elite Series 2 (USB)
        0x0B12  // Xbox Series X|S (USB)
    ];

    /// <summary>
    /// Known 3rd-party Xbox-protocol controller vendors (Flydigi, GameSir, 8BitDo, PowerA, PDP, Razer, Turtle Beach, Hori)
    /// that expose standard Xbox Bluetooth HID Report 0x03 impulse triggers.
    /// </summary>
    public static readonly ushort[] KnownThirdPartyXboxVendorIds =
    [
        0x37D7, // Flydigi (飞智)
        0x3537, // GameSir (盖世小鸡)
        0x2DC8, // 8BitDo (八位堂)
        0x20D6, // PowerA
        0x0E6F, // PDP / Victrix
        0x1532, // Razer
        0x10F5, // Turtle Beach
        0x0F0D, // Hori
        0x24C6  // PowerA / BDA
    ];

    /// <summary>
    /// Resolves final LT/RT impulse trigger intensities [0, 1] for Xbox One hardware.
    /// Uses the independently shaped <see cref="HapticFrame.LeftTriggerImpulse"/> / <see cref="HapticFrame.RightTriggerImpulse"/>
    /// whenever provided by <c>XboxOneTriggerShaper</c> (>= 0), and falls back cleanly for direct synthetic frames.
    /// </summary>
    public static (float LeftTrigger, float RightTrigger) ResolveTriggerImpulseLevels(in HapticFrame frame, double timeSeconds)
    {
        float lt = frame.LeftTriggerImpulse >= 0f
            ? Math.Clamp(frame.LeftTriggerImpulse, 0f, 1f)
            : EvaluateImpulseTriggerIntensity(frame.LeftTrigger.Vibration, timeSeconds);
        float rt = frame.RightTriggerImpulse >= 0f
            ? Math.Clamp(frame.RightTriggerImpulse, 0f, 1f)
            : EvaluateImpulseTriggerIntensity(frame.RightTrigger.Vibration, timeSeconds);
        return (lt, rt);
    }

    /// <summary>
    /// Converts a <see cref="TriggerVibrationCommand"/> into a continuous/pulsed [0, 1] motor duty level
    /// suited for Xbox One eccentric impulse trigger motors (low frequencies produce tactile pulse rhythm).
    /// </summary>
    public static float EvaluateImpulseTriggerIntensity(TriggerVibrationCommand cmd, double timeSeconds)
    {
        float amp = Math.Clamp(cmd.Amplitude, 0f, 1f);
        if (amp <= 0.01f)
            return 0f;

        // Above ~24 Hz, eccentric impulse trigger motor runs continuously proportional to amplitude.
        // Below 24 Hz (e.g., ABS / lockup thump), modulate amplitude with a tactile pulse envelope.
        float freq = Math.Clamp(cmd.FrequencyHz, 4f, 40f);
        if (freq >= 24f)
            return amp;

        float phase = (float)((timeSeconds * freq) % 1.0);
        float duty = Math.Clamp(cmd.DutyCycle, 0.25f, 0.85f);
        float floorLevel = amp * 0.28f;
        return phase < duty ? amp : floorLevel;
    }

    /// <summary>
    /// Encodes a 9-byte Xbox HID Output Report 0x03.
    /// Motor intensities use standard Xbox HID PID range 0..100 (0x00..0x64).
    /// Duration is in 10ms ticks (e.g., 35 = 350ms fail-safe auto-stop if host crashes).
    /// </summary>
    public static void BuildHidRumbleReport(
        Span<byte> buf9,
        float leftGrip,
        float rightGrip,
        float leftTrigger,
        float rightTrigger,
        byte durationTenMs = 35)
    {
        buf9.Clear();
        buf9[0] = 0x03; // Report ID
        buf9[1] = 0x0F; // Enable mask: all 4 motors (Left Grip | Right Grip | Left Trigger | Right Trigger)
        buf9[2] = ToXboxMotorByte(leftTrigger);
        buf9[3] = ToXboxMotorByte(rightTrigger);
        buf9[4] = ToXboxMotorByte(leftGrip);
        buf9[5] = ToXboxMotorByte(rightGrip);
        buf9[6] = durationTenMs; // Sustain duration in 10ms units
        buf9[7] = 0x00;          // Delay
        buf9[8] = 0x00;          // Loop count (0 = play once for duration)
    }

    private static byte ToXboxMotorByte(float normalized) =>
        (byte)Math.Clamp((int)MathF.Round(Math.Clamp(normalized, 0f, 1f) * 100f), 0, 100);
}
