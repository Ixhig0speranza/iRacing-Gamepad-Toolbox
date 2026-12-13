using System.Diagnostics;
using System.Runtime.InteropServices;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Native;

namespace IRacingGamepadToolbox.Hardware.XboxOne;

public sealed record GameInputDeviceSummary(
    ushort VendorId,
    ushort ProductId,
    uint DeviceFamily,
    uint SupportedRumbleMotors)
{
    public bool HasImpulseTriggers => (SupportedRumbleMotors & 0x0C) != 0;
    public bool IsXboxOneFamily => DeviceFamily == 1;
}

/// <summary>
/// Independent Xbox One / Series X|S & compatible GIP 4-motor backend via Microsoft GameInput v0 (GameInput.dll).
/// Uses synchronous RegisterDeviceCallback (GameInputBlockingEnumeration) with the true GameInputKindGamepad
/// mask (0x00040000), strictly verifies IID_IGameInput_v0 via QueryInterface, and selects verified 4-motor
/// Xbox One / GIP controllers (e.g., official Xbox USB/2.4G adapter or Flydigi Xbox GIP mode) without touching DualSense.
/// </summary>
public sealed unsafe class GameInputBackend : IHapticBackend
{
    private static readonly Guid IidIGameInputV0 = new("11BE2A7E-4254-445A-9C09-FFC40F006918");
    private const uint GameInputKindGamepad = 0x00040000;
    private const uint GameInputDeviceConnected = 0x00000001;
    private const uint GameInputBlockingEnumeration = 2;
    private const uint GameInputEnableBackgroundInput = 0x00000040;
    private const uint GameInputRumbleTriggerMask = 0x0000000C; // LeftTrigger (0x04) | RightTrigger (0x08)

    [StructLayout(LayoutKind.Sequential)]
    private struct GameInputRumbleParams
    {
        public float LowFrequency;
        public float HighFrequency;
        public float LeftTrigger;
        public float RightTrigger;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void DeviceCallbackDelegate(
        ulong callbackToken,
        IntPtr context,
        IntPtr device,
        ulong timestamp,
        uint currentStatus,
        uint previousStatus);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RegisterDeviceCallbackDelegate(
        IntPtr gameInput,
        IntPtr device,
        uint inputKind,
        uint statusFilter,
        uint enumerationKind,
        IntPtr context,
        DeviceCallbackDelegate callbackFunc,
        out ulong callbackToken);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void StopCallbackDelegate(IntPtr gameInput, ulong callbackToken);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate byte UnregisterCallbackDelegate(IntPtr gameInput, ulong callbackToken, ulong timeoutInMicroseconds);

