using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Native;

namespace IRacingGamepadToolbox.Hardware.XboxOne;

/// <summary>
/// Tier 1 Xbox One / Series X|S & compatible 3rd-party 4-motor backend via native Bluetooth HID Output Report 0x03.
/// Completely independent of DualSense routes and bypasses Windows focus restrictions while iRacing is fullscreen.
/// </summary>
public sealed class XboxOneHidBackend : IHapticBackend
{
    private const ushort NintendoVendorId = 0x057E;

    private SafeFileHandle? _handle;
    private HidDeviceInfo? _deviceInfo;
    private readonly byte[] _buf = new byte[XboxOneProtocol.OutputReportLength];
    private long _lastWriteTimestamp;
    private int _consecutiveWriteFailures;
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();

    public string BackendId => "xbox-hid";
    public bool IsConnected => _handle is { IsInvalid: false, IsClosed: false };

    public string DisplayName => _deviceInfo is null
        ? "Xbox One 原生蓝牙 HID (未连接)"
        : $"{(string.IsNullOrWhiteSpace(_deviceInfo.ProductName) ? $"Xbox Controller {_deviceInfo.VendorId:X4}:{_deviceInfo.ProductId:X4}" : _deviceInfo.ProductName)} · {(_deviceInfo.IsBluetooth ? "蓝牙 HID 0x03 四马达" : "USB HID 四马达")}";

    public HapticCapabilities Capabilities => new()
    {
        Family = ControllerFamily.XboxOne,
        Transport = _deviceInfo?.IsBluetooth == true ? ControllerTransport.BluetoothHid : ControllerTransport.UsbHid,
        HasBodyMotors = true,
        HasTriggerRumble = true,
        HasAdaptiveResistance = false,
        SupportsBackgroundTriggerHaptics = true,
        CapabilityNote = "XBOX · 原生蓝牙 HID Report 0x03 四马达直驱，绕过 Windows 前台焦点限制，全屏玩 iRacing 时 LT/RT 扳机振动稳定生效。"
    };

    /// <summary>
    /// Enumerates candidate official Microsoft and 3rd-party Xbox-protocol Bluetooth HID gamepad collections
    /// that expose >= 9-byte Output Reports (for Report 0x03).
    /// </summary>
    public static List<HidDeviceInfo> EnumerateCompatibleDevices()
    {
        var allHid = Win32Hid.EnumerateHidDevices();
        var candidates = new List<(int Priority, HidDeviceInfo Dev)>();

        foreach (var dev in allHid)
        {
            if (dev.OutputReportByteLength < XboxOneProtocol.OutputReportLength)
                continue;

            // Never touch DualSense or Nintendo HID devices from the Xbox route
            if (dev.VendorId is HardwareModuleInfo.SonyVendorId or NintendoVendorId)
                continue;

            // Skip virtual xboxgip XInput shim (PID 0x02FF) which does not accept BT HID 0x03
            if (dev.VendorId == HardwareModuleInfo.MicrosoftVendorId && dev.ProductId == 0x02FF)
                continue;

            if (dev.VendorId == HardwareModuleInfo.MicrosoftVendorId && XboxOneProtocol.KnownProductIds.Contains(dev.ProductId))
            {
                candidates.Add((dev.IsBluetooth ? 100 : 80, dev));
                continue;
            }

            bool isGamepadUsage = dev.UsagePage == XboxOneProtocol.HidUsagePageGenericDesktop
                                  && dev.Usage is XboxOneProtocol.HidUsageGamepad or XboxOneProtocol.HidUsageJoystick;
            if (!isGamepadUsage || !dev.IsBluetooth)
                continue;

            if (XboxOneProtocol.KnownThirdPartyXboxVendorIds.Contains(dev.VendorId))
            {
                candidates.Add((70, dev));
            }
            else if (dev.OutputReportByteLength == XboxOneProtocol.OutputReportLength)
            {
                // Generic Bluetooth HID gamepad with exact 9-byte Xbox PID output report length
                candidates.Add((50, dev));
            }
        }

        return candidates
            .OrderByDescending(x => x.Priority)
            .Select(x => x.Dev)
            .ToList();
    }

    public bool TryConnect()
    {
        Disconnect();

        var ordered = EnumerateCompatibleDevices();
        foreach (var dev in ordered)
        {
            var handle = Win32Hid.OpenDevice(dev.DevicePath, read: false, write: true);
            if (handle.IsInvalid)
                handle = Win32Hid.OpenDevice(dev.DevicePath, read: true, write: true);
            if (handle.IsInvalid)
                continue;

            // Probe write a silent zero-motor Report 0x03 to verify this HID collection accepts 4-motor output
            XboxOneProtocol.BuildHidRumbleReport(_buf, 0f, 0f, 0f, 0f, durationTenMs: 1);
            bool accepted = Win32Hid.WriteBytes(handle, _buf, out _)
                            || Win32Hid.SetOutputReport(handle, _buf);

            if (!accepted)
            {
                handle.Dispose();
                continue;
            }

            _handle = handle;
            _deviceInfo = dev;
            return true;
        }

        return false;
    }

    public void Submit(in HapticFrame frame)
    {
        if (!IsConnected || _handle is null)
            return;

        long now = Stopwatch.GetTimestamp();
        // Throttle <= 35 Hz to avoid saturating Bluetooth HCI queue
        if (_lastWriteTimestamp > 0 && ((now - _lastWriteTimestamp) / (double)Stopwatch.Frequency) < (1.0 / 35.0))
            return;

        double tSec = (now - _startTimestamp) / (double)Stopwatch.Frequency;
        var (lt, rt) = XboxOneProtocol.ResolveTriggerImpulseLevels(in frame, tSec);

        XboxOneProtocol.BuildHidRumbleReport(_buf, frame.BodyLowMotor, frame.BodyHighMotor, lt, rt, durationTenMs: 35);

        bool ok = Win32Hid.WriteBytes(_handle, _buf, out _);
        if (!ok)
            ok = Win32Hid.SetOutputReport(_handle, _buf);

        if (!ok)
        {
            _consecutiveWriteFailures++;
            if (_consecutiveWriteFailures >= 5)
                Disconnect();
            return;
        }

        _consecutiveWriteFailures = 0;
        _lastWriteTimestamp = now;
    }

    public void ReleaseAll()
    {
        if (!IsConnected || _handle is null)
            return;

        XboxOneProtocol.BuildHidRumbleReport(_buf, 0f, 0f, 0f, 0f, durationTenMs: 1);
        if (!Win32Hid.WriteBytes(_handle, _buf, out _))
            Win32Hid.SetOutputReport(_handle, _buf);
    }

    private void Disconnect()
    {
        _handle?.Dispose();
        _handle = null;
        _deviceInfo = null;
    }

    public void Dispose()
    {
        ReleaseAll();
        Disconnect();
    }
}
