using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.DualSense;
using IRacingGamepadToolbox.Hardware.XboxOne;

namespace IRacingGamepadToolbox.Core.Tests;

public sealed class HardwareProtocolTests
{
    [Fact]
    public void DualSenseProtocol_UsbAndBluetoothReports_EncodeTriggersAndCrc32Properly()
    {
        var frame = new HapticFrame(
            BodyLowMotor: 0.50f,
            BodyHighMotor: 0.80f,
            LeftTrigger: new TriggerCommand(
                new TriggerResistanceCommand(TriggerResistanceMode.Progressive, 0.1f, 0.4f, 0.9f),
                new TriggerVibrationCommand(0.75f, 24f, 0.1f, 0.55f)),
            RightTrigger: new TriggerCommand(
                new TriggerResistanceCommand(TriggerResistanceMode.Progressive, 0.2f, 0.3f, 0.7f),
                default));

        byte[] usb = new byte[DualSenseProtocol.UsbOutputReportLength];
        DualSenseProtocol.BuildUsbOutputReport(usb, in frame, updateRightTrigger: true, updateLeftTrigger: true);
        Assert.Equal((byte)0x02, usb[0]);
        Assert.Equal((byte)0x0F, usb[1]); // 0x03 rumble + 0x04 R2 + 0x08 L2
        Assert.Equal((byte)0x21, usb[11]); // R2 resistance
        Assert.Equal((byte)0x26, usb[22]); // L2 vibration
        Assert.Equal((byte)24, usb[22 + 9]); // 24 Hz

        // Bluetooth 0x31 with 0xA2-seeded CRC32
        byte[] bt = new byte[DualSenseProtocol.BtOutputReportLength];
        DualSenseProtocol.BuildBluetoothOutputReport(bt, in frame, updateRightTrigger: false, updateLeftTrigger: true);
        Assert.Equal((byte)0x31, bt[0]);
        Assert.Equal((byte)0x02, bt[1]);
        Assert.Equal((byte)0x0B, bt[2]); // 0x03 + 0x08 L2 only (R2 dirty bit omitted!)
        uint expectedCrc = DualSenseProtocol.ComputeBluetoothOutputCrc32(bt.AsSpan(0, 74));
        uint actualCrc = BinaryPrimitives.ReadUInt32LittleEndian(bt.AsSpan(74, 4));
        Assert.Equal(expectedCrc, actualCrc);
    }

    [Fact]
    public void DualSenseProtocol_ParsesUsbInputReport_SticksTriggersButtonsAndBattery()
    {
        byte[] report = new byte[64];
        report[0] = 0x01; // USB Input
        report[1] = 255;  // LX = +1
        report[2] = 0;    // LY = +1 (inverted Y)
        report[5] = 255;  // L2 = 1.0
        report[6] = 128;  // R2 ~= 0.5
        report[8] = 0x20; // Cross (A) + DPadUp (hat=0)
        report[53] = 0x07; // Battery level 7 -> 75%

        Assert.True(DualSenseProtocol.TryParseInputReport(report, isBluetooth: false, Stopwatch.GetTimestamp(), out var st, out int? bat));
        Assert.Equal(1.0f, st.LeftStickX, 1e-2f);
        Assert.Equal(1.0f, st.LeftStickY, 1e-2f);
        Assert.Equal(1.0f, st.LeftTrigger, 1e-2f);
        Assert.True(st.Buttons.HasFlag(GamepadButtons.A));
        Assert.True(st.Buttons.HasFlag(GamepadButtons.DPadUp));
        Assert.Equal(75, bat ?? -1);
    }

    [Fact]
    public void DsxUdpBackend_EncodeFrameJson_ClampsFrequencyTo40HzAndEncodesModes()
    {
        var frame = new HapticFrame(
            0f, 0f,
            LeftTrigger: new TriggerCommand(default, new TriggerVibrationCommand(0.8f, 95f, 0.1f)),
            RightTrigger: new TriggerCommand(new TriggerResistanceCommand(TriggerResistanceMode.Progressive, 0.2f, 0.3f, 0.75f), default));

        string json = DsxUdpBackend.EncodeFrameJson(in frame, controllerIndex: 0);
        Assert.True(json.Contains("[0,1,17,1,6,40]", StringComparison.Ordinal), $"Unexpected L2 DSX payload: {json}");
        Assert.True(json.Contains("[0,2,13,2,6]", StringComparison.Ordinal), $"Unexpected R2 DSX payload: {json}");
    }

    [Fact]
    public void DsxUdpBackend_LoopbackServerWithTrailingNullByte_ConnectsAndReadsBattery()
    {
        using var mockServer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)mockServer.Client.LocalEndPoint!).Port;
        string? receivedPayload = null;

        var serverTask = Task.Run(() =>
        {
            var remote = new IPEndPoint(IPAddress.Any, 0);
            mockServer.Client.ReceiveTimeout = 2000;
            byte[] req = mockServer.Receive(ref remote);
            receivedPayload = Encoding.UTF8.GetString(req);
            byte[] reply = Encoding.UTF8.GetBytes("{\"Status\":\"OK\",\"isControllerConnected\":true,\"BatteryLevel\":70}\0\0");
            mockServer.Send(reply, reply.Length, remote);
        });

        using var client = new DsxUdpBackend("127.0.0.1", port, 0);
        Assert.True(client.TryConnect());
        serverTask.Wait(2000);

        Assert.NotNull(receivedPayload);
        Assert.True(receivedPayload!.Contains("\"instructions\"", StringComparison.Ordinal));
        Assert.True(client.HasServerResponse, "Expected HasServerResponse=true after receiving DSX loopback reply.");
        Assert.Equal(70, client.Capabilities.BatteryPercent ?? -1);
    }

    [Fact]
    public void XboxOneProtocol_Builds9ByteReport0x03AndModulatesLowFreqPulse()
    {
        byte[] buf = new byte[XboxOneProtocol.OutputReportLength];
        XboxOneProtocol.BuildHidRumbleReport(buf, leftGrip: 0.5f, rightGrip: 1.0f, leftTrigger: 0.8f, rightTrigger: 0.2f, durationTenMs: 30);

        Assert.Equal((byte)0x03, buf[0]);
        Assert.Equal((byte)0x0F, buf[1]);
        Assert.Equal((byte)80, buf[2]);  // LT
        Assert.Equal((byte)20, buf[3]);  // RT
        Assert.Equal((byte)50, buf[4]);  // Left grip
        Assert.Equal((byte)100, buf[5]); // Right grip
        Assert.Equal((byte)30, buf[6]);

        var lowFreqCmd = new TriggerVibrationCommand(0.9f, 10f, 0.1f, DutyCycle: 0.5f);
        float highPhase = XboxOneProtocol.EvaluateImpulseTriggerIntensity(lowFreqCmd, timeSeconds: 0.01);
        float lowPhase = XboxOneProtocol.EvaluateImpulseTriggerIntensity(lowFreqCmd, timeSeconds: 0.07);
        Assert.True(highPhase > lowPhase * 2f, "Low-frequency Xbox trigger command should pulse distinctly.");
    }
}
