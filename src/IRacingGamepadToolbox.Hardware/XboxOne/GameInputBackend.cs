using System.Diagnostics;
using System.Runtime.InteropServices;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Native;

namespace IRacingGamepadToolbox.Hardware.XboxOne;

/// <summary>
/// Opt-in Xbox One / Series X|S 4-motor backend via inbox Microsoft GameInput v0 (GameInput.dll).
/// Strictly verifies IID_IGameInput_v0 via QueryInterface before invoking any vtable slot so newer
/// GameInputRedist v4 runtimes (which removed SetFocusPolicy) can NEVER trigger an AccessViolation.
/// </summary>
public sealed unsafe class GameInputBackend : IHapticBackend
{
    private static readonly Guid IidIGameInputV0 = new("11BE2A7E-4254-445A-9C09-FFC40F006918");
    private const uint GameInputKindGamepad = 0x00020000;
    private const uint GameInputEnableBackgroundInput = 0x00000040;

    [StructLayout(LayoutKind.Sequential)]
    private struct GameInputRumbleParams
    {
        public float LowFrequency;
        public float HighFrequency;
        public float LeftTrigger;
        public float RightTrigger;
    }

    [DllImport("GameInput.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int GameInputCreate(out IntPtr gameInput);

    private IntPtr _gameInput;
    private IntPtr _device;
    private int _xinputFallbackSlot = -1;
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();

    public string BackendId => "xbox-gameinput";
    public bool IsConnected => _gameInput != IntPtr.Zero && _device != IntPtr.Zero;

    public string DisplayName => IsConnected
        ? "Xbox One / Series (GameInput 4马达 · 2.4G/USB GIP)"
        : "Xbox GameInput (未检测到兼容 v0 设备)";

    public HapticCapabilities Capabilities => new()
    {
        Family = ControllerFamily.XboxOne,
        Transport = ControllerTransport.GameInput,
        HasBodyMotors = true,
        HasTriggerRumble = true,
        HasAdaptiveResistance = false,
        SupportsBackgroundTriggerHaptics = false,
        BatteryPercent = _xinputFallbackSlot >= 0 ? XInputNative.TryGetBatteryPercent(_xinputFallbackSlot) : null,
        CapabilityNote = "2.4G/USB GIP 经 Microsoft GameInput 驱动 4 马达（若系统限制后台震动，建议改用蓝牙 HID 通道）。"
    };

    public bool TryConnect()
    {
        Disconnect();

        try
        {
            if (GameInputCreate(out IntPtr rawGi) < 0 || rawGi == IntPtr.Zero)
                return false;

            // Strictly verify the COM pointer actually supports IGameInput v0 before touching vtable slots!
            IntPtr v0Gi = QueryInterfaceStrict(rawGi, IidIGameInputV0);
            ComRelease(rawGi);
            if (v0Gi == IntPtr.Zero)
                return false;

            _gameInput = v0Gi;

            TrySetFocusPolicyV0(_gameInput, GameInputEnableBackgroundInput);

            if (TryAcquireGamepadDeviceV0(_gameInput, out IntPtr dev))
            {
                _device = dev;
                _xinputFallbackSlot = XInputNative.FindFirstConnectedSlot();
                return true;
            }
        }
        catch
        {
            // Safe fallback on missing or mismatched GameInput runtime
        }

        Disconnect();
        return false;
    }

    public void Submit(in HapticFrame frame)
    {
        if (!IsConnected)
            return;

        double tSec = (Stopwatch.GetTimestamp() - _startTimestamp) / (double)Stopwatch.Frequency;
        var p = new GameInputRumbleParams
        {
            LowFrequency = Math.Clamp(frame.BodyLowMotor, 0f, 1f),
            HighFrequency = Math.Clamp(frame.BodyHighMotor, 0f, 1f),
            LeftTrigger = XboxOneProtocol.EvaluateImpulseTriggerIntensity(frame.LeftTrigger.Vibration, tSec),
            RightTrigger = XboxOneProtocol.EvaluateImpulseTriggerIntensity(frame.RightTrigger.Vibration, tSec)
        };

        try
        {
            InvokeSetRumbleStateV0(_device, &p);
        }
        catch
        {
            Disconnect();
        }
    }

    public void ReleaseAll()
    {
        if (_device != IntPtr.Zero)
        {
            try
            {
                InvokeSetRumbleStateV0(_device, null);
            }
            catch
            {
            }
        }

        if (_xinputFallbackSlot >= 0)
            XInputNative.TrySetVibration(_xinputFallbackSlot, 0f, 0f);
    }

    private void Disconnect()
    {
        if (_device != IntPtr.Zero)
        {
            ComRelease(_device);
            _device = IntPtr.Zero;
        }
        if (_gameInput != IntPtr.Zero)
        {
            ComRelease(_gameInput);
            _gameInput = IntPtr.Zero;
        }
        _xinputFallbackSlot = -1;
    }

    public void Dispose()
    {
        ReleaseAll();
        Disconnect();
    }

    private static IntPtr QueryInterfaceStrict(IntPtr unk, Guid iid)
    {
        IntPtr* vtbl = *(IntPtr**)unk;
        var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtbl[0];
        IntPtr result = IntPtr.Zero;
        int hr = qi(unk, &iid, &result);
        return hr >= 0 ? result : IntPtr.Zero;
    }

    private static void TrySetFocusPolicyV0(IntPtr gi, uint policy)
    {
        IntPtr* vtbl = *(IntPtr**)gi;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, void>)vtbl[21];
        fn(gi, policy);
    }

    private static bool TryAcquireGamepadDeviceV0(IntPtr gi, out IntPtr device)
    {
        device = IntPtr.Zero;
        IntPtr* giVtbl = *(IntPtr**)gi;
        var getReading = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr*, int>)giVtbl[4];

        IntPtr reading = IntPtr.Zero;
        int hr = getReading(gi, GameInputKindGamepad, IntPtr.Zero, &reading);
        if (hr < 0 || reading == IntPtr.Zero)
            return false;

        try
        {
            IntPtr* rVtbl = *(IntPtr**)reading;
            var getDevice = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)rVtbl[6];
            IntPtr dev = IntPtr.Zero;
            getDevice(reading, &dev);
            if (dev == IntPtr.Zero)
                return false;
            device = dev;
            return true;
        }
        finally
        {
            ComRelease(reading);
        }
    }

    private static void InvokeSetRumbleStateV0(IntPtr device, GameInputRumbleParams* p)
    {
        IntPtr* vtbl = *(IntPtr**)device;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, GameInputRumbleParams*, void>)vtbl[10];
        fn(device, p);
    }

    private static void ComRelease(IntPtr unk)
    {
        if (unk == IntPtr.Zero)
            return;
        IntPtr* vtbl = *(IntPtr**)unk;
        var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2];
        release(unk);
    }
}
