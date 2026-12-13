using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Native;

namespace IRacingGamepadToolbox.Hardware.DualSense;

/// <summary>
/// High-frequency physical DualSense HID input reader feeding the >=250 Hz curve remapper thread.
/// </summary>
public sealed class DualSenseInputReader : IPhysicalInputReader
{
    private static readonly ushort[] SupportedPids =
    [
        HardwareModuleInfo.DualSenseProductId,
        HardwareModuleInfo.DualSenseEdgeProductId
    ];

    private SafeFileHandle? _handle;
    private HidDeviceInfo? _deviceInfo;
    private byte[] _readBuf = new byte[78];

    public string ReaderId => "dualsense-hid-reader";
    public string DeviceName => _deviceInfo is null ? "未连接" : $"PS5 DualSense ({(_deviceInfo.IsBluetooth ? "BT" : "USB")})";
    public bool IsConnected => _handle is { IsInvalid: false, IsClosed: false };
    public int? LastBatteryPercent { get; private set; }

    public bool TryOpen()
    {
        Close();
        var devices = Win32Hid.EnumerateHidDevices(HardwareModuleInfo.SonyVendorId, SupportedPids);
        foreach (var dev in devices)
        {
            var handle = Win32Hid.OpenDevice(dev.DevicePath, read: true, write: false);
            if (handle.IsInvalid)
                continue;

            _handle = handle;
            _deviceInfo = dev;
            _readBuf = new byte[Math.Max(78, dev.InputReportByteLength)];
            return true;
        }
        return false;
    }

    public bool TryPoll(out RawGamepadState state)
    {
        state = default;
        if (!IsConnected || _handle is null || _deviceInfo is null)
            return false;

        if (!Win32Hid.ReadBytes(_handle, _readBuf, out uint bytesRead) || bytesRead == 0)
        {
            Close();
            return false;
        }

        bool ok = DualSenseProtocol.TryParseInputReport(
            _readBuf.AsSpan(0, (int)bytesRead),
            _deviceInfo.IsBluetooth,
            Stopwatch.GetTimestamp(),
            out state,
            out int? battery);

        if (battery.HasValue)
            LastBatteryPercent = battery;

        return ok;
    }

    private void Close()
    {
        _handle?.Dispose();
        _handle = null;
        _deviceInfo = null;
    }

    public void Dispose() => Close();
}
