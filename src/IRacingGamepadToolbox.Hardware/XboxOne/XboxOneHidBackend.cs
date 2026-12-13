using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Native;

namespace IRacingGamepadToolbox.Hardware.XboxOne;

/// <summary>
/// Tier 1 Xbox One / Series X|S 4-motor backend via native HID Output Report 0x03.
/// Works 100% reliably over Bluetooth even when iRacing 手柄工具箱 is completely unfocused/backgrounded.
/// </summary>
public sealed class XboxOneHidBackend : IHapticBackend
{
    private SafeFileHandle? _handle;
    private HidDeviceInfo? _deviceInfo;
    private readonly byte[] _buf = new byte[XboxOneProtocol.OutputReportLength];
    private long _lastWriteTimestamp;
    private int _consecutiveWriteFailures;
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();

    public string BackendId => "xbox-hid";
    public bool IsConnected => _handle is { IsInvalid: false, IsClosed: false };

    public string DisplayName => _deviceInfo is null
        ? "Xbox One / Series 原生 HID (未连接)"
        : $"{(string.IsNullOrWhiteSpace(_deviceInfo.ProductName) ? "Xbox Wireless Controller" : _deviceInfo.ProductName)} ({(_deviceInfo.IsBluetooth ? "蓝牙 HID 4马达" : "USB HID 4马达")})";

    public HapticCapabilities Capabilities => new()
    {
        Family = ControllerFamily.XboxOne,
        Transport = _deviceInfo?.IsBluetooth == true ? ControllerTransport.BluetoothHid : ControllerTransport.UsbHid,
        HasBodyMotors = true,
        HasTriggerRumble = true,
        HasAdaptiveResistance = false,
        SupportsBackgroundTriggerHaptics = true,
        CapabilityNote = "Xbox 蓝牙/原生 HID Report 0x03 四马达独立驱动（后台无焦点完全生效；硬件无齿轮阻尼机构，阻尼项已自动置灰）。"
    };

    public bool TryConnect()
    {
        Disconnect();

        var devices = Win32Hid.EnumerateHidDevices(HardwareModuleInfo.MicrosoftVendorId, XboxOneProtocol.KnownProductIds);
        // Only target HID collections that explicitly expose >=9 byte Output Reports (Report 0x03)
        // so we NEVER open/probe unrelated audio or vendor HID endpoints!
        var ordered = devices
            .Where(d => d.OutputReportByteLength >= XboxOneProtocol.OutputReportLength)
            .OrderByDescending(d => d.IsBluetooth);

        foreach (var dev in ordered)
        {
            var handle = Win32Hid.OpenDevice(dev.DevicePath, read: false, write: true);
            if (handle.IsInvalid)
                handle = Win32Hid.OpenDevice(dev.DevicePath, read: true, write: true);
            if (handle.IsInvalid)
                continue;

            // Probe write a silent zero-motor Report 0x03 to verify this HID collection accepts motor output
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
        float lt = XboxOneProtocol.EvaluateImpulseTriggerIntensity(frame.LeftTrigger.Vibration, tSec);
        float rt = XboxOneProtocol.EvaluateImpulseTriggerIntensity(frame.RightTrigger.Vibration, tSec);

        XboxOneProtocol.BuildHidRumbleReport(_buf, frame.BodyLowMotor, frame.BodyHighMotor, lt, rt, durationTenMs: 35);

        bool ok = Win32Hid.WriteBytes(_handle, _buf, out _);
        if (!ok)
        {
            ok = Win32Hid.SetOutputReport(_handle, _buf);
        }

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
