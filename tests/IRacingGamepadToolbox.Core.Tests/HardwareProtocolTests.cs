using System.Buffers.Binary;
using System.Diagnostics;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Core.Profiles;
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
    public void DualSenseProtocol_ParsesBluetoothMinimal0x01Report_ButtonsAndTriggersCorrectly()
    {
        byte[] report = new byte[10];
        report[0] = 0x01; // BT minimal input report (before Feature 0x05 handshake)
        report[1] = 0;    // LX = -1
        report[2] = 255;  // LY = -1 (inverted Y)
        report[3] = 128;  // RX ~= 0
        report[4] = 128;  // RY ~= 0
        report[5] = 0x48; // Circle (B) + hat=8 (neutral)
        report[6] = 0x21; // Options (Start) + L1 (LeftShoulder)
        report[7] = 0x01; // PS Guide button
        report[8] = 255;  // L2 = 1.0 (at byte 8 in BT 0x01!)
        report[9] = 128;  // R2 ~= 0.5 (at byte 9 in BT 0x01!)

        Assert.True(DualSenseProtocol.TryParseInputReport(report, isBluetooth: true, Stopwatch.GetTimestamp(), out var st, out _));
        Assert.Equal(-1.0f, st.LeftStickX, 1e-2f);
        Assert.Equal(-1.0f, st.LeftStickY, 1e-2f);
        Assert.Equal(1.0f, st.LeftTrigger, 1e-2f);
        Assert.True(st.RightTrigger is > 0.45f and < 0.55f);
        Assert.True(st.Buttons.HasFlag(GamepadButtons.B));
        Assert.True(st.Buttons.HasFlag(GamepadButtons.LeftShoulder));
        Assert.True(st.Buttons.HasFlag(GamepadButtons.Start));
        Assert.True(st.Buttons.HasFlag(GamepadButtons.Guide));
    }

    [Fact]
    public void DualSenseProtocol_VoiceCoilNoiseGateSilencesMicroBuzz_AndPreservesLeftRightSeparation()
    {
        // Micro 3% cruise residual must encode to exact zero on DS5 voice coils
        var micro = new HapticFrame(0.03f, 0.035f, TriggerCommand.Released, TriggerCommand.Released);
        byte[] usb = new byte[DualSenseProtocol.UsbOutputReportLength];
        DualSenseProtocol.BuildUsbOutputReport(usb, in micro, updateRightTrigger: false, updateLeftTrigger: false);
        Assert.Equal((byte)0, usb[3]); // motor_right (p[2])
        Assert.Equal((byte)0, usb[4]); // motor_left (p[3])

        // Left slip (Left=0.80, Right=0.08): usb[4] (left) >> usb[3] (right)
        var leftSlip = new HapticFrame(0.80f, 0.08f, TriggerCommand.Released, TriggerCommand.Released);
        DualSenseProtocol.BuildUsbOutputReport(usb, in leftSlip, updateRightTrigger: false, updateLeftTrigger: false);
        Assert.True(usb[4] > 160 && usb[4] > usb[3] * 10, $"Expected DS5 left>>right, got L={usb[4]}, R={usb[3]}");

        // Right slip (Left=0.08, Right=0.80): usb[3] (right) >> usb[4] (left)
        var rightSlip = new HapticFrame(0.08f, 0.80f, TriggerCommand.Released, TriggerCommand.Released);
        DualSenseProtocol.BuildUsbOutputReport(usb, in rightSlip, updateRightTrigger: false, updateLeftTrigger: false);
        Assert.True(usb[3] > 160 && usb[3] > usb[4] * 10, $"Expected DS5 right>>left, got L={usb[4]}, R={usb[3]}");
    }

    [Fact]
    public void ProfileStore_MigratesLegacyDsxAndXboxSubRoutesWithoutLosingUserCurveOrOffsets()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"toolbox_v04_mig_{Guid.NewGuid():N}.json");
        try
        {
            // Simulate legacy v0.3 config with DsxUdp route, custom curve ceiling & offsets, and EngineRpm enabled
            string legacyJson = """
            {
              "schemaVersion": 11,
              "settings": {
                "triggerRoute": "DsxUdp",
                "dsxHost": "127.0.0.1",
                "dsxPort": 6969,
                "dsxControllerIndex": 0,
                "activeProfileId": "lmu-style"
              },
              "profiles": [
                {
                  "id": "lmu-style",
                  "name": "LMU",
                  "input": {
                    "enableVirtualRemapper": true,
                    "leftStick": {
                      "centerOffsetX": 0.012,
                      "centerOffsetY": -0.008,
                      "maxOutputX": 0.62,
                      "deadzoneMode": "Axial"
                    }
                  },
                  "body": {
                    "engineRpm": { "enabled": true, "gain": 0.2 }
                  }
                }
              ]
            }
            """;
            File.WriteAllText(tempPath, legacyJson);

            var store = new ProfileStore(tempPath);
            store.LoadOrCreate();

            Assert.Equal(PreferredTriggerRoute.DsxUdp, store.Settings.TriggerRoute);
            var lmu = store.GetActiveProfile();
            Assert.Equal("lmu-style", lmu.Id);
            Assert.Equal(0.62f, lmu.Input.LeftStick.MaxOutputX, 1e-3f);
            Assert.Equal(0.012f, lmu.Input.LeftStick.CenterOffsetX, 1e-4f);
            Assert.Equal(-0.008f, lmu.Input.LeftStick.CenterOffsetY, 1e-4f);
            Assert.False(lmu.Body.EngineRpm.Enabled, "v0.4 migration should disable constant EngineRpm cruise buzz by default.");

            // Legacy XboxOneBluetoothHid / XboxOneGameInput also migrate cleanly to XboxOneNative
            string legacyXboxJson = legacyJson.Replace("\"DsxUdp\"", "\"XboxOneBluetoothHid\"", StringComparison.Ordinal);
            File.WriteAllText(tempPath, legacyXboxJson);
            var store2 = new ProfileStore(tempPath);
            store2.LoadOrCreate();
            Assert.Equal(PreferredTriggerRoute.XboxOneNative, store2.Settings.TriggerRoute);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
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

        // 5. Built-in 「前顶摇杆设置」 preset preserves exact 7-point left-stick curve
        var fwd = IRacingGamepadToolbox.Core.Profiles.BuiltInProfiles.CreateAll()
            .FirstOrDefault(p => p.Id == "forward-rim-steer");
        Assert.NotNull(fwd);
        Assert.Equal("前顶摇杆设置", fwd!.Name);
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

        string ds5Usb = @"\\?\hid#vid_054c&pid_0ce6&mi_03#8&2a1b3c4d&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        string ds5Bt = @"\\?\hid#{00001124-0000-1000-8000-00805f9b34fb}_vid&0002054c_pid&0ce6#8&11223344&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        Assert.Equal(@"HID\VID_054C&PID_0CE6&MI_03\8&2A1B3C4D&0&0000",
            IRacingGamepadToolbox.Hardware.Remapping.HidHideManager.DevicePathToInstanceId(ds5Usb));
        Assert.Equal(@"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&0CE6\8&11223344&0&0000",
            IRacingGamepadToolbox.Hardware.Remapping.HidHideManager.DevicePathToInstanceId(ds5Bt));

        // Parent container filter: hide DS5 USB MI_03 and BT HID parents, NEVER hide audio MI_00 or virtual X360 028E!
        Assert.True(IRacingGamepadToolbox.Hardware.Remapping.HidHideManager.IsSafeControllerParentContainerId(@"USB\VID_054C&PID_0CE6&MI_03\6&23EF1F9A&0&0003"));
        Assert.True(IRacingGamepadToolbox.Hardware.Remapping.HidHideManager.IsSafeControllerParentContainerId(@"BTHENUM\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&0CE6\7&ABC256E&0&48188D95FB26_C00000000"));
        Assert.False(IRacingGamepadToolbox.Hardware.Remapping.HidHideManager.IsSafeControllerParentContainerId(@"USB\VID_054C&PID_0CE6&MI_00\6&23EF1F9A&0&0000"));
        Assert.False(IRacingGamepadToolbox.Hardware.Remapping.HidHideManager.IsSafeControllerParentContainerId(@"USB\VID_045E&PID_028E&IG_00\2&30366DED&0&00"));
        Assert.False(IRacingGamepadToolbox.Hardware.Remapping.HidHideManager.IsSafeControllerParentContainerId(@"USB\VID_054C&PID_0CE6\5&230B0289&0&1"));
    }

    [Fact]
    public void ProfileStore_CreatesAndDeletesCustomPreset_WhileProtectingBuiltIns()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"toolbox_preset_crud_{Guid.NewGuid():N}.json");
        try
        {
            var store = new ProfileStore(tempPath);
            store.LoadOrCreate();
            int initialCount = store.Profiles.Count;

            // ONLY Default Preset ("iracing-native") is protected from deletion; other presets CAN be deleted
            Assert.False(store.DeleteProfile("iracing-native"));
            Assert.Equal(initialCount, store.Profiles.Count);

            // Deleting another built-in preset (e.g. "lmu-style") succeeds and persists across reload without resurrecting
            Assert.True(store.DeleteProfile("lmu-style"));
            Assert.Equal(initialCount - 1, store.Profiles.Count);

            // Create and persist custom preset
            var custom = BuiltInProfiles.CreateIRacingNative() with
            {
                Id = "custom-test-01",
                Name = "我的 GT3 赛道预设"
            };
            store.UpsertProfile(custom);
            store.UpdateSettings(store.Settings with { ActiveProfileId = custom.Id });
            Assert.Equal(initialCount, store.Profiles.Count);

            // Reload from disk and verify deleted built-in stays deleted & custom preset persists
            var reloaded = new ProfileStore(tempPath);
            reloaded.LoadOrCreate();
            Assert.False(reloaded.Profiles.Any(p => p.Id == "lmu-style"));
            Assert.Equal("custom-test-01", reloaded.GetActiveProfile().Id);

            // Delete custom preset -> succeeds and falls back safely to Default Preset
            Assert.True(reloaded.DeleteProfile("custom-test-01"));
            Assert.Equal(initialCount - 1, reloaded.Profiles.Count);
            Assert.True(!string.Equals("custom-test-01", reloaded.GetActiveProfile().Id, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void XInputFallbackBackend_ExcludesVirtualX360Slot_AndTargetsAllPhysicalSlots()
    {
        // Virtual X360 on slot #0 + physical Xbox controller on slot #1 -> MUST skip #0 and target ONLY #1!
        uint maskWithVirtualAndPhysical = 0b0011u;
        uint selected = IRacingGamepadToolbox.Hardware.Native.XInputFallbackBackend.SelectPhysicalSlotsMask(
            maskWithVirtualAndPhysical, excludedSlot: 0);
        Assert.Equal(0b0010u, selected);
        Assert.Equal("槽位 #1", IRacingGamepadToolbox.Hardware.Native.XInputFallbackBackend.FormatSlotsLabel(selected));

        // Only virtual X360 on slot #0 connected (no physical XInput controller) -> MUST return 0 (not connected)!
        uint onlyVirtual = IRacingGamepadToolbox.Hardware.Native.XInputFallbackBackend.SelectPhysicalSlotsMask(
            0b0001u, excludedSlot: 0);
        Assert.Equal(0u, onlyVirtual);
        Assert.Equal("未连接", IRacingGamepadToolbox.Hardware.Native.XInputFallbackBackend.FormatSlotsLabel(onlyVirtual));

        // Remapper off (excludedSlot = -1) with dongle on #0 + physical controller on #1 -> drives BOTH physical slots!
        uint bothPhysical = IRacingGamepadToolbox.Hardware.Native.XInputFallbackBackend.SelectPhysicalSlotsMask(
            0b0011u, excludedSlot: -1);
        Assert.Equal(0b0011u, bothPhysical);
        Assert.Equal("槽位 #0, #1", IRacingGamepadToolbox.Hardware.Native.XInputFallbackBackend.FormatSlotsLabel(bothPhysical));
    }

    [Fact]
    public void ProfileStore_PersistsLanguagePreferenceAcrossReload()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"toolbox_lang_{Guid.NewGuid():N}.json");
        try
        {
            var store = new ProfileStore(tempPath);
            store.LoadOrCreate();
            Assert.Equal("zh-CN", store.Settings.Language);

            store.UpdateSettings(store.Settings with { Language = "en-US" });

            var reloaded = new ProfileStore(tempPath);
            reloaded.LoadOrCreate();
            Assert.Equal("en-US", reloaded.Settings.Language);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void DsxUdpBackend_EncodesTriggerVibrationResistanceAndReleaseJson()
    {
        var vibFrame = new HapticFrame(
            BodyLowMotor: 0.7f,
            BodyHighMotor: 0.3f,
            LeftTrigger: new TriggerCommand(
                new TriggerResistanceCommand(TriggerResistanceMode.Progressive, 0.1f, 0.4f, 0.8f),
                new TriggerVibrationCommand(0.85f, 18f, 0.0f, 0.55f)),
            RightTrigger: new TriggerCommand(
                new TriggerResistanceCommand(TriggerResistanceMode.Progressive, 0.12f, 0.2f, 0.6f),
                default));

        string json = DsxUdpBackend.EncodeFrameJson(in vibFrame, controllerIndex: 0);
        // Left trigger takes vibration mode (17), Right trigger takes resistance mode (13)
        Assert.True(json.Contains("[0,1,17,0,7,18]", StringComparison.Ordinal), $"Unexpected L2 DSX payload: {json}");
        Assert.True(json.Contains("[0,2,13,1,5]", StringComparison.Ordinal), $"Unexpected R2 DSX payload: {json}");

        string zeroJson = DsxUdpBackend.EncodeFrameJson(HapticFrame.Zero, controllerIndex: 0);
        Assert.True(zeroJson.Contains("[0,1,0]", StringComparison.Ordinal) && zeroJson.Contains("[0,2,0]", StringComparison.Ordinal),
            $"Expected Normal(0) release on both triggers, got: {zeroJson}");
    }
}
