using System.Diagnostics;
using System.Runtime.InteropServices;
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
    private volatile bool _enableUsbAudioHaptics;
    private readonly DualSenseAudioHapticsEngine _audioHaptics = new();
    private SafeFileHandle? _handle;
    private HidDeviceInfo? _deviceInfo;
    private byte[] _outputBuf = new byte[DualSenseProtocol.UsbOutputReportLength];
    private readonly byte[] _lastLeftBlock = new byte[11];
    private readonly byte[] _lastRightBlock = new byte[11];
    private readonly byte[] _curLeftBlock = new byte[11];
    private readonly byte[] _curRightBlock = new byte[11];

    private long _lastWriteTimestamp;
    private long _lastLeftTriggerTimestamp;
    private long _lastRightTriggerTimestamp;
    private long _lastAudioUpgradeProbeTimestamp;
    private bool _hasSentInitialTriggers;
    private bool _useVibrationV2;
    private bool _preferSetOutputReport;
    private byte _btSequence;
    private int _consecutiveWriteFailures;

    public DualSenseHidBackend(bool usbOnly = false, bool enableUsbAudioHaptics = true)
    {
        _usbOnly = usbOnly;
        _enableUsbAudioHaptics = enableUsbAudioHaptics;
    }

    public bool EnableUsbAudioHaptics => _enableUsbAudioHaptics;

    public static bool HasConnectedDevice(bool usbOnly = false) =>
        Win32Hid.EnumerateHidDevices(HardwareModuleInfo.SonyVendorId, SupportedPids)
            .Any(d => (!usbOnly || !d.IsBluetooth) &&
                      (d.OutputReportByteLength >= DualSenseProtocol.UsbOutputReportLength ||
                       (d.OutputReportByteLength == 0 && (d.UsagePage == 0 || (d.UsagePage == 0x01 && d.Usage is 0x05 or 0x04)))));

    public string BackendId => "dualsense-hid";
    public bool IsConnected => _handle is { IsInvalid: false, IsClosed: false };
    public bool IsHdAudioHapticsActive => _audioHaptics.IsActive;
    public string HdAudioStatus => _audioHaptics.LastStatus;
    public int LastWriteWin32Error { get; private set; }

    public string DisplayName => _deviceInfo is null
        ? "DualSense 原生 HID (未连接)"
        : $"{ResolveDeviceDisplayLabel(_deviceInfo)} ({(_deviceInfo.IsBluetooth ? "蓝牙 HID" : (_audioHaptics.IsActive ? "USB HD 触觉 + HID" : "USB HID"))})";

    public HapticCapabilities Capabilities => new()
    {
        Family = ControllerFamily.DualSense,
        Transport = _deviceInfo?.IsBluetooth == true ? ControllerTransport.BluetoothHid : ControllerTransport.UsbHid,
        HasBodyMotors = true,
        HasTriggerRumble = true,
        HasAdaptiveResistance = true,
        SupportsBackgroundTriggerHaptics = true,
        CapabilityNote = _deviceInfo?.IsBluetooth == true
            ? $"蓝牙原生 HID (0x31 + CRC32, {_outputBuf.Length}B, {(_useVibrationV2 ? "Vib v2" : "Vib v1")}, <=40 Hz)，后台全功能支持。"
            : _audioHaptics.IsActive
                ? $"USB 48kHz HD 触觉 (音圈 3/4 声道直驱 + HID 0x02 {_outputBuf.Length}B 自适应扳机)，后台全功能支持，最低延迟。"
                : $"USB 原生 HID (0x02, {_outputBuf.Length}B, {(_useVibrationV2 ? "Vib v2" : "Vib v1")})，后台全功能支持，最低延迟。"
    };

    public bool TryConnect()
    {
        Disconnect();

        var devices = Win32Hid.EnumerateHidDevices(HardwareModuleInfo.SonyVendorId, SupportedPids)
            .Where(d => (!_usbOnly || !d.IsBluetooth) &&
                        (d.OutputReportByteLength >= DualSenseProtocol.UsbOutputReportLength ||
                         (d.OutputReportByteLength == 0 && (d.UsagePage == 0 || (d.UsagePage == 0x01 && d.Usage is 0x05 or 0x04)))))
            .OrderByDescending(d => d.UsagePage == 0x01 && d.Usage is 0x05 or 0x04 ? 2 : 0)
            .ThenBy(d => d.IsBluetooth ? 1 : 0)
            .ThenByDescending(d => d.OutputReportByteLength >= DualSenseProtocol.UsbOutputReportLength ? 1 : 0)
            .ToList();
        foreach (var dev in devices)
        {
            var handle = Win32Hid.OpenDevice(dev.DevicePath, read: true, write: true);
            if (handle.IsInvalid)
                continue;

            int bufLen = DualSenseProtocol.ResolveOutputBufferLength(dev.IsBluetooth, dev.OutputReportByteLength);
            ushort? firmwareUpdateVersion = null;

            if (dev.IsBluetooth)
            {
                // Feature Report 0x05 handshake switches BT firmware into full extended 0x31 mode
                byte[] feat05 = new byte[Math.Max(41, dev.FeatureReportByteLength)];
                feat05[0] = 0x05;
                Win32Hid.GetFeatureReport(handle, feat05);
            }

            // Query Feature Report 0x20 to detect DualSense firmware version for Vibration v2 support.
            // DualSense Edge (0x0DF2) always uses Vibration v2 even if feature query is unavailable.
            if (!DualSenseProtocol.IsDualSenseEdge(dev.ProductId))
            {
                int featLen = Math.Max(64, dev.FeatureReportByteLength);
                byte[] feat20 = new byte[featLen];
                feat20[0] = DualSenseProtocol.FeatureReportFirmwareInfo;
                if (Win32Hid.GetFeatureReport(handle, feat20) &&
                    DualSenseProtocol.TryParseFirmwareUpdateVersion(feat20, out ushort parsedVer))
                {
                    firmwareUpdateVersion = parsedVer;
                }
            }

            _handle = handle;
            _deviceInfo = dev;
            _outputBuf = new byte[bufLen];
            _useVibrationV2 = DualSenseProtocol.ShouldUseVibrationV2(dev.ProductId, firmwareUpdateVersion);
            _preferSetOutputReport = false;
            _btSequence = 0;
            _hasSentInitialTriggers = false;
            _consecutiveWriteFailures = 0;
            LastWriteWin32Error = 0;

            // On wired USB, attempt 48 kHz 4-channel WASAPI HD Haptics (channels 3 & 4 voice-coil direct drive).
            // Automatically falls back to optimized HID Vibration v2 if the USB audio endpoint is disabled or absent,
            // and retries every ~3s via PollMaintenance() in case Windows enumerates the USB audio endpoint late.
            _lastAudioUpgradeProbeTimestamp = Stopwatch.GetTimestamp();
            if (!dev.IsBluetooth && _enableUsbAudioHaptics && _audioHaptics.TryStart(dev.ProductId))
            {
                var zero = HapticFrame.Zero;
                WriteFrame(in zero, updateRightTrigger: true, updateLeftTrigger: true, DualSenseBodyRumbleMode.AudioHapticsRelease);
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Live-toggles USB 48 kHz HD Audio Haptics without disconnecting HID triggers.
    /// </summary>
    public void SetEnableUsbAudioHaptics(bool enabled)
    {
        if (_enableUsbAudioHaptics == enabled)
            return;

        _enableUsbAudioHaptics = enabled;
        _lastAudioUpgradeProbeTimestamp = 0; // Allow immediate probe when toggled ON

        if (!enabled && _audioHaptics.IsActive)
        {
            _audioHaptics.Stop();
            if (IsConnected && _deviceInfo is { IsBluetooth: false })
            {
                var zero = HapticFrame.Zero;
                DualSenseBodyRumbleMode hidMode = _useVibrationV2 ? DualSenseBodyRumbleMode.VibrationV2 : DualSenseBodyRumbleMode.LegacyV1;
                WriteFrame(in zero, updateRightTrigger: true, updateLeftTrigger: true, hidMode);
            }
        }
    }

    /// <summary>
    /// Periodic maintenance hook (safe at 60 Hz even while idle on Dashboard):
    /// automatically upgrades a wired DualSense / DualSense Edge connection from HID rumble to 48 kHz
    /// WASAPI HD Audio Haptics once Windows finishes enumerating the controller's 4-channel USB audio endpoint.
    /// Returns true when an automatic upgrade to 48 kHz HD Haptics just occurred.
    /// </summary>
    public bool PollMaintenance()
    {
        if (!IsConnected || _handle is null || _deviceInfo is null || _deviceInfo.IsBluetooth)
            return false;

        if (!_enableUsbAudioHaptics)
        {
            if (_audioHaptics.IsActive)
            {
                _audioHaptics.Stop();
                var zero = HapticFrame.Zero;
                DualSenseBodyRumbleMode hidMode = _useVibrationV2 ? DualSenseBodyRumbleMode.VibrationV2 : DualSenseBodyRumbleMode.LegacyV1;
                WriteFrame(in zero, updateRightTrigger: true, updateLeftTrigger: true, hidMode);
            }
            return false;
        }

        if (_audioHaptics.IsActive)
            return false;

        long now = Stopwatch.GetTimestamp();
        if (_lastAudioUpgradeProbeTimestamp > 0 && ElapsedSeconds(_lastAudioUpgradeProbeTimestamp, now) < 3.0)
            return false;

        _lastAudioUpgradeProbeTimestamp = now;
        if (!_audioHaptics.TryStart(_deviceInfo.ProductId))
            return false;

        var releaseFrame = HapticFrame.Zero;
        WriteFrame(in releaseFrame, updateRightTrigger: true, updateLeftTrigger: true, DualSenseBodyRumbleMode.AudioHapticsRelease);
        _hasSentInitialTriggers = false;
        return true;
    }

    public void Submit(in HapticFrame frame)
    {
        if (!IsConnected || _handle is null || _deviceInfo is null)
            return;

        _ = PollMaintenance();

        bool hdAudioActive = !_deviceInfo.IsBluetooth && _audioHaptics.IsActive;
        if (hdAudioActive)
            _audioHaptics.Submit(in frame);

        long now = Stopwatch.GetTimestamp();
        double minIntervalSec = _deviceInfo.IsBluetooth ? (1.0 / 40.0) : (1.0 / 120.0);
        if (_lastWriteTimestamp > 0 && ElapsedSeconds(_lastWriteTimestamp, now) < minIntervalSec)
            return;

        DualSenseProtocol.EncodeTriggerBlock(frame.LeftTrigger, _curLeftBlock);
        DualSenseProtocol.EncodeTriggerBlock(frame.RightTrigger, _curRightBlock);

        bool leftDirty = ShouldSendTriggerUpdate(_curLeftBlock, _lastLeftBlock, _lastLeftTriggerTimestamp, now);
        bool rightDirty = ShouldSendTriggerUpdate(_curRightBlock, _lastRightBlock, _lastRightTriggerTimestamp, now);

        // When 48 kHz USB audio drives the body voice coils, only transmit HID packets when triggers need updating!
        if (hdAudioActive && !leftDirty && !rightDirty)
            return;

        DualSenseBodyRumbleMode bodyMode = hdAudioActive
            ? DualSenseBodyRumbleMode.AudioHapticsPassthrough
            : (_useVibrationV2 ? DualSenseBodyRumbleMode.VibrationV2 : DualSenseBodyRumbleMode.LegacyV1);

        bool ok = WriteFrame(in frame, rightDirty, leftDirty, bodyMode);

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
        _audioHaptics.ReleaseAll();

        if (!IsConnected || _handle is null || _deviceInfo is null)
            return;

        var zero = HapticFrame.Zero;
        DualSenseBodyRumbleMode bodyMode = !_deviceInfo.IsBluetooth && _audioHaptics.IsActive
            ? DualSenseBodyRumbleMode.AudioHapticsPassthrough
            : (_useVibrationV2 ? DualSenseBodyRumbleMode.VibrationV2 : DualSenseBodyRumbleMode.LegacyV1);
        WriteFrame(in zero, updateRightTrigger: true, updateLeftTrigger: true, bodyMode);

        _hasSentInitialTriggers = false;
        Array.Clear(_lastLeftBlock);
        Array.Clear(_lastRightBlock);
        _lastLeftBlock[0] = 0x05;
        _lastRightBlock[0] = 0x05;
    }

    private bool WriteFrame(
        in HapticFrame frame,
        bool updateRightTrigger,
        bool updateLeftTrigger,
        DualSenseBodyRumbleMode bodyMode)
    {
        if (_handle is null || _deviceInfo is null)
            return false;

        if (_deviceInfo.IsBluetooth)
        {
            DualSenseProtocol.BuildBluetoothOutputReport(
                _outputBuf,
                in frame,
                updateRightTrigger,
                updateLeftTrigger,
                _useVibrationV2,
                _btSequence);
            _btSequence = (byte)((_btSequence + 1) & 0x0F);
        }
        else
        {
            DualSenseProtocol.BuildUsbOutputReport(
                _outputBuf,
                in frame,
                updateRightTrigger,
                updateLeftTrigger,
                bodyMode);
        }

        if (_preferSetOutputReport)
        {
            if (Win32Hid.SetOutputReport(_handle, _outputBuf))
            {
                LastWriteWin32Error = 0;
                return true;
            }

            LastWriteWin32Error = Marshal.GetLastWin32Error();
            if (Win32Hid.WriteBytes(_handle, _outputBuf, out _))
            {
                _preferSetOutputReport = false;
                LastWriteWin32Error = 0;
                return true;
            }

            LastWriteWin32Error = Marshal.GetLastWin32Error();
            return false;
        }

        if (Win32Hid.WriteBytes(_handle, _outputBuf, out _))
        {
            LastWriteWin32Error = 0;
            return true;
        }

        LastWriteWin32Error = Marshal.GetLastWin32Error();

        // Fallback to HidD_SetOutputReport when a HID minidriver (especially BT stacks) rejects WriteFile.
        if (Win32Hid.SetOutputReport(_handle, _outputBuf))
        {
            _preferSetOutputReport = true;
            LastWriteWin32Error = 0;
            return true;
        }

        LastWriteWin32Error = Marshal.GetLastWin32Error();
        return false;
    }

    private static string ResolveDeviceDisplayLabel(HidDeviceInfo info)
    {
        if (!string.IsNullOrWhiteSpace(info.ProductName))
            return info.ProductName;

        return DualSenseProtocol.IsDualSenseEdge(info.ProductId)
            ? "PS5 DualSense Edge"
            : "PS5 DualSense";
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
        _audioHaptics.Stop();
        _handle?.Dispose();
        _handle = null;
        _deviceInfo = null;
        _useVibrationV2 = false;
        _preferSetOutputReport = false;
        _btSequence = 0;
        _hasSentInitialTriggers = false;
        _consecutiveWriteFailures = 0;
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
