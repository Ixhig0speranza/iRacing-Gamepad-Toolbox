using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Native;

namespace IRacingGamepadToolbox.Hardware.XboxOne;

/// <summary>
/// Tier 1 Xbox One / Series X|S &amp; compatible 3rd-party 4-motor backend via native HID Output Report 0x03.
/// Supports both Bluetooth HID and Windows xinputhid USB/2.4G GIP (VID_045E&amp;PID_02FF).
/// Completely independent of DualSense routes and bypasses Windows foreground-focus restrictions while iRacing is fullscreen.
/// </summary>
public sealed class XboxOneHidBackend : IHapticBackend
{
    private const ushort NintendoVendorId = 0x057E;

    private SafeFileHandle? _handle;
    private HidDeviceInfo? _deviceInfo;
    private bool _preferSetOutputReport;
    private bool _wasNonZero;
    private readonly byte[] _buf = new byte[XboxOneProtocol.OutputReportLength];
    private long _lastWriteTimestamp;
    private int _consecutiveWriteFailures;
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();

    public string BackendId => "xbox-hid";
    public bool IsConnected => _handle is { IsInvalid: false, IsClosed: false };

    public string DisplayName
    {
        get
        {
            if (_deviceInfo is null)
                return "Xbox One 原生 HID 四马达 (未连接)";

            if (IsXboxGipChildHid(_deviceInfo))
                return "Xbox One / GIP 四马达 · 原生 HID 0x03";

            string baseName = string.IsNullOrWhiteSpace(_deviceInfo.ProductName)
                ? $"Xbox Controller {_deviceInfo.VendorId:X4}:{_deviceInfo.ProductId:X4}"
                : _deviceInfo.ProductName;

            return $"{baseName} · {(_deviceInfo.IsBluetooth ? "蓝牙 HID 0x03 四马达" : "USB HID 0x03 四马达")}";
        }
    }

    public HapticCapabilities Capabilities => new()
    {
        Family = ControllerFamily.XboxOne,
        Transport = _deviceInfo?.IsBluetooth == true ? ControllerTransport.BluetoothHid : ControllerTransport.UsbHid,
        HasBodyMotors = true,
        HasTriggerRumble = true,
        HasAdaptiveResistance = false,
        SupportsBackgroundTriggerHaptics = true,
        CapabilityNote = "XBOX · 原生 HID Report 0x03 四马达直驱，有线 / 2.4G / 蓝牙全兼容，绕过 Windows 前台焦点限制，全屏玩 iRacing 时 LT/RT 扳机振动稳定生效。"
    };