    [DllImport("GameInput.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int GameInputCreate(out IntPtr gameInput);

    private IntPtr _gameInput;
    private IntPtr _device;
    private GameInputDeviceSummary? _deviceSummary;
    private int _xinputFallbackSlot = -1;
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();

    public string BackendId => "xbox-gameinput";
    public bool IsConnected => _gameInput != IntPtr.Zero && _device != IntPtr.Zero;

    public string DisplayName => _deviceSummary is null
        ? "Xbox One GIP 四马达 (未连接)"
        : $"Xbox One GIP 四马达 (VID:{_deviceSummary.VendorId:X4} PID:{_deviceSummary.ProductId:X4} · GameInput)";

    public HapticCapabilities Capabilities => new()
    {
        Family = ControllerFamily.XboxOne,
        Transport = ControllerTransport.GameInput,
        HasBodyMotors = true,
        HasTriggerRumble = _deviceSummary?.HasImpulseTriggers ?? true,
        HasAdaptiveResistance = false,
        SupportsBackgroundTriggerHaptics = false,
        BatteryPercent = null,
        CapabilityNote = "XBOX · 经 Microsoft GameInput 驱动四马达（前台兼容备选；若切全屏后系统限制后台震动，请切换至原生 HID 0x03 通道，有线 / 2.4G / 蓝牙全支持后台无焦点震动）。"
    };

    /// <summary>
    /// Safe read-only enumeration of all connected GameInput gamepads with VID/PID and rumble motor masks.
    /// </summary>
    public static List<GameInputDeviceSummary> ProbeConnectedDevices()
    {
        var results = new List<GameInputDeviceSummary>();
        IntPtr v0Gi = IntPtr.Zero;
        try
        {
            if (GameInputCreate(out IntPtr rawGi) < 0 || rawGi == IntPtr.Zero)
                return results;

            v0Gi = QueryInterfaceStrict(rawGi, IidIGameInputV0);
            ComRelease(rawGi);
            if (v0Gi == IntPtr.Zero)
                return results;

            TrySetFocusPolicyV0(v0Gi, GameInputEnableBackgroundInput);
            EnumerateGamepadsV0(v0Gi, (dev, summary) =>
            {
                results.Add(summary);
            });
        }
        catch
        {
            // Safe ignore if GameInput.dll is missing or unsupported
        }
        finally
        {
            if (v0Gi != IntPtr.Zero)
                ComRelease(v0Gi);
        }

        return results;
    }

    public bool TryConnect()
    {
        Disconnect();

        try
        {
            if (GameInputCreate(out IntPtr rawGi) < 0 || rawGi == IntPtr.Zero)
                return false;

            // Strictly verify the COM pointer supports IGameInput v0 before touching vtable slots
            IntPtr v0Gi = QueryInterfaceStrict(rawGi, IidIGameInputV0);
            ComRelease(rawGi);
            if (v0Gi == IntPtr.Zero)
                return false;

            _gameInput = v0Gi;
            TrySetFocusPolicyV0(_gameInput, GameInputEnableBackgroundInput);

            IntPtr bestDevice = IntPtr.Zero;
            GameInputDeviceSummary? bestSummary = null;
            int bestScore = -1;

            EnumerateGamepadsV0(_gameInput, (dev, summary) =>
            {
                // Keep DualSense strictly on the DS5 route
                if (summary.VendorId == HardwareModuleInfo.SonyVendorId)
                    return;

                // Only claim controllers that expose physical impulse triggers or Xbox One family
                if (!summary.HasImpulseTriggers && !summary.IsXboxOneFamily)
                    return;

                int score = (summary.HasImpulseTriggers ? 100 : 0)
                            + (summary.IsXboxOneFamily ? 50 : 0)
                            + (summary.VendorId == HardwareModuleInfo.MicrosoftVendorId ? 10 : 0);

                if (score > bestScore)
                {
                    if (bestDevice != IntPtr.Zero)
                        ComRelease(bestDevice);

                    ComAddRef(dev);
                    bestDevice = dev;
                    bestSummary = summary;
                    bestScore = score;
                }
            });

            if (bestDevice != IntPtr.Zero && bestSummary is not null)
            {
                // Verify SetRumbleState(0,0,0,0) works cleanly before declaring connected
                var zero = new GameInputRumbleParams();
                InvokeSetRumbleStateV0(bestDevice, &zero);

                _device = bestDevice;
                _deviceSummary = bestSummary;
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

        try
        {
            uint status = GetDeviceStatusV0(_device);
            if ((status & GameInputDeviceConnected) == 0)
            {
                Disconnect();
                return;
            }

            double tSec = (Stopwatch.GetTimestamp() - _startTimestamp) / (double)Stopwatch.Frequency;
            var (lt, rt) = XboxOneProtocol.ResolveTriggerImpulseLevels(in frame, tSec);

            var p = new GameInputRumbleParams
            {
                LowFrequency = Math.Clamp(frame.BodyLowMotor, 0f, 1f),
                HighFrequency = Math.Clamp(frame.BodyHighMotor, 0f, 1f),
                LeftTrigger = lt,
                RightTrigger = rt
            };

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
                var zero = new GameInputRumbleParams();
                InvokeSetRumbleStateV0(_device, &zero);
            }
            catch
            {
            }
        }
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
        _deviceSummary = null;
        _xinputFallbackSlot = -1;
    }

    public void Dispose()
    {
        ReleaseAll();
        Disconnect();
    }

    private static void EnumerateGamepadsV0(IntPtr gi, Action<IntPtr, GameInputDeviceSummary> onFound)
    {
        IntPtr* giVtbl = *(IntPtr**)gi;
        var regCb = Marshal.GetDelegateForFunctionPointer<RegisterDeviceCallbackDelegate>(giVtbl[9]);
        var stopCb = Marshal.GetDelegateForFunctionPointer<StopCallbackDelegate>(giVtbl[12]);
        var unregCb = Marshal.GetDelegateForFunctionPointer<UnregisterCallbackDelegate>(giVtbl[13]);

        DeviceCallbackDelegate callback = (_, _, dev, _, currentStatus, _) =>
        {
            if (dev == IntPtr.Zero || (currentStatus & GameInputDeviceConnected) == 0)
                return;

            if (TryReadDeviceSummaryV0(dev, out var summary))
                onFound(dev, summary);
        };

        ulong token = 0;
        int hr = regCb(gi, IntPtr.Zero, GameInputKindGamepad, GameInputDeviceConnected, GameInputBlockingEnumeration, IntPtr.Zero, callback, out token);
        if (hr >= 0 && token != 0)
        {
            stopCb(gi, token);
            _ = unregCb(gi, token, 5000);
        }

        GC.KeepAlive(callback);
    }

    private static bool TryReadDeviceSummaryV0(IntPtr device, out GameInputDeviceSummary summary)
    {
        summary = new GameInputDeviceSummary(0, 0, 0, 0);
        IntPtr* vtbl = *(IntPtr**)device;
        var getInfo = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)vtbl[3];
        IntPtr info = getInfo(device);
        if (info == IntPtr.Zero)
            return false;

        // Verified GameInputDeviceInfo v0 offsets (x64):
        // infoSize(u32@0), vendorId(u16@4), productId(u16@6), deviceFamily(u32@96), supportedRumbleMotors(u32@108)
        uint infoSize = (uint)Marshal.ReadInt32(info, 0);
        if (infoSize < 112)
            return false;

        ushort vid = (ushort)Marshal.ReadInt16(info, 4);
        ushort pid = (ushort)Marshal.ReadInt16(info, 6);
        uint family = (uint)Marshal.ReadInt32(info, 96);
        uint rumbleMask = (uint)Marshal.ReadInt32(info, 108);

        summary = new GameInputDeviceSummary(vid, pid, family, rumbleMask);
        return true;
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

    private static uint GetDeviceStatusV0(IntPtr device)
    {
        IntPtr* vtbl = *(IntPtr**)device;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[4];
        return fn(device);
    }

    private static void InvokeSetRumbleStateV0(IntPtr device, GameInputRumbleParams* p)
    {
        IntPtr* vtbl = *(IntPtr**)device;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, GameInputRumbleParams*, void>)vtbl[10];
        fn(device, p);
    }

    private static void ComAddRef(IntPtr unk)
    {
        if (unk == IntPtr.Zero)
            return;
        IntPtr* vtbl = *(IntPtr**)unk;
        var addRef = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[1];
        addRef(unk);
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
