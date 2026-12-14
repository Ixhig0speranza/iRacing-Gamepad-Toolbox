using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Native;

namespace IRacingGamepadToolbox.Hardware.DualSense;

/// <summary>
/// Native PS5 DualSense / DualSense Edge HID backend supporting USB (0x02) and Bluetooth (0x31 + CRC32).
/// Gates adaptive trigger flag bits strictly on state change or 500ms keepalive to avoid firmware clicking.
/// </summary>
public sealed class DualSenseHidBackend : IHapticBackend
{
    private static readonly ushort[] SupportedPids =
    [
        HardwareModuleInfo.DualSenseProductId,
        HardwareModuleInfo.DualSenseEdgeProductId
    ];

    private readonly bool _usbOnly;
    private SafeFileHandle? _handle;
    private HidDeviceInfo? _deviceInfo;
    private readonly byte[] _usbBuf = new byte[DualSenseProtocol.UsbOutputReportLength];
    private readonly byte[] _btBuf = new byte[DualSenseProtocol.BtOutputReportLength];
    private readonly byte[] _lastLeftBlock = new byte[11];
    private readonly byte[] _lastRightBlock = new byte[11];
    private readonly byte[] _curLeftBlock = new byte[11];
    private readonly byte[] _curRightBlock = new byte[11];

    private long _lastWriteTimestamp;
    private long _lastLeftTriggerTimestamp;
    private long _lastRightTriggerTimestamp;
    private bool _hasSentInitialTriggers;
    private int _consecutiveWriteFailures;

    public DualSenseHidBackend(bool usbOnly = false)
    {
        _usbOnly = usbOnly;
    }

    public static bool HasConnectedDevice(bool usbOnly = false) =>
        Win32Hid.EnumerateHidDevices(HardwareModuleInfo.SonyVendorId, SupportedPids)
            .Any(d => !usbOnly || !d.IsBluetooth);

    public string BackendId => "dualsense-hid";
    public bool IsConnected => _handle is { IsInvalid: false, IsClosed: false };

    public string DisplayName => _deviceInfo is null
        ? "DualSense 原生 HID (未连接)"
        : $"{(string.IsNullOrWhiteSpace(_deviceInfo.ProductName) ? "PS5 DualSense" : _deviceInfo.ProductName)} ({(_deviceInfo.IsBluetooth ? "蓝牙 HID" : "USB HID")})";

    public HapticCapabilities Capabilities => new()
    {
        Family = ControllerFamily.DualSense,
        Transport = _deviceInfo?.IsBluetooth == true ? ControllerTransport.BluetoothHid : ControllerTransport.UsbHid,
        HasBodyMotors = true,
        HasTriggerRumble = true,
        HasAdaptiveResistance = true,
        SupportsBackgroundTriggerHaptics = true,
        CapabilityNote = _deviceInfo?.IsBluetooth == true
            ? "蓝牙原生 HID (0x31 + CRC32, <=40 Hz)，后台全功能支持。"
            : "USB 原生 HID (0x02)，后台全功能支持，最低延迟。"
    };

    public bool TryConnect()
    {
        Disconnect();

        var devices = Win32Hid.EnumerateHidDevices(HardwareModuleInfo.SonyVendorId, SupportedPids)
            .Where(d => !_usbOnly || !d.IsBluetooth)
            .OrderByDescending(d => d.UsagePage == 0x01 && d.Usage is 0x05 or 0x04 ? 2 : 0)
            .ThenBy(d => d.IsBluetooth ? 1 : 0)
            .ThenByDescending(d => d.OutputReportByteLength >= DualSenseProtocol.UsbOutputReportLength ? 1 : 0)
            .ToList();
        foreach (var dev in devices)
        {
            var handle = Win32Hid.OpenDevice(dev.DevicePath, read: true, write: true);
            if (handle.IsInvalid)
                continue;

            _handle = handle;
            _deviceInfo = dev;
            _hasSentInitialTriggers = false;

            if (dev.IsBluetooth)
            {
                // Feature Report 0x05 handshake switches BT firmware into full extended 0x31 mode
                byte[] feat = new byte[Math.Max(41, dev.FeatureReportByteLength)];
                feat[0] = 0x05;
                Win32Hid.GetFeatureReport(handle, feat);
            }

            return true;
        }

        return false;
    }

