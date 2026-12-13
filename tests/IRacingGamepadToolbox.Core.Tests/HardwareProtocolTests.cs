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

        // Independent XboxOneTriggerShaper pre-shaped impulse levels must take precedence over DS5 TriggerCommand
        var shapedFrame = new HapticFrame(0.2f, 0.3f, TriggerCommand.Released, TriggerCommand.Released, LeftTriggerImpulse: 0.65f, RightTriggerImpulse: 0.42f);
        var (lt, rt) = XboxOneProtocol.ResolveTriggerImpulseLevels(in shapedFrame, timeSeconds: 0.05);
        Assert.Equal(0.65f, lt, 1e-3f);
        Assert.Equal(0.42f, rt, 1e-3f);
    }

    [Fact]
    public void XboxOneTriggerShaper_MapsPedalLoadAndPulsesIndependentlyFromDs5Damping()
    {
        var shaper = new IRacingGamepadToolbox.Core.Effects.XboxOneTriggerShaper();
        var cfg = new TriggerHapticsConfig
        {
            MasterEnabled = true,
            MasterGain = 1.0f,
            PureVibrationMode = false,
            XboxOne = new XboxOneTriggerConfig
            {
                LeftTriggerGain = 1.15f,
                RightTriggerGain = 1.15f,
                MotorStartupFloor = 0.20f,
                ResponseGamma = 0.85f,
                PulseContrast = 0.75f,
                EnableBrakeLoadRumble = true,
                BrakeLoadGain = 0.50f,
                EnableThrottleGripLimitRumble = true,
                ThrottleGripLimitGain = 0.45f
            }
        };

        // 1. Heavy braking without ABS MUST give progressive LT pedal-load rumble EVEN when DS5 PureVibrationMode=true!
        var pureDs5Cfg = cfg with { PureVibrationMode = true };
        var brakingDyn = new DynamicsState
        {
            IsActive = true,
            SpeedKph = 180f,
            Brake = 0.85f,
            BrakePitchLoad = 0.78f,
            Throttle = 0f,
            GripUtilization = 0.80f
        };
        var (ltLoad, rtLoad) = shaper.Evaluate(in brakingDyn, default, default, pureDs5Cfg, 1f / 60f);
        Assert.True(ltLoad >= 0.35f && ltLoad <= 0.95f, $"Expected progressive LT brake-load rumble even with DS5 PureVibrationMode=true, got {ltLoad:F3}");
        Assert.Equal(0f, rtLoad, 1e-3f);

        // 2. Explicitly disabling Xbox EnableBrakeLoadRumble silences LT base load, while ABS pulse slams 100% <-> 0%
        var noBrakeLoadCfg = pureDs5Cfg with { XboxOne = cfg.XboxOne with { EnableBrakeLoadRumble = false } };
        shaper.Reset();
        var (ltOffNoAbs, _) = shaper.Evaluate(in brakingDyn, default, default, noBrakeLoadCfg, 1f / 60f);
        Assert.Equal(0f, ltOffNoAbs, 1e-3f);

        // Verify TRUE hard-gated ABS jackhammer pulse EVEN WHEN EnableBrakeLoadRumble=true!
        var absDyn = brakingDyn with { AbsPulse = 0.85f, AbsActiveFlag = true };
        var absCfg = pureDs5Cfg with { XboxOne = cfg.XboxOne with { PulseContrast = 0.85f, EnableBrakeLoadRumble = true } };
        shaper.Reset();
        float absMax = 0f, absMin = 1f;
        for (int i = 0; i < 16; i++)
        {
            var (ltTick, _) = shaper.Evaluate(in absDyn, default, default, absCfg, 1f / 60f);
            absMax = Math.Max(absMax, ltTick);
            absMin = Math.Min(absMin, ltTick);
        }
        Assert.True(absMax >= 0.95f, $"Expected ABS ON-phase to slam near 100%, got {absMax:F3}");
        Assert.True(absMin <= 0.05f, $"Expected ABS OFF-valley to drop cleanly to 0% (no flat hum!), got {absMin:F3}");

        // 3. Cornering near grip limit while on throttle gives progressive RT grip-limit warning even with PureVibrationMode=true
        shaper.Reset();
        var cornerThrottleDyn = new DynamicsState
        {
            IsActive = true,
            SpeedKph = 135f,
            Brake = 0f,
            Throttle = 0.80f,
            GripUtilization = 0.92f,
            TireTension = 0.75f
        };
        var (ltCorner, rtCorner) = shaper.Evaluate(in cornerThrottleDyn, default, default, pureDs5Cfg, 1f / 60f);
        Assert.Equal(0f, ltCorner, 1e-3f);
        Assert.True(rtCorner >= 0.30f && rtCorner <= 0.85f, $"Expected progressive RT throttle grip-limit warning, got {rtCorner:F3}");

        // 4. Gear shift kick punches RT cleanly at full rail without chopping
        shaper.Reset();
        var shiftDyn = new DynamicsState
        {
            IsActive = true,
            SpeedKph = 140f,
            Gear = 4,
            Throttle = 1.0f,
            ShiftKick = 1.0f
        };
        var (_, rtShift) = shaper.Evaluate(in shiftDyn, default, default, pureDs5Cfg, 1f / 60f);
        Assert.True(rtShift >= 0.95f, $"Expected full-rail unchopped gear-shift punch on RT, got {rtShift:F3}");

        // 5. Built-in 「前顶摇杆转向」 preset preserves exact 7-point left-stick curve
        var fwd = IRacingGamepadToolbox.Core.Profiles.BuiltInProfiles.CreateAll()
            .FirstOrDefault(p => p.Id == "forward-rim-steer");
        Assert.NotNull(fwd);
        Assert.Equal("前顶摇杆转向", fwd!.Name);
        Assert.Equal(7, fwd.Input.LeftStick.Curve.ControlPoints.Count);
        Assert.Equal(0.544, fwd.Input.LeftStick.Curve.ControlPoints[3].X, 1e-3);
        Assert.Equal(0.154, fwd.Input.LeftStick.Curve.ControlPoints[3].Y, 1e-3);
    }

    [Fact]
    public void AppProfile_AutoSwitchesTriggerParametersBetweenDs5AndXboxIndependently()
    {
        var profile = IRacingGamepadToolbox.Core.Profiles.BuiltInProfiles.CreateGt3Abs();
        var ds5Before = profile.GetEffectiveTriggers(ControllerFamily.DualSense);
        var xboxBefore = profile.GetEffectiveTriggers(ControllerFamily.XboxOne);

        Assert.True(xboxBefore.MasterGain >= 1.30f, "Xbox default triggers should auto-calibrate stronger gain.");
        Assert.True(xboxBefore.PureVibrationMode, "Xbox triggers should automatically disable DS5 mechanical damping.");
        Assert.False(ds5Before.PureVibrationMode, "DS5 triggers should preserve progressive damping.");

        // Editing Xbox parameters must not overwrite DS5 parameters, and vice versa
        var editedXbox = xboxBefore with { MasterGain = 1.85f };
        var updated = profile.WithTriggersForFamily(ControllerFamily.XboxOne, editedXbox);

        Assert.Equal(1.85f, updated.GetEffectiveTriggers(ControllerFamily.XboxOne).MasterGain, 1e-3f);
        Assert.Equal(ds5Before.MasterGain, updated.GetEffectiveTriggers(ControllerFamily.DualSense).MasterGain, 1e-3f);

        var editedDs5 = ds5Before with { MasterGain = 0.72f };
        updated = updated.WithTriggersForFamily(ControllerFamily.DualSense, editedDs5);

        Assert.Equal(0.72f, updated.GetEffectiveTriggers(ControllerFamily.DualSense).MasterGain, 1e-3f);
        Assert.Equal(1.85f, updated.GetEffectiveTriggers(ControllerFamily.XboxOne).MasterGain, 1e-3f);
    }

    [Fact]
    public void HidHideManager_ConvertsSetupDiPathsToCanonicalPnpInstanceIds()
    {
        string hidPath = @"\\?\hid#vid_045e&pid_02ff&ig_00#7&26505ad0&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        string gipPath = @"\\?\usb#vid_37d7&pid_2815#0000516b2ce5d579#{020bc73c-0dca-4ee3-96d5-ab006ada5938}";

        Assert.Equal(@"HID\VID_045E&PID_02FF&IG_00\7&26505AD0&0&0000",
            IRacingGamepadToolbox.Hardware.Remapping.HidHideManager.DevicePathToInstanceId(hidPath));
        Assert.Equal(@"USB\VID_37D7&PID_2815\0000516B2CE5D579",
            IRacingGamepadToolbox.Hardware.Remapping.HidHideManager.DevicePathToInstanceId(gipPath));
    }
}
