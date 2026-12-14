using System.Buffers.Binary;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Hardware.DualSense;

/// <summary>
/// Clean-room Sony DualSense / DualSense Edge USB (0x02, 48B) and Bluetooth (0x31, 78B + 0xA2 CRC-32)
/// HID report encoder and input parser built purely from public community HID specifications.
/// </summary>
public static class DualSenseProtocol
{
    public const int UsbOutputReportLength = 48;
    public const int BtOutputReportLength = 78;

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    /// <summary>
    /// Computes the IEEE 802.3 CRC-32 seeded with Bluetooth HID output header byte 0xA2.
    /// </summary>
    public static uint ComputeBluetoothOutputCrc32(ReadOnlySpan<byte> reportFirst74Bytes)
    {
        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, 0xA2);
        for (int i = 0; i < reportFirst74Bytes.Length; i++)
            crc = UpdateCrc(crc, reportFirst74Bytes[i]);
        return ~crc;
    }

    /// <summary>
    /// Encodes a 11-byte DualSense adaptive trigger block:
    ///   0x05 = Release/Off
    ///   0x21 = 10-zone progressive resistance (feedback)
    ///   0x26 = 10-zone vibration with frequency (1-40 Hz)
    /// </summary>
    public static void EncodeTriggerBlock(TriggerCommand cmd, Span<byte> block11)
    {
        block11.Clear();

        // Vibration takes precedence when active; otherwise encode resistance if enabled
        if (cmd.Vibration.Amplitude > 0.02f)
        {
            int startZone = Math.Clamp((int)MathF.Round(cmd.Vibration.StartPosition * 9f), 0, 8);
            // Match DSX-proven strength floor (2..7 on 3-bit DualSense hardware) so active brake/throttle
            // pulses always register crisply under finger pressure, and quantize frequency to 2 Hz steps
            // to avoid pointless 1 Hz firmware phase resets.
            int ampLevel = Math.Clamp((int)MathF.Round(1.5f + (cmd.Vibration.Amplitude * 5.5f)), 2, 7);
            byte freqHz = (byte)Math.Clamp(((int)MathF.Round(cmd.Vibration.FrequencyHz / 2f)) * 2, 4, 40);

            ushort zoneMask = 0;
            uint packedAmp = 0;
            for (int z = startZone; z < 10; z++)
            {
                zoneMask |= (ushort)(1 << z);
                packedAmp |= (uint)(ampLevel & 0x7) << (3 * z);
            }

            block11[0] = 0x26; // Vibration mode
            block11[1] = (byte)(zoneMask & 0xFF);
            block11[2] = (byte)((zoneMask >> 8) & 0xFF);
            block11[3] = (byte)(packedAmp & 0xFF);
            block11[4] = (byte)((packedAmp >> 8) & 0xFF);
            block11[5] = (byte)((packedAmp >> 16) & 0xFF);
            block11[6] = (byte)((packedAmp >> 24) & 0xFF);
            block11[9] = freqHz;
            return;
        }

        if (cmd.Resistance.Mode != TriggerResistanceMode.Off && cmd.Resistance.EndStrength > 0.02f)
        {
            int startZone = Math.Clamp((int)MathF.Round(cmd.Resistance.StartPosition * 9f), 0, 8);
            float startStr = Math.Clamp(cmd.Resistance.Strength, 0f, 1f);
            float endStr = Math.Clamp(Math.Max(startStr, cmd.Resistance.EndStrength), 0f, 1f);

            ushort zoneMask = 0;
            uint packedForce = 0;
            int span = Math.Max(1, 9 - startZone);
            for (int z = startZone; z < 10; z++)
            {
                float frac = (float)(z - startZone) / span;
                float zoneVal = cmd.Resistance.Mode == TriggerResistanceMode.Progressive
                    ? startStr + ((endStr - startStr) * frac)
                    : endStr;
                int level = Math.Clamp((int)MathF.Round(zoneVal * 7f), 1, 7);
                zoneMask |= (ushort)(1 << z);
                packedForce |= (uint)(level & 0x7) << (3 * z);
            }

            block11[0] = 0x21; // Feedback / 10-zone resistance
            block11[1] = (byte)(zoneMask & 0xFF);
            block11[2] = (byte)((zoneMask >> 8) & 0xFF);
            block11[3] = (byte)(packedForce & 0xFF);
            block11[4] = (byte)((packedForce >> 8) & 0xFF);
            block11[5] = (byte)((packedForce >> 16) & 0xFF);
            block11[6] = (byte)((packedForce >> 24) & 0xFF);
            return;
        }

        // Release
        block11[0] = 0x05;
    }

    public static void BuildUsbOutputReport(
        Span<byte> buf48,
        in HapticFrame frame,
        bool updateRightTrigger,
        bool updateLeftTrigger)
    {
        buf48.Clear();
        buf48[0] = 0x02; // USB Output Report ID
        WriteCommonPayload(buf48[1..], in frame, updateRightTrigger, updateLeftTrigger);
    }

    public static void BuildBluetoothOutputReport(
        Span<byte> buf78,
        in HapticFrame frame,
        bool updateRightTrigger,
        bool updateLeftTrigger)
    {
        buf78.Clear();
        buf78[0] = 0x31; // Bluetooth Extended Output Report ID
        buf78[1] = 0x02; // Enable HID state payload
        WriteCommonPayload(buf78[2..], in frame, updateRightTrigger, updateLeftTrigger);

        uint crc = ComputeBluetoothOutputCrc32(buf78[..74]);
        BinaryPrimitives.WriteUInt32LittleEndian(buf78[74..78], crc);
    }

    /// <summary>
    /// Parses a raw DualSense USB (0x01) or Bluetooth (0x31) HID input report into sticks, triggers, buttons, and battery %.
    /// </summary>
    public static bool TryParseInputReport(
        ReadOnlySpan<byte> report,
        bool isBluetooth,
        long timestampTicks,
        out RawGamepadState state,
        out int? batteryPercent)
    {
        state = default;
        batteryPercent = null;

        int off;
        bool btMinimal01 = false;
        if (!isBluetooth && report.Length >= 54 && report[0] == 0x01)
        {
            off = 1; // USB payload starts immediately at byte 1
        }
        else if (isBluetooth && report.Length >= 56 && report[0] == 0x31)
        {
            off = 2; // Bluetooth 0x31 has 1 extra header byte before common input block
        }
        else if (isBluetooth && report.Length >= 10 && report[0] == 0x01)
        {
            // Minimal BT fallback report 0x01 (before Feature 0x05 handshake):
            // Layout differs from USB 0x01: [1..4]=Sticks, [5..7]=Buttons, [8]=L2, [9]=R2!
            off = 1;
            btMinimal01 = true;
        }
        else
        {
            return false;
        }

        float lx = NormalizeByteStick(report[off + 0], invert: false);
        float ly = NormalizeByteStick(report[off + 1], invert: true);
        float rx = NormalizeByteStick(report[off + 2], invert: false);
        float ry = NormalizeByteStick(report[off + 3], invert: true);

        float lt;
        float rt;
        byte b0;
        byte b1;
        byte b2;
        if (btMinimal01)
        {
            b0 = report[off + 4]; // report[5]
            b1 = report[off + 5]; // report[6]
            b2 = report[off + 6]; // report[7]
            lt = report[off + 7] / 255f; // report[8]
            rt = report[off + 8] / 255f; // report[9]
        }
        else
        {
            lt = report[off + 4] / 255f;
            rt = report[off + 5] / 255f;
            b0 = report[off + 7];
            b1 = report[off + 8];
            b2 = report[off + 9];
        }

        GamepadButtons buttons = GamepadButtons.None;
        int dpad = b0 & 0x0F;
        switch (dpad)
        {
            case 0: buttons |= GamepadButtons.DPadUp; break;
            case 1: buttons |= GamepadButtons.DPadUp | GamepadButtons.DPadRight; break;
            case 2: buttons |= GamepadButtons.DPadRight; break;
            case 3: buttons |= GamepadButtons.DPadDown | GamepadButtons.DPadRight; break;
            case 4: buttons |= GamepadButtons.DPadDown; break;
            case 5: buttons |= GamepadButtons.DPadDown | GamepadButtons.DPadLeft; break;
            case 6: buttons |= GamepadButtons.DPadLeft; break;
            case 7: buttons |= GamepadButtons.DPadUp | GamepadButtons.DPadLeft; break;
        }

        if ((b0 & 0x10) != 0) buttons |= GamepadButtons.X;       // Square -> X
        if ((b0 & 0x20) != 0) buttons |= GamepadButtons.A;       // Cross -> A
        if ((b0 & 0x40) != 0) buttons |= GamepadButtons.B;       // Circle -> B
        if ((b0 & 0x80) != 0) buttons |= GamepadButtons.Y;       // Triangle -> Y

        if ((b1 & 0x01) != 0) buttons |= GamepadButtons.LeftShoulder;
        if ((b1 & 0x02) != 0) buttons |= GamepadButtons.RightShoulder;
        if ((b1 & 0x10) != 0) buttons |= GamepadButtons.Back;    // Create -> Back
        if ((b1 & 0x20) != 0) buttons |= GamepadButtons.Start;   // Options -> Start
        if ((b1 & 0x40) != 0) buttons |= GamepadButtons.LeftThumb;
        if ((b1 & 0x80) != 0) buttons |= GamepadButtons.RightThumb;
        if ((b2 & 0x01) != 0) buttons |= GamepadButtons.Guide;   // PS Button

        if (report.Length > off + 52)
        {
            int rawLevel = report[off + 52] & 0x0F;
            batteryPercent = Math.Clamp((rawLevel * 10) + 5, 5, 100);
        }

        state = new RawGamepadState(lx, ly, rx, ry, lt, rt, buttons, timestampTicks);
        return true;
    }

    private static void WriteCommonPayload(
        Span<byte> p,
        in HapticFrame frame,
        bool updateRightTrigger,
        bool updateLeftTrigger)
    {
        // Byte 0: validFlag0 — 0x01 (compatible vibration) | 0x02 (haptics enable) | 0x04 (R2) | 0x08 (L2)
        byte flag0 = 0x03;
        if (updateRightTrigger) flag0 |= 0x04;
        if (updateLeftTrigger) flag0 |= 0x08;
        p[0] = flag0;
        p[1] = 0x00;

        // DualSense standard rumble mapping: p[2] = right (high-freq), p[3] = left (low-freq)
        // Voice-coil actuators are highly sensitive to tiny signals; gate sub-4% noise cleanly to zero.
        p[2] = EncodeDualSenseBodyMotor(frame.BodyHighMotor);
        p[3] = EncodeDualSenseBodyMotor(frame.BodyLowMotor);

        // Adaptive trigger blocks: R2 at p[10..21], L2 at p[21..32]
        if (updateRightTrigger)
            EncodeTriggerBlock(frame.RightTrigger, p.Slice(10, 11));
        if (updateLeftTrigger)
            EncodeTriggerBlock(frame.LeftTrigger, p.Slice(21, 11));
    }

    private static byte EncodeDualSenseBodyMotor(float value01)
    {
        float v = Math.Clamp(value01, 0f, 1f);
        const float noiseGate = 0.04f;
        if (v <= noiseGate)
            return 0;

        float rescaled = (v - noiseGate) / (1f - noiseGate);
        float shaped = MathF.Pow(rescaled, 1.12f);
        return (byte)Math.Clamp((int)MathF.Round(shaped * 255f), 1, 255);
    }

    private static float NormalizeByteStick(byte raw, bool invert)
    {
        float v = (raw - 127.5f) / 127.5f;
        if (invert) v = -v;
        return Math.Clamp(v, -1f, 1f);
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int bit = 0; bit < 8; bit++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : (c >> 1);
            table[i] = c;
        }
        return table;
    }

    private static uint UpdateCrc(uint crc, byte b) => Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
}