    public void Submit(in HapticFrame frame)
    {
        if (!IsConnected || _handle is null || _deviceInfo is null)
            return;

        long now = Stopwatch.GetTimestamp();
        double minIntervalSec = _deviceInfo.IsBluetooth ? (1.0 / 40.0) : (1.0 / 120.0);
        if (_lastWriteTimestamp > 0 && ElapsedSeconds(_lastWriteTimestamp, now) < minIntervalSec)
            return;

        DualSenseProtocol.EncodeTriggerBlock(frame.LeftTrigger, _curLeftBlock);
        DualSenseProtocol.EncodeTriggerBlock(frame.RightTrigger, _curRightBlock);

        bool leftDirty = ShouldSendTriggerUpdate(_curLeftBlock, _lastLeftBlock, _lastLeftTriggerTimestamp, now);
        bool rightDirty = ShouldSendTriggerUpdate(_curRightBlock, _lastRightBlock, _lastRightTriggerTimestamp, now);

        bool ok;
        if (_deviceInfo.IsBluetooth)
        {
            DualSenseProtocol.BuildBluetoothOutputReport(_btBuf, in frame, rightDirty, leftDirty);
            ok = Win32Hid.WriteBytes(_handle, _btBuf, out _);
        }
        else
        {
            DualSenseProtocol.BuildUsbOutputReport(_usbBuf, in frame, rightDirty, leftDirty);
            ok = Win32Hid.WriteBytes(_handle, _usbBuf, out _);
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
        _hasSentInitialTriggers = true;
        if (leftDirty)
        {
            Buffer.BlockCopy(_curLeftBlock, 0, _lastLeftBlock, 0, 11);
            _lastLeftTriggerTimestamp = now;
        }
        if (rightDirty)
        {
            Buffer.BlockCopy(_curRightBlock, 0, _lastRightBlock, 0, 11);
            _lastRightTriggerTimestamp = now;
        }
    }

    public void ReleaseAll()
    {
        if (!IsConnected || _handle is null || _deviceInfo is null)
            return;

        var zero = HapticFrame.Zero;
        if (_deviceInfo.IsBluetooth)
        {
            DualSenseProtocol.BuildBluetoothOutputReport(_btBuf, in zero, updateRightTrigger: true, updateLeftTrigger: true);
            Win32Hid.WriteBytes(_handle, _btBuf, out _);
        }
        else
        {
            DualSenseProtocol.BuildUsbOutputReport(_usbBuf, in zero, updateRightTrigger: true, updateLeftTrigger: true);
            Win32Hid.WriteBytes(_handle, _usbBuf, out _);
        }

        _hasSentInitialTriggers = false;
        Array.Clear(_lastLeftBlock);
        Array.Clear(_lastRightBlock);
        _lastLeftBlock[0] = 0x05;
        _lastRightBlock[0] = 0x05;
    }

    private bool ShouldSendTriggerUpdate(byte[] curBlock, byte[] lastBlock, long lastTimestamp, long now)
    {
        if (!_hasSentInitialTriggers)
            return true;

        double elapsed = ElapsedSeconds(lastTimestamp, now);

        // Mode transitions (Off <-> Resistance <-> Vibration) MUST transmit immediately with zero latency!
        if (curBlock[0] != lastBlock[0])
            return true;

        if (elapsed >= 0.50)
            return true;

        if (curBlock.AsSpan().SequenceEqual(lastBlock))
            return false;

        // Within active 0x26 vibration, wait >=75 ms between same-mode tweaks so DualSense firmware
        // completes full mechanical oscillation cycles instead of resetting the phase timer every 16 ms!
        if (curBlock[0] == 0x26)
            return elapsed >= 0.075;

        // Within 0x21 resistance, pace updates to ~35 ms for smooth gear ramp without chatter
        if (curBlock[0] == 0x21)
            return elapsed >= 0.035;

        return true;
    }

    private void Disconnect()
    {
        _handle?.Dispose();
        _handle = null;
        _deviceInfo = null;
        _hasSentInitialTriggers = false;
        Array.Clear(_lastLeftBlock);
        Array.Clear(_lastRightBlock);
        _lastLeftBlock[0] = 0x05;
        _lastRightBlock[0] = 0x05;
    }

    public void Dispose()
    {
        ReleaseAll();
        Disconnect();
    }

    private static double ElapsedSeconds(long startTicks, long endTicks) =>
        (endTicks - startTicks) / (double)Stopwatch.Frequency;
}
