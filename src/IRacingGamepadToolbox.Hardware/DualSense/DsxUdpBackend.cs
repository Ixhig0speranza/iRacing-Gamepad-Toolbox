using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Native;

namespace IRacingGamepadToolbox.Hardware.DualSense;

/// <summary>
/// Clean-room DSX v3 UDP JSON wireless companion backend (127.0.0.1:6969).
/// Keeps DualSense wired HID completely untouched while enabling wireless DS5 haptics via DSX:
///   - L2/R2 adaptive trigger damping and 4-40 Hz variable vibration over DSX UDP JSON
///   - Left/right grip rumble via XInput (strictly excluding our own ViGEmBus virtual slot) with DS5 4% voice-coil gate.
/// </summary>
public sealed class DsxUdpBackend : IHapticBackend
{
    private const int SioUdpConnReset = -1744830452; // 0x9800000C

    private readonly string _host;
    private readonly int _port;
    private readonly int _controllerIndex;
    private readonly Func<int>? _excludedSlotProvider;
    private UdpClient? _udp;
    private IPEndPoint? _endpoint;

    private string _lastPayload = string.Empty;
    private long _lastSendTimestamp;
    private long _lastHeartbeatTimestamp;
    private long _lastResponseTimestamp;
    private bool _remoteConnected;

    public string BackendId => "dsx-udp";
    public bool IsConnected => _udp is not null;
    public bool HasServerResponse => _lastResponseTimestamp > 0 && ((Stopwatch.GetTimestamp() - _lastResponseTimestamp) / (double)Stopwatch.Frequency) < 8.0;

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
        Func<int>? excludedSlotProvider = null)
    {
        _host = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host;
        _port = port is > 0 and <= 65535 ? port : HardwareModuleInfo.DefaultDsxUdpPort;
        _controllerIndex = Math.Max(0, controllerIndex);
        _excludedSlotProvider = excludedSlotProvider;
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

        // Forward left/right body rumble via XInput to DSX's emulated Xbox 360 slot (strictly skipping our own ViGEm slot)
        // with the exact same 4% DS5 voice-coil noise gate so flat-cruise silence matches DS5 Wired.
        int excluded = _excludedSlotProvider?.Invoke() ?? -1;
        float low = ShapeDs5VoiceCoil(frame.BodyLowMotor);
        float high = ShapeDs5VoiceCoil(frame.BodyHighMotor);
        XInputNative.SetVibrationAllConnected(low, high, excluded);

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
        _udp?.Dispose();
        _udp = null;
        _endpoint = null;
    }
}
