using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Native;

namespace IRacingGamepadToolbox.Hardware.DualSense;

/// <summary>
/// Clean-room DSX v3 UDP JSON wireless companion backend (127.0.0.1:6969).
/// Keeps DualSense wired HID completely untouched while enabling wireless DS5 haptics via DSX:
///   - L2/R2 adaptive trigger damping and 4-40 Hz variable vibration over DSX UDP JSON
///   - Left/right grip rumble works in BOTH DSX Native (Emulation Off, recommended with Toolbox Remapping)
///     and DSX Xbox 360 Emulation: uses XInput when a non-virtual XInput slot exists, otherwise sends
///     body-only (flag0 = 0x03, trigger update bits OFF) HID reports so DSX retains exclusive trigger control.
/// </summary>
public sealed class DsxUdpBackend : IHapticBackend
{
    private const int SioUdpConnReset = -1744830452; // 0x9800000C

    private readonly string _host;
    private readonly int _port;
    private readonly int _controllerIndex;
    private readonly Func<int>? _excludedSlotProvider;
    private readonly bool _requireServerResponse;
    private UdpClient? _udp;
    private IPEndPoint? _endpoint;

    // Optional body-only HID fallback when DSX is set to Native / Emulation Off (zero XInput slot from DSX)
    private SafeFileHandle? _hidBodyHandle;
    private bool _hidBodyIsBluetooth;
    private bool _hidBodyUseVibrationV2;
    private bool _hidBodyPreferSetOutputReport;
    private byte _hidBodyBtSequence;
    private byte[] _hidBodyOutputBuf = new byte[DualSenseProtocol.UsbOutputReportLength];
    private long _lastHidProbeTimestamp;
    private long _lastHidWriteTimestamp;
    private bool _hidBodyWasNonZero;

    private string _lastPayload = string.Empty;
    private long _lastSendTimestamp;
    private long _lastHeartbeatTimestamp;
    private long _lastResponseTimestamp;
    private bool _remoteConnected;

    public string BackendId => "dsx-udp";
    public bool IsConnected => _udp is not null && (!_requireServerResponse || HasServerResponse);
    public bool HasServerResponse => _lastResponseTimestamp > 0 && ((Stopwatch.GetTimestamp() - _lastResponseTimestamp) / (double)Stopwatch.Frequency) < 8.0;
    public bool IsRemoteControllerConnected => _remoteConnected;

    public string DisplayName => HasServerResponse
        ? $"DS5 无线连接 · DSX ({_host}:{_port}){(_remoteConnected ? " · 已连通" : "")}"
        : $"DS5 无线连接 · DSX ({_host}:{_port}) · 等待 DSX 响应";

    public HapticCapabilities Capabilities => new()
    {
        Family = ControllerFamily.DualSense,
        Transport = ControllerTransport.DsxUdp,
        HasBodyMotors = true,
        HasTriggerRumble = true,
        HasAdaptiveResistance = true,
        SupportsBackgroundTriggerHaptics = true,
        BatteryPercent = null,
        CapabilityNote = HasServerResponse
            ? "连接方式：DSX 无线协同（UDP 6969） · 支持振动：机身双马达左右独立震动 + L2/R2 变频扳机振动与物理阻尼"
            : "连接方式：DSX 无线协同（UDP 6969，等待响应） · 支持振动：机身双马达左右独立震动 + L2/R2 变频扳机振动与物理阻尼"
    };

    public DsxUdpBackend(
        string host = "127.0.0.1",
        int port = HardwareModuleInfo.DefaultDsxUdpPort,
        int controllerIndex = 0,
        Func<int>? excludedSlotProvider = null,
        bool requireServerResponse = false)
    {
        _host = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host;
        _port = port is > 0 and <= 65535 ? port : HardwareModuleInfo.DefaultDsxUdpPort;
        _controllerIndex = Math.Max(0, controllerIndex);
        _excludedSlotProvider = excludedSlotProvider;
        _requireServerResponse = requireServerResponse;
    }

