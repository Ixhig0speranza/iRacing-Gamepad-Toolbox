using System.Diagnostics;
using System.Runtime.InteropServices;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Hardware.Native;

public static class XInputNative
{
    public const int ErrorSuccess = 0;

    [StructLayout(LayoutKind.Sequential)]
    public struct XInputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XInputState
    {
        public uint PacketNumber;
        public XInputGamepad Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XInputVibration
    {
        public ushort LeftMotorSpeed;
        public ushort RightMotorSpeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XInputBatteryInformation
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern int XInputGetState14(uint dwUserIndex, out XInputState pState);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputSetState")]
    private static extern int XInputSetState14(uint dwUserIndex, ref XInputVibration pVibration);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
    private static extern int XInputGetBatteryInformation14(uint dwUserIndex, byte devType, out XInputBatteryInformation pBatteryInformation);

    public static bool TryGetState(int userIndex, out XInputState state)
    {
        try
        {
            return XInputGetState14((uint)userIndex, out state) == ErrorSuccess;
        }
        catch
        {
            state = default;
            return false;
        }
    }

    public static bool TrySetVibration(int userIndex, float lowMotor, float highMotor)
    {
        try
        {
            var vib = new XInputVibration
            {
                LeftMotorSpeed = (ushort)Math.Clamp((int)MathF.Round(lowMotor * 65535f), 0, 65535),
                RightMotorSpeed = (ushort)Math.Clamp((int)MathF.Round(highMotor * 65535f), 0, 65535)
            };
            return XInputSetState14((uint)userIndex, ref vib) == ErrorSuccess;
        }
        catch
        {
            return false;
        }
    }

    public static int? TryGetBatteryPercent(int userIndex)
    {
        try
        {
            if (XInputGetBatteryInformation14((uint)userIndex, 0, out var info) != ErrorSuccess)
                return null;
            if (info.BatteryType is 0 or 1) // Disconnected or Wired
                return null;
            return info.BatteryLevel switch
            {
                0 => 10,
                1 => 35,
                2 => 70,
                3 => 100,
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }

    public static uint GetConnectedSlotsMask()
    {
        uint mask = 0;
        for (int i = 0; i < 4; i++)
        {
            if (TryGetState(i, out _))
                mask |= (1u << i);
        }
        return mask;
    }

    public static int FindFirstConnectedSlot(int excludedSlot = -1)
    {
        for (int i = 0; i < 4; i++)
        {
            if (i == excludedSlot)
                continue;
            if (TryGetState(i, out _))
                return i;
        }
        return -1;
    }

    public static int SetVibrationAllConnected(float lowMotor, float highMotor)
    {
        int sent = 0;
        for (int i = 0; i < 4; i++)
        {
            if (TryGetState(i, out _) && TrySetVibration(i, lowMotor, highMotor))
                sent++;
        }
        return sent;
    }
}

/// <summary>
/// Universal XInput fallback backend (2 grip motors, zero focus restriction, no independent trigger motors).
/// </summary>
public sealed class XInputFallbackBackend : IHapticBackend
{
    private int _slot = -1;

    public string BackendId => "xinput";
    public string DisplayName => _slot >= 0 ? $"XInput 手柄 (槽位 {_slot})" : "XInput 通用手柄 (未连接)";
    public bool IsConnected => _slot >= 0;

    public HapticCapabilities Capabilities => new()
    {
        Family = ControllerFamily.GenericXInput,
        Transport = ControllerTransport.XInput,
        HasBodyMotors = true,
        HasTriggerRumble = false,
        HasAdaptiveResistance = false,
        SupportsBackgroundTriggerHaptics = false,
        BatteryPercent = null,
        CapabilityNote = "XInput 仅支持左右握把双马达，无独立扳机通道。"
    };

    public bool TryConnect()
    {
        _slot = XInputNative.FindFirstConnectedSlot();
        return _slot >= 0;
    }

    public void Submit(in HapticFrame frame)
    {
        if (_slot < 0)
            return;

        if (!XInputNative.TrySetVibration(_slot, frame.BodyLowMotor, frame.BodyHighMotor))
            _slot = -1;
    }

    public void ReleaseAll()
    {
        if (_slot >= 0)
            XInputNative.TrySetVibration(_slot, 0f, 0f);
    }

    public void Dispose() => ReleaseAll();
}

/// <summary>
/// Physical gamepad input reader via XInput (used when remapping Xbox One / generic XInput controllers).
/// </summary>
public sealed class XInputPhysicalReader : IPhysicalInputReader
{
    private int _slot = -1;

    public string ReaderId => "xinput-reader";
    public string DeviceName => _slot >= 0 ? $"XInput Controller #{_slot}" : "未连接";
    public bool IsConnected => _slot >= 0;
    public int ConnectedSlot => _slot;

    public bool TryOpen() => TryOpen(excludedSlot: -1);

    public bool TryOpen(int excludedSlot)
    {
        _slot = XInputNative.FindFirstConnectedSlot(excludedSlot);
        return _slot >= 0;
    }

    public bool TryPoll(out RawGamepadState state)
    {
        state = default;
        if (_slot < 0 || !XInputNative.TryGetState(_slot, out var xs))
        {
            _slot = -1;
            return false;
        }

        var g = xs.Gamepad;
        state = new RawGamepadState(
            LeftStickX: NormalizeThumb(g.ThumbLX),
            LeftStickY: NormalizeThumb(g.ThumbLY),
            RightStickX: NormalizeThumb(g.ThumbRX),
            RightStickY: NormalizeThumb(g.ThumbRY),
            LeftTrigger: g.LeftTrigger / 255f,
            RightTrigger: g.RightTrigger / 255f,
            Buttons: MapButtons(g.Buttons),
            TimestampTicks: Stopwatch.GetTimestamp());
        return true;
    }

    public void Dispose() => _slot = -1;

    private static float NormalizeThumb(short raw) => raw < 0 ? Math.Clamp(raw / 32768f, -1f, 1f) : Math.Clamp(raw / 32767f, -1f, 1f);

    private static GamepadButtons MapButtons(ushort mask)
    {
        GamepadButtons b = GamepadButtons.None;
        if ((mask & 0x0001) != 0) b |= GamepadButtons.DPadUp;
        if ((mask & 0x0002) != 0) b |= GamepadButtons.DPadDown;
        if ((mask & 0x0004) != 0) b |= GamepadButtons.DPadLeft;
        if ((mask & 0x0008) != 0) b |= GamepadButtons.DPadRight;
        if ((mask & 0x0010) != 0) b |= GamepadButtons.Start;
        if ((mask & 0x0020) != 0) b |= GamepadButtons.Back;
        if ((mask & 0x0040) != 0) b |= GamepadButtons.LeftThumb;
        if ((mask & 0x0080) != 0) b |= GamepadButtons.RightThumb;
        if ((mask & 0x0100) != 0) b |= GamepadButtons.LeftShoulder;
        if ((mask & 0x0200) != 0) b |= GamepadButtons.RightShoulder;
        if ((mask & 0x1000) != 0) b |= GamepadButtons.A;
        if ((mask & 0x2000) != 0) b |= GamepadButtons.B;
        if ((mask & 0x4000) != 0) b |= GamepadButtons.X;
        if ((mask & 0x8000) != 0) b |= GamepadButtons.Y;
        return b;
    }
}
