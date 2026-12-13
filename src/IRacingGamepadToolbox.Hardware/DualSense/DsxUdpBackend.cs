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
/// Clean-room DSX v2/v3 Legacy UDP JSON companion backend (default 127.0.0.1:6969).
/// Routes L2/R2 adaptive triggers over UDP while sending body rumble via XInput (DSX virtual Xbox 360),
/// with active idle heartbeat polling and null-byte-safe ServerResponse decoding.
/// </summary>
public sealed class DsxUdpBackend : IHapticBackend
{
    private const int SioUdpConnReset = -1744830452; // 0x9800000C

    private readonly string _host;
    private readonly int _port;
    private readonly int _controllerIndex;
    private UdpClient? _udp;
    private IPEndPoint? _endpoint;

    private string _lastPayload = string.Empty;
    private long _lastSendTimestamp;
    private long _lastHeartbeatTimestamp;
    private long _lastResponseTimestamp;
    private int? _batteryPercent;
    private bool _remoteConnected;

    public string BackendId => "dsx-udp";
    public bool IsConnected => _udp is not null;
    public bool HasServerResponse => _lastResponseTimestamp > 0 && ((Stopwatch.GetTimestamp() - _lastResponseTimestamp) / (double)Stopwatch.Frequency) < 8.0;

    public string DisplayName => HasServerResponse
        ? $"DSX v3 UDP ({_host}:{_port}) [已响应{(_remoteConnected ? " · 手柄在线" : "")}{(_batteryPercent.HasValue ? $" · {_batteryPercent}%" : "")}]"
        : $"DSX v3 UDP ({_host}:{_port}) [等待 DSX UDP 监听]";

    public HapticCapabilities Capabilities => new()
    {
        Family = ControllerFamily.DualSense,
        Transport = ControllerTransport.DsxUdp,
        HasBodyMotors = true,
        HasTriggerRumble = true,
        HasAdaptiveResistance = true,
        SupportsBackgroundTriggerHaptics = true,
        BatteryPercent = _batteryPercent,
        CapabilityNote = HasServerResponse
            ? $"DSX v3 UDP ({_host}:{_port}) 已连通 ✅（扳机走 UDP JSON，机身走虚拟 XInput）。"
            : $"⚠️ 暂未收到 DSX v3 ({_host}:{_port}) 的 UDP 回复：请确认 DSX v3 设置里「传入 UDP (Incoming)」开关已开启且端口为 {_port}。"
    };

    public DsxUdpBackend(string host = "127.0.0.1", int port = HardwareModuleInfo.DefaultDsxUdpPort, int controllerIndex = 0)
    {
        _host = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host;
        _port = port is > 0 and <= 65535 ? port : HardwareModuleInfo.DefaultDsxUdpPort;
        _controllerIndex = Math.Max(0, controllerIndex);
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

            // Send lightweight empty instruction probe strictly to configured port and wait briefly (~200ms) for DSX ServerResponse
            SendRawJson("{\"instructions\":[]}");
            _lastPayload = string.Empty;
            _lastSendTimestamp = Stopwatch.GetTimestamp();
            _lastHeartbeatTimestamp = _lastSendTimestamp;

            for (int i = 0; i < 12; i++)
            {
                Thread.Sleep(18);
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

    /// <summary>
    /// Called periodically even while idle (not driving) so DSX replies are always drained
    /// and a gentle 2-second heartbeat keeps the live connection indicator green.
    /// </summary>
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

        // Body rumble via XInput across all connected slots (ensures DSX on Slot #1/#2 is NEVER missed when another controller sits on Slot #0!)
        XInputNative.SetVibrationAllConnected(frame.BodyLowMotor, frame.BodyHighMotor);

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
        XInputNative.SetVibrationAllConnected(0f, 0f);

        if (_udp is not null && _endpoint is not null)
        {
            string json = EncodeFrameJson(HapticFrame.Zero, _controllerIndex);
            SendRawJson(json);
            _lastPayload = json;
            _lastHeartbeatTimestamp = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>
    /// Pure static encoder for DSX v2/v3 Legacy UDP TriggerUpdate JSON (unit-testable).
    /// Trigger side: 1 = Left, 2 = Right. Modes: 0 = Normal, 13 = Resistance, 17 = AutomaticGun (<= 40 Hz).
    /// </summary>
    public static string EncodeFrameJson(in HapticFrame frame, int controllerIndex = 0)
    {
        string leftParam = BuildTriggerParameters(controllerIndex, triggerSide: 1, frame.LeftTrigger);
        string rightParam = BuildTriggerParameters(controllerIndex, triggerSide: 2, frame.RightTrigger);
        return $"{{\"instructions\":[{{\"type\":1,\"parameters\":[{leftParam}]}},{{\"type\":1,\"parameters\":[{rightParam}]}}]}}";
    }

    private static string BuildTriggerParameters(int ctrlIdx, int triggerSide, TriggerCommand cmd)
    {
        if (cmd.Vibration.Amplitude > 0.02f)
        {
            int startZone = Math.Clamp((int)MathF.Round(cmd.Vibration.StartPosition * 9f), 0, 9);
            int strength = Math.Clamp((int)MathF.Round(cmd.Vibration.Amplitude * 8f), 2, 8);
            int freqHz = Math.Clamp((int)MathF.Round(cmd.Vibration.FrequencyHz), 1, 40);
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
        // Any reply from DSX proves the UDP listener is alive even if fields differ across DSX v2/v3 builds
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
                else if (prop.Name.Equals("BatteryLevel", StringComparison.OrdinalIgnoreCase) &&
                         prop.Value.TryGetInt32(out int pct))
                {
                    _batteryPercent = Math.Clamp(pct, 0, 100);
                }
            }
        }
        catch
        {
            // Keep _lastResponseTimestamp updated even if reply isn't strict JSON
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