    /// <summary>
    /// Enumerates candidate official Microsoft and 3rd-party Xbox-protocol HID gamepad collections
    /// that accept 9-byte Report 0x03 (both native Bluetooth HID and Windows xinputhid USB/2.4G GIP 0x02FF).
    /// </summary>
    public static List<HidDeviceInfo> EnumerateCompatibleDevices()
    {
        var allHid = Win32Hid.EnumerateHidDevices();
        var candidates = new List<(int Priority, HidDeviceInfo Dev)>();

        foreach (var dev in allHid)
        {
            // Never touch DualSense or Nintendo HID devices from the Xbox route
            if (dev.VendorId is HardwareModuleInfo.SonyVendorId or NintendoVendorId)
                continue;

            bool isGamepadUsage = dev.UsagePage == XboxOneProtocol.HidUsagePageGenericDesktop
                                  && dev.Usage is XboxOneProtocol.HidUsageGamepad or XboxOneProtocol.HidUsageJoystick;

            // Windows xinputhid child interface (VID_045E&PID_02FF) created for USB/2.4G Xbox One / Series X|S
            // & licensed 3rd-party GIP controllers (e.g. Flydigi). Its descriptor reports OutputReportByteLength == 0,
            // yet kernel xinputhid accepts 9-byte Output Report 0x03 with full 4-motor LT/RT control & zero focus lock!
            if (IsXboxGipChildHid(dev) && isGamepadUsage)
            {
                candidates.Add((95, dev));
                continue;
            }

            if (dev.OutputReportByteLength < XboxOneProtocol.OutputReportLength)
                continue;

            if (dev.VendorId == HardwareModuleInfo.MicrosoftVendorId && XboxOneProtocol.KnownProductIds.Contains(dev.ProductId))
            {
                candidates.Add((dev.IsBluetooth ? 100 : 80, dev));
                continue;
            }

            if (!isGamepadUsage || !dev.IsBluetooth)
                continue;

            if (XboxOneProtocol.KnownThirdPartyXboxVendorIds.Contains(dev.VendorId))
            {
                candidates.Add((75, dev));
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
            var handle = Win32Hid.OpenDevice(dev.DevicePath, read: true, write: true);
            if (handle.IsInvalid)
                handle = Win32Hid.OpenDevice(dev.DevicePath, read: false, write: true);
            if (handle.IsInvalid)
                continue;

            // Probe write a silent zero-motor Report 0x03 to verify this HID collection accepts 4-motor output
            XboxOneProtocol.BuildHidRumbleReport(_buf, 0f, 0f, 0f, 0f, durationTenMs: 1);
            bool writeOk = Win32Hid.WriteBytes(handle, _buf, out _);
            bool setOutOk = !writeOk && Win32Hid.SetOutputReport(handle, _buf);

            if (!writeOk && !setOutOk)
            {
                handle.Dispose();
                continue;
            }

            _handle = handle;
            _deviceInfo = dev;
            _preferSetOutputReport = setOutOk;
            _wasNonZero = false;
            _lastWriteTimestamp = 0;
            _consecutiveWriteFailures = 0;
            return true;
        }

        return false;
    }

    public void Submit(in HapticFrame frame)
    {
        if (!IsConnected || _handle is null || _deviceInfo is null)
            return;

        long now = Stopwatch.GetTimestamp();
        double tSec = (now - _startTimestamp) / (double)Stopwatch.Frequency;
        var (lt, rt) = XboxOneProtocol.ResolveTriggerImpulseLevels(in frame, tSec);

        bool isZero = frame.BodyLowMotor <= 0.005f
                      && frame.BodyHighMotor <= 0.005f
                      && lt <= 0.005f
                      && rt <= 0.005f;

        // Throttle Bluetooth to <= 35 Hz to keep HCI clear; USB/2.4G GIP runs full 60 Hz for razor-sharp pulses.
        // Never throttle a transition back to zero so ABS/TC pulse troughs & brake release stop instantaneously.
        double minIntervalSec = _deviceInfo.IsBluetooth ? (1.0 / 35.0) : (1.0 / 62.0);
        if (!(isZero && _wasNonZero) &&
            _lastWriteTimestamp > 0 &&
            ((now - _lastWriteTimestamp) / (double)Stopwatch.Frequency) < minIntervalSec)
        {
            return;
        }

        XboxOneProtocol.BuildHidRumbleReport(
            _buf,
            frame.BodyLowMotor,
            frame.BodyHighMotor,
            lt,
            rt,
            durationTenMs: isZero ? (byte)1 : (byte)35);

        bool ok = WriteReport(_handle, _buf);
        if (!ok)
        {
            _consecutiveWriteFailures++;
            if (_consecutiveWriteFailures >= 5)
                Disconnect();
            return;
        }

        _consecutiveWriteFailures = 0;
        _wasNonZero = !isZero;
        _lastWriteTimestamp = now;
    }

    public void ReleaseAll()
    {
        if (!IsConnected || _handle is null)
            return;

        XboxOneProtocol.BuildHidRumbleReport(_buf, 0f, 0f, 0f, 0f, durationTenMs: 1);
        WriteReport(_handle, _buf);
        _wasNonZero = false;
    }

    private bool WriteReport(SafeFileHandle handle, byte[] report)
    {
        if (_preferSetOutputReport)
            return Win32Hid.SetOutputReport(handle, report) || Win32Hid.WriteBytes(handle, report, out _);

        return Win32Hid.WriteBytes(handle, report, out _) || Win32Hid.SetOutputReport(handle, report);
    }

    private static bool IsXboxGipChildHid(HidDeviceInfo dev) =>
        dev.VendorId == HardwareModuleInfo.MicrosoftVendorId
        && dev.ProductId == XboxOneProtocol.MicrosoftXboxGipHidProductId;

    private void Disconnect()
    {
        _handle?.Dispose();
        _handle = null;
        _deviceInfo = null;
        _wasNonZero = false;
    }

    public void Dispose()
    {
        ReleaseAll();
        Disconnect();
    }
}