    public bool TryConnect()
    {
        Dispose();
        try
        {
            _udp = new UdpClient(0);
            try
            {
                // Disable Windows ICMP Port-Unreachable socket poisoning (WSAECONNRESET)
                _udp.Client.IOControl((IOControlCode)SioUdpConnReset, [0, 0, 0, 0], null);
            }
            catch
            {
            }

            _udp.Client.Blocking = false;
            var ip = IPAddress.TryParse(_host, out var parsed) ? parsed : IPAddress.Loopback;
            _endpoint = new IPEndPoint(ip, _port);
            _lastPayload = string.Empty;
            _lastResponseTimestamp = 0;

            // Lightweight probe to DSX UDP port 6969
            SendRawJson("{\"instructions\":[]}");
            _lastSendTimestamp = Stopwatch.GetTimestamp();
            _lastHeartbeatTimestamp = _lastSendTimestamp;

            for (int i = 0; i < 10; i++)
            {
                Thread.Sleep(16);
                DrainResponses();
                if (HasServerResponse)
                    break;
            }

            if (_requireServerResponse)
            {
                bool hasBtDualSense = Win32Hid.EnumerateHidDevices(
                    HardwareModuleInfo.SonyVendorId,
                    [HardwareModuleInfo.DualSenseProductId, HardwareModuleInfo.DualSenseEdgeProductId])
                    .Any(d => d.IsBluetooth);

                if (!HasServerResponse || (!_remoteConnected && !hasBtDualSense))
                {
                    Dispose();
                    return false;
                }
            }

            return true;
        }
        catch
        {
            Dispose();
            return false;
        }
    }

    public void PollMaintenance(bool isActivelyDriving)
    {
        if (_udp is null || _endpoint is null)
            return;

        DrainResponses();

        if (!isActivelyDriving)
        {
            long now = Stopwatch.GetTimestamp();
            double sinceHb = _lastHeartbeatTimestamp > 0
                ? (now - _lastHeartbeatTimestamp) / (double)Stopwatch.Frequency
                : 99.0;

            if (sinceHb >= 2.0)
            {
                SendRawJson("{\"instructions\":[]}");
                _lastHeartbeatTimestamp = now;
            }
        }
    }

    public void Submit(in HapticFrame frame)
    {
        if (_udp is null || _endpoint is null)
            return;

        // 1. Body rumble:
        //    - If DSX emulates an Xbox 360 slot (non-virtual XInput), send XInput rumble with DS5 4% noise gate.
        //    - If DSX is in Native / Emulation Off mode (zero non-virtual XInput slot), drive DS5 body voice coils
        //      directly via shared HID with trigger-update bits OFF (flag0 = 0x03) so DSX owns L2/R2 cleanly!
        int excluded = _excludedSlotProvider?.Invoke() ?? -1;
        float low = ShapeDs5VoiceCoil(frame.BodyLowMotor);
        float high = ShapeDs5VoiceCoil(frame.BodyHighMotor);
        int sentXInput = XInputNative.SetVibrationAllConnected(low, high, excluded);
        if (sentXInput == 0)
            SubmitBodyOnlyHid(in frame);

        long now = Stopwatch.GetTimestamp();
        double elapsed = _lastSendTimestamp > 0 ? (now - _lastSendTimestamp) / (double)Stopwatch.Frequency : 99.0;
        if (elapsed < (1.0 / 50.0))
        {
            DrainResponses();
            return;
        }

        string json = EncodeFrameJson(in frame, _controllerIndex);
        if (json != _lastPayload || elapsed >= 0.45)
        {
            SendRawJson(json);
            _lastPayload = json;
            _lastSendTimestamp = now;
            _lastHeartbeatTimestamp = now;
        }

        DrainResponses();
    }

