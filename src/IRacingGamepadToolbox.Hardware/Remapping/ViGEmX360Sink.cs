using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Native;

namespace IRacingGamepadToolbox.Hardware.Remapping;

/// <summary>
/// Clean-room native Win32 DeviceIoControl client for the MIT-licensed ViGEmBus kernel driver.
/// Waits properly for PnP device readiness before submitting reports and tolerates transient misses
/// so it NEVER causes rapid plug/unplug loops.
/// </summary>
public sealed class ViGEmX360Sink : IVirtualControllerSink
{
    private static readonly Guid ViGEmBusInterfaceGuid = new("96E42B22-F5E9-42F8-B043-ED0F932F014F");

    private const uint IoctlVigemPluginTarget = 0x002AA004;
    private const uint IoctlVigemUnplugTarget = 0x002AA008;
    private const uint IoctlVigemCheckVersion = 0x002AA00C;
    private const uint IoctlVigemWaitDeviceReady = 0x002AA010;
    private const uint IoctlXusbSubmitReport = 0x002AA808;

    private const uint VigemCommonVersion = 0x0001;
    private const uint TargetTypeXbox360Wired = 0;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct VigemCheckVersion
    {
        public uint Size;
        public uint Version;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct VigemPluginTarget
    {
        public uint Size;
        public uint SerialNo;
        public uint TargetType;
        public ushort VendorId;
        public ushort ProductId;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct VigemSerialRequest
    {
        public uint Size;
        public uint SerialNo;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct XusbReport
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct XusbSubmitReport
    {
        public uint Size;
        public uint SerialNo;
        public XusbReport Report;
    }

    private SafeFileHandle? _busHandle;
    private uint _serialNo;
    private int _consecutiveSubmitFailures;

    public bool IsActive => _busHandle is { IsInvalid: false, IsClosed: false } && _serialNo > 0;
    public int VirtualXInputSlot { get; private set; } = -1;
    public string StatusMessage { get; private set; } = "未启动（仅力反馈模式）";

    public static bool IsDriverInstalled() =>
        Win32Hid.EnumerateDeviceInterfacePaths(ViGEmBusInterfaceGuid).Count > 0;

    public bool TryStart()
    {
        Disconnect();

        var paths = Win32Hid.EnumerateDeviceInterfacePaths(ViGEmBusInterfaceGuid);
        if (paths.Count == 0)
        {
            StatusMessage = "未检测到 ViGEmBus 驱动";
            return false;
        }

        uint xinputBeforeMask = XInputNative.GetConnectedSlotsMask();

        var handle = Win32Hid.OpenDevice(paths[0], read: true, write: true);
        if (handle.IsInvalid)
        {
            StatusMessage = $"打开 ViGEmBus 失败 (Win32={Marshal.GetLastWin32Error()})";
            return false;
        }

        try
        {
            var ver = new VigemCheckVersion { Size = (uint)Marshal.SizeOf<VigemCheckVersion>(), Version = VigemCommonVersion };
            SendIoctl(handle, IoctlVigemCheckVersion, ref ver);

            // Start from higher serial slots (10..16, then 1..9) to minimize collision with DSX/DS4Windows slot 1
            uint[] preferredSlots = [10, 11, 12, 13, 14, 15, 16, 2, 3, 4, 1];
            foreach (uint slot in preferredSlots)
            {
                var plugin = new VigemPluginTarget
                {
                    Size = (uint)Marshal.SizeOf<VigemPluginTarget>(),
                    SerialNo = slot,
                    TargetType = TargetTypeXbox360Wired,
                    VendorId = 0x045E,
                    ProductId = 0x028E
                };

                if (SendIoctl(handle, IoctlVigemPluginTarget, ref plugin))
                {
                    // Wait for Windows PnP to finish spinning up the virtual X360 PDO before sending reports!
                    var readyReq = new VigemSerialRequest { Size = (uint)Marshal.SizeOf<VigemSerialRequest>(), SerialNo = slot };
                    if (!SendIoctl(handle, IoctlVigemWaitDeviceReady, ref readyReq))
                    {
                        Thread.Sleep(250);
                    }

                    // Detect which XInput user index Windows assigned to our new virtual Xbox 360 so neither the
                    // physical input reader nor XInputFallbackBackend ever targets our own virtual controller.
                    int assignedSlot = -1;
                    for (int attempt = 0; attempt < 40; attempt++)
                    {
                        uint diff = XInputNative.GetConnectedSlotsMask() & ~xinputBeforeMask;
                        if (diff != 0)
                        {
                            for (int i = 0; i < 4; i++)
                            {
                                if ((diff & (1u << i)) != 0)
                                {
                                    assignedSlot = i;
                                    break;
                                }
                            }
                            break;
                        }
                        Thread.Sleep(25);
                    }

                    _busHandle = handle;
                    _serialNo = slot;
                    VirtualXInputSlot = assignedSlot;
                    _consecutiveSubmitFailures = 0;
                    StatusMessage = assignedSlot >= 0
                        ? $"虚拟 Xbox 360 已挂载 (ViGEmBus 槽位 #{slot} · XInput #{assignedSlot})"
                        : $"虚拟 Xbox 360 已挂载 (ViGEmBus 槽位 #{slot})";
                    return true;
                }
            }

            handle.Dispose();
            StatusMessage = "ViGEmBus 挂载虚拟 Xbox 360 槽位失败";
            return false;
        }
        catch (Exception ex)
        {
            handle.Dispose();
            StatusMessage = $"ViGEmBus 初始化异常: {ex.Message}";
            return false;
        }
    }

    public void SubmitState(in RemappedGamepadState state)
    {
        if (!IsActive || _busHandle is null)
            return;

        var req = new XusbSubmitReport
        {
            Size = (uint)Marshal.SizeOf<XusbSubmitReport>(),
            SerialNo = _serialNo,
            Report = new XusbReport
            {
                Buttons = MapButtons(state.Buttons),
                LeftTrigger = (byte)Math.Clamp((int)MathF.Round(state.LeftTrigger * 255f), 0, 255),
                RightTrigger = (byte)Math.Clamp((int)MathF.Round(state.RightTrigger * 255f), 0, 255),
                ThumbLX = ToShortAxis(state.LeftStickX),
                ThumbLY = ToShortAxis(state.LeftStickY),
                ThumbRX = ToShortAxis(state.RightStickX),
                ThumbRY = ToShortAxis(state.RightStickY)
            }
        };

        if (!SendIoctl(_busHandle, IoctlXusbSubmitReport, ref req))
        {
            _consecutiveSubmitFailures++;
            if (_consecutiveSubmitFailures >= 25)
            {
                Disconnect();
                StatusMessage = "ViGEmBus 连续写入失败，已安全断开（请检查驱动或重新勾选启用）";
            }
        }
        else
        {
            _consecutiveSubmitFailures = 0;
        }
    }

    public void ResetNeutral()
    {
        if (IsActive)
            SubmitState(RemappedGamepadState.Neutral);
    }

    public void Disconnect()
    {
        if (_busHandle is { IsInvalid: false, IsClosed: false } && _serialNo > 0)
        {
            try
            {
                var unplug = new VigemSerialRequest
                {
                    Size = (uint)Marshal.SizeOf<VigemSerialRequest>(),
                    SerialNo = _serialNo
                };
                SendIoctl(_busHandle, IoctlVigemUnplugTarget, ref unplug);
            }
            catch
            {
            }
        }

        _serialNo = 0;
        VirtualXInputSlot = -1;
        _consecutiveSubmitFailures = 0;
        _busHandle?.Dispose();
        _busHandle = null;
        StatusMessage = "未启动（仅力反馈模式）";
    }

    public void Dispose() => Disconnect();

    private static unsafe bool SendIoctl<T>(SafeFileHandle handle, uint code, ref T payload) where T : unmanaged
    {
        fixed (T* ptr = &payload)
        {
            return Win32Hid.SendDeviceIoControl(handle, code, (IntPtr)ptr, (uint)sizeof(T), IntPtr.Zero, 0, out _);
        }
    }

    private static short ToShortAxis(float v)
    {
        float clamped = Math.Clamp(v, -1f, 1f);
        return clamped < 0f ? (short)Math.Clamp((int)MathF.Round(clamped * 32768f), -32768, 0) : (short)Math.Clamp((int)MathF.Round(clamped * 32767f), 0, 32767);
    }

    private static ushort MapButtons(GamepadButtons b)
    {
        ushort m = 0;
        if (b.HasFlag(GamepadButtons.DPadUp)) m |= 0x0001;
        if (b.HasFlag(GamepadButtons.DPadDown)) m |= 0x0002;
        if (b.HasFlag(GamepadButtons.DPadLeft)) m |= 0x0004;
        if (b.HasFlag(GamepadButtons.DPadRight)) m |= 0x0008;
        if (b.HasFlag(GamepadButtons.Start)) m |= 0x0010;
        if (b.HasFlag(GamepadButtons.Back)) m |= 0x0020;
        if (b.HasFlag(GamepadButtons.LeftThumb)) m |= 0x0040;
        if (b.HasFlag(GamepadButtons.RightThumb)) m |= 0x0080;
        if (b.HasFlag(GamepadButtons.LeftShoulder)) m |= 0x0100;
        if (b.HasFlag(GamepadButtons.RightShoulder)) m |= 0x0200;
        if (b.HasFlag(GamepadButtons.Guide)) m |= 0x0400;
        if (b.HasFlag(GamepadButtons.A)) m |= 0x1000;
        if (b.HasFlag(GamepadButtons.B)) m |= 0x2000;
        if (b.HasFlag(GamepadButtons.X)) m |= 0x4000;
        if (b.HasFlag(GamepadButtons.Y)) m |= 0x8000;
        return m;
    }
}