    public void ReleaseAll()
    {
        int excluded = _excludedSlotProvider?.Invoke() ?? -1;
        XInputNative.SetVibrationAllConnected(0f, 0f, excluded);
        ReleaseBodyOnlyHid();

        if (_udp is not null && _endpoint is not null)
        {
            string json = EncodeFrameJson(HapticFrame.Zero, _controllerIndex);
            SendRawJson(json);
            _lastPayload = json;
            _lastHeartbeatTimestamp = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>
    /// Pure static encoder for DSX v3 UDP TriggerUpdate JSON (unit-testable).
    /// Trigger side: 1 = Left, 2 = Right. Modes: 0 = Normal, 13 = Resistance, 17 = AutomaticGun (<= 40 Hz).
    /// </summary>
    public static string EncodeFrameJson(in HapticFrame frame, int controllerIndex = 0)
    {
        string leftParam = BuildTriggerParameters(controllerIndex, triggerSide: 1, frame.LeftTrigger);
        string rightParam = BuildTriggerParameters(controllerIndex, triggerSide: 2, frame.RightTrigger);
        return $"{{\"instructions\":[{{\"type\":1,\"parameters\":[{leftParam}]}},{{\"type\":1,\"parameters\":[{rightParam}]}}]}}";
    }

    private void SubmitBodyOnlyHid(in HapticFrame frame)
    {
        long now = Stopwatch.GetTimestamp();
        if (_hidBodyHandle is null || _hidBodyHandle.IsInvalid || _hidBodyHandle.IsClosed)
        {
            if (_lastHidProbeTimestamp > 0 && ((now - _lastHidProbeTimestamp) / (double)Stopwatch.Frequency) < 2.0)
                return;
            _lastHidProbeTimestamp = now;
            TryOpenBodyOnlyHid();
        }

        if (_hidBodyHandle is null || _hidBodyHandle.IsInvalid || _hidBodyHandle.IsClosed)
            return;

        bool isZero = frame.BodyLowMotor <= 0.04f && frame.BodyHighMotor <= 0.04f;
        double minIntervalSec = _hidBodyIsBluetooth ? (1.0 / 38.0) : (1.0 / 62.0);
        if (!(isZero && _hidBodyWasNonZero) &&
            _lastHidWriteTimestamp > 0 &&
            ((now - _lastHidWriteTimestamp) / (double)Stopwatch.Frequency) < minIntervalSec)
        {
            return;
        }

        bool ok = WriteBodyOnlyHidFrame(in frame);

        if (!ok)
        {
            CloseBodyOnlyHid();
            return;
        }

        _hidBodyWasNonZero = !isZero;
        _lastHidWriteTimestamp = now;
    }

    private void ReleaseBodyOnlyHid()
    {
        if (_hidBodyHandle is null || _hidBodyHandle.IsInvalid || _hidBodyHandle.IsClosed)
            return;

        var zero = HapticFrame.Zero;
        WriteBodyOnlyHidFrame(in zero);
        _hidBodyWasNonZero = false;
    }

    private bool WriteBodyOnlyHidFrame(in HapticFrame frame)
    {
        if (_hidBodyHandle is null || _hidBodyHandle.IsInvalid || _hidBodyHandle.IsClosed)
            return false;

        if (_hidBodyIsBluetooth)
        {
            DualSenseProtocol.BuildBluetoothOutputReport(
                _hidBodyOutputBuf,
                in frame,
                updateRightTrigger: false,
                updateLeftTrigger: false,
                _hidBodyUseVibrationV2,
                _hidBodyBtSequence);
            _hidBodyBtSequence = (byte)((_hidBodyBtSequence + 1) & 0x0F);
        }
        else
        {
            DualSenseProtocol.BuildUsbOutputReport(
                _hidBodyOutputBuf,
                in frame,
                updateRightTrigger: false,
                updateLeftTrigger: false,
                _hidBodyUseVibrationV2);
        }

        if (_hidBodyPreferSetOutputReport)
        {
            if (Win32Hid.SetOutputReport(_hidBodyHandle, _hidBodyOutputBuf))
                return true;
            if (Win32Hid.WriteBytes(_hidBodyHandle, _hidBodyOutputBuf, out _))
            {
                _hidBodyPreferSetOutputReport = false;
                return true;
            }
            return false;
        }

        if (Win32Hid.WriteBytes(_hidBodyHandle, _hidBodyOutputBuf, out _))
            return true;

        if (Win32Hid.SetOutputReport(_hidBodyHandle, _hidBodyOutputBuf))
        {
            _hidBodyPreferSetOutputReport = true;
            return true;
        }

        return false;
    }

    private void TryOpenBodyOnlyHid()
    {
        CloseBodyOnlyHid();
        var devices = Win32Hid.EnumerateHidDevices(
            HardwareModuleInfo.SonyVendorId,
            [HardwareModuleInfo.DualSenseProductId, HardwareModuleInfo.DualSenseEdgeProductId]);

        var ordered = devices
            .Where(d => d.OutputReportByteLength >= DualSenseProtocol.UsbOutputReportLength ||
                        (d.OutputReportByteLength == 0 && (d.UsagePage == 0 || (d.UsagePage == 0x01 && d.Usage is 0x05 or 0x04))))
            .OrderByDescending(d => d.UsagePage == 0x01 && d.Usage is 0x05 or 0x04)
            .ThenByDescending(d => d.IsBluetooth)
            .ToList();

        foreach (var dev in ordered)
        {
            var handle = Win32Hid.OpenDevice(dev.DevicePath, read: true, write: true);
            if (handle.IsInvalid)
                continue;

            bool isBt = dev.IsBluetooth;
            int bufLen = DualSenseProtocol.ResolveOutputBufferLength(isBt, dev.OutputReportByteLength);
            ushort? firmwareUpdateVersion = null;

            if (isBt)
            {
                // Ensure BT extended mode 0x31 is active without interfering with DSX
                byte[] feature = new byte[Math.Max(41, dev.FeatureReportByteLength)];
                feature[0] = 0x05;
                Win32Hid.GetFeatureReport(handle, feature);
            }

            if (!DualSenseProtocol.IsDualSenseEdge(dev.ProductId))
            {
                byte[] feat20 = new byte[Math.Max(64, dev.FeatureReportByteLength)];
                feat20[0] = DualSenseProtocol.FeatureReportFirmwareInfo;
                if (Win32Hid.GetFeatureReport(handle, feat20) &&
                    DualSenseProtocol.TryParseFirmwareUpdateVersion(feat20, out ushort parsedVer))
                {
                    firmwareUpdateVersion = parsedVer;
                }
            }

            _hidBodyHandle = handle;
            _hidBodyIsBluetooth = isBt;
            _hidBodyUseVibrationV2 = DualSenseProtocol.ShouldUseVibrationV2(dev.ProductId, firmwareUpdateVersion);
            _hidBodyPreferSetOutputReport = false;
            _hidBodyBtSequence = 0;
            _hidBodyOutputBuf = new byte[bufLen];
            _hidBodyWasNonZero = false;
            _lastHidWriteTimestamp = 0;
            return;
        }
    }

    private void CloseBodyOnlyHid()
    {
        _hidBodyHandle?.Dispose();
        _hidBodyHandle = null;
        _hidBodyUseVibrationV2 = false;
        _hidBodyPreferSetOutputReport = false;
        _hidBodyBtSequence = 0;
        _hidBodyWasNonZero = false;
    }

    private static float ShapeDs5VoiceCoil(float value01)
    {
        float v = Math.Clamp(value01, 0f, 1f);
        const float noiseGate = 0.04f;
        if (v <= noiseGate)
            return 0f;
        float rescaled = (v - noiseGate) / (1f - noiseGate);
        return Math.Clamp(MathF.Pow(rescaled, 1.12f), 0f, 1f);
    }

    private static string BuildTriggerParameters(int ctrlIdx, int triggerSide, TriggerCommand cmd)
    {
        if (cmd.Vibration.Amplitude > 0.02f)
        {
            int startZone = Math.Clamp((int)MathF.Round(cmd.Vibration.StartPosition * 9f), 0, 9);
            int strength = Math.Clamp((int)MathF.Round(cmd.Vibration.Amplitude * 8f), 2, 8);
            int freqHz = Math.Clamp(((int)MathF.Round(cmd.Vibration.FrequencyHz / 2f)) * 2, 4, 40);
            return $"{ctrlIdx},{triggerSide},17,{startZone},{strength},{freqHz}";
        }

        if (cmd.Resistance.Mode != TriggerResistanceMode.Off && cmd.Resistance.EndStrength > 0.02f)
        {
            int startZone = Math.Clamp((int)MathF.Round(cmd.Resistance.StartPosition * 9f), 0, 9);
            int strength = Math.Clamp((int)MathF.Round(cmd.Resistance.EndStrength * 8f), 1, 8);
            return $"{ctrlIdx},{triggerSide},13,{startZone},{strength}";
        }

        return $"{ctrlIdx},{triggerSide},0";
    }

    private void SendRawJson(string json)
    {
        if (_udp is null || _endpoint is null)
            return;

        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            _udp.Send(bytes, bytes.Length, _endpoint);
        }
        catch
        {
        }
    }

    private void DrainResponses()
    {
        if (_udp is null)
            return;

        try
        {
            while (_udp.Available > 0)
            {
                IPEndPoint remote = new(IPAddress.Any, 0);
                byte[] data = _udp.Receive(ref remote);
                if (data.Length > 0)
                    ParseServerResponse(data);
            }
        }
        catch
        {
        }
    }

    private void ParseServerResponse(byte[] data)
    {
        _lastResponseTimestamp = Stopwatch.GetTimestamp();
        try
        {
            string text = Encoding.UTF8.GetString(data).Trim('\0', ' ', '\r', '\n', '\t');
            if (string.IsNullOrEmpty(text))
                return;

            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.Equals("isControllerConnected", StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    _remoteConnected = prop.Value.GetBoolean();
                }
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        ReleaseAll();
        CloseBodyOnlyHid();
        _udp?.Dispose();
        _udp = null;
        _endpoint = null;
    }
}
