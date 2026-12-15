using System.Text;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Dynamics;
using IRacingGamepadToolbox.Core.Effects;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware;
using IRacingGamepadToolbox.Hardware.DualSense;
using IRacingGamepadToolbox.Hardware.Native;
using IRacingGamepadToolbox.Hardware.Remapping;
using IRacingGamepadToolbox.Hardware.XboxOne;
using IRacingGamepadToolbox.Telemetry;

namespace IRacingGamepadToolbox.Probe;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;
            Console.Title = "iRacing 手柄工具箱 硬件与遥测诊断工具 v1.0";
        }
        catch
        {
            // Ignore when stdout/stdin is redirected
        }

        Console.CancelKeyPress += (_, _) => Console.WriteLine("\n[SafeExit] Releasing motors and triggers...");

        try
        {
            if (args.Length == 0)
                return RunInteractiveMenu();

            string cmd = args[0].ToLowerInvariant();
            return DispatchCommand(cmd);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"\n[错误] 运行异常: {ex.Message}");
            if (!Console.IsInputRedirected)
            {
                Console.WriteLine("按回车键退出...");
                Console.ReadLine();
            }
            return 1;
        }
    }

    private static int DispatchCommand(string cmd) => cmd switch
    {
        "--list" => RunList(),
        "--test-ds5-hid" => RunBackendSequence(new DualSenseHidBackend(), "DS5 原生 HID", unfocusedCountdown: false),
        "--test-xbox-unfocused" => RunXboxUnfocusedTest(),
        "--test-remapper" => RunRemapperTest(),
        "--test-sim" => RunOfflineSimSmoke(),
        "--diag-physics" => RunPhysicsDiagnostic(),
        "--dump-iracing" => RunLiveIRacingDump(),
        _ => PrintHelp()
    };

    private static int RunInteractiveMenu()
    {
        while (true)
        {
            Console.WriteLine();
            Console.WriteLine("============================================================");
            Console.WriteLine("       iRacing 手柄工具箱 硬件与 iRacing 实时诊断工具 v0.4       ");
            Console.WriteLine("============================================================");
            Console.WriteLine("  [1] 实时监视 iRacing 遥测与 360Hz 避震 (10秒，自动保存日志)");
            Console.WriteLine("  [2] 硬件与驱动环境体检 (DS5 / Xbox One / 通用Xinput / ViGEmBus / iRacing)");
            Console.WriteLine("  [3] DS5 原生 USB/蓝牙 HID 自检 (左右握把 + L2/R2 阻尼与振动)");
            Console.WriteLine("  [4] Xbox One 无焦点后台 4 马达实测");
            Console.WriteLine("  [5] 离线左右路肩空间定位采样");
            Console.WriteLine("  [6] 12 工况动力学与左右滑移隔离体检");
            Console.WriteLine("  [7] ViGEmBus 虚拟手柄自检");
            Console.WriteLine("  [0] 退出");
            Console.WriteLine("------------------------------------------------------------");
            Console.Write("请输入编号并按回车: ");

            string? choice = Console.ReadLine()?.Trim();
            if (choice is null or "0" or "q" or "Q" or "exit")
                return 0;

            Console.WriteLine();
            string? mapped = choice switch
            {
                "1" => "--dump-iracing",
                "2" => "--list",
                "3" => "--test-ds5-hid",
                "4" => "--test-xbox-unfocused",
                "5" => "--test-sim",
                "6" => "--diag-physics",
                "7" => "--test-remapper",
                _ => null
            };

            if (mapped is null)
            {
                Console.WriteLine("无效编号，请输入 0-7。");
                continue;
            }

            DispatchCommand(mapped);
            if (!Console.IsInputRedirected)
            {
                Console.WriteLine("\n执行完成，按回车返回主菜单...");
                Console.ReadLine();
            }
        }
    }

    private static int PrintHelp()
    {
        Console.WriteLine("iRacing 手柄工具箱 CLI Hardware & Unfocused Self-Test Probe v0.4");
        Console.WriteLine("直接双击运行可进入交互式中文菜单，或传入以下命令行参数:");
        Console.WriteLine("  IRacingGamepadToolbox.Probe --list                 列出所有检测到的 DS5 / Xbox One / 通用Xinput / ViGEmBus / HidHide 状态");
        Console.WriteLine("  IRacingGamepadToolbox.Probe --test-ds5-hid         原生 USB/BT HID 测试 DS5 阻尼 + 刹车/油门振动 + 左右握把");
        Console.WriteLine("  IRacingGamepadToolbox.Probe --test-xbox-unfocused  倒计时 5 秒让你切走窗口焦点，实测 Xbox One 后台 4 马达");
        Console.WriteLine("  IRacingGamepadToolbox.Probe --test-remapper        验证 ViGEmBus 虚拟 Xbox 360 挂载与 PCHIP 曲线扫频");
        Console.WriteLine("  IRacingGamepadToolbox.Probe --test-sim             运行离线左右路肩模拟并打印左右握把输出电平");
        Console.WriteLine("  IRacingGamepadToolbox.Probe --diag-physics         打印 12 种典型驾驶工况的各通道电平与左右握把隔离比");
        Console.WriteLine("  IRacingGamepadToolbox.Probe --dump-iracing         实时采样 10 秒 iRacing 共享内存与 360Hz 避震并写入 iracing_dump.txt");
        return 0;
    }

    private static int RunList()
    {
        Console.WriteLine("=== iRacing 手柄工具箱 硬件与驱动环境体检 ===");
        var ds5s = Win32Hid.EnumerateHidDevices(HardwareModuleInfo.SonyVendorId, [HardwareModuleInfo.DualSenseProductId, HardwareModuleInfo.DualSenseEdgeProductId]);
        Console.WriteLine($"[DualSense HID] 检测到 {ds5s.Count} 个接口:");
        foreach (var d in ds5s)
            Console.WriteLine($"  - PID=0x{d.ProductId:X4} | {(d.IsBluetooth ? "Bluetooth" : "USB")} | Usage=0x{d.UsagePage:X2}:0x{d.Usage:X2} | In={d.InputReportByteLength} Out={d.OutputReportByteLength} Feat={d.FeatureReportByteLength} | {d.ProductName}");

        var xboxHid = XboxOneHidBackend.EnumerateCompatibleDevices();
        Console.WriteLine($"[Xbox 原生 HID] 检测到 {xboxHid.Count} 个兼容 0x03 接口:");
        foreach (var d in xboxHid)
            Console.WriteLine($"  - VID=0x{d.VendorId:X4} PID=0x{d.ProductId:X4} | {(d.IsBluetooth ? "Bluetooth" : "USB/2.4G")} | OutLen={d.OutputReportByteLength} | {d.ProductName}");

        var xboxGi = GameInputBackend.ProbeConnectedDevices();
        Console.WriteLine($"[Xbox GameInput] 检测到 {xboxGi.Count} 个 Gamepad 设备:");
        foreach (var g in xboxGi)
            Console.WriteLine($"  - VID=0x{g.VendorId:X4} PID=0x{g.ProductId:X4} | Family={g.DeviceFamily} | RumbleMask=0x{g.SupportedRumbleMotors:X} ({(g.HasImpulseTriggers ? "4马达含LT/RT ✅" : "仅机身双马达")})");

        int xslot = XInputNative.FindFirstConnectedSlot();
        string batText = xslot >= 0 && XInputNative.TryGetBatteryPercent(xslot) is int bat ? bat.ToString(System.Globalization.CultureInfo.InvariantCulture) : "有线/未知";
        Console.WriteLine($"[XInput       ] {(xslot >= 0 ? $"槽位 #{xslot} 已连接 (电量={batText}%)" : "未连接")}");

        Console.WriteLine($"[ViGEmBus     ] {(ViGEmX360Sink.IsDriverInstalled() ? "驱动已安装 ✅" : "未安装 ❌")}");
        var hh = HidHideManager.QueryStatus();
        Console.WriteLine($"[HidHide      ] {hh.Summary}");

        using var ir = new IRacingSharedMemorySource();
        bool irOk = ir.TryReadFrame(out _);
        Console.WriteLine($"[iRacing SHM  ] {(irOk ? $"已连接 ({ir.CurrentSession.CarScreenName} @ {ir.CurrentSession.TrackDisplayName})" : "未运行 iRacing")}");
        return 0;
    }

    private static int RunXboxUnfocusedTest()
    {
        Console.WriteLine("=== Xbox One 独立路线四马达实测（前台验证 + 无焦点后台实测）===");
        IHapticBackend? backend = new XboxOneHidBackend();
        if (!backend.TryConnect())
        {
            backend.Dispose();
            Console.WriteLine("[Tier 1] 未检测到蓝牙 HID Report 0x03，正在连接 Tier 2 Microsoft GameInput (USB/2.4G GIP)...");
            backend = new GameInputBackend();
            if (!backend.TryConnect())
            {
                backend.Dispose();
                Console.WriteLine("[FAIL] 未检测到可用的 Xbox One 蓝牙 HID 或 GameInput 4 马达设备。");
                return 1;
            }
        }

        Console.WriteLine($"[OK] 已连接: {backend.DisplayName}");
        Console.WriteLine("\n[步骤 A · 前台验证] 先在当前窗口前台点振 LT + RT 各 0.8 秒，确认手柄硬件扳机马达正常响应...");
        RunStage(backend, "前台预检: LT 左扳机脉冲 (90%)", 800,
            new HapticFrame(0f, 0f, TriggerCommand.Released, TriggerCommand.Released, LeftTriggerImpulse: 0.90f, RightTriggerImpulse: 0f));
        RunStage(backend, "前台预检: RT 右扳机脉冲 (90%)", 800,
            new HapticFrame(0f, 0f, TriggerCommand.Released, TriggerCommand.Released, LeftTriggerImpulse: 0f, RightTriggerImpulse: 0.90f));

        Console.WriteLine("\n[步骤 B · 失焦后台实测] 接下来请切走窗口焦点，验证玩全屏 iRacing 时后台扳机是否持续震动：");
        int code = RunBackendSequence(backend, backend.DisplayName, unfocusedCountdown: true);
        Console.WriteLine("提示：若【步骤 A 前台会震】但【步骤 B 切走焦点后不震】，说明当前 Windows 11 的 GameInputSvc 限制了 USB/2.4G 后台震动；将手柄切换为蓝牙连接后会自动命中 HID 0x03 通道，可 100% 绕过焦点限制。");
        return code;
    }

    private static int RunBackendSequence(IHapticBackend backend, string label, bool unfocusedCountdown)
    {
        using (backend)
        {
            if (!backend.IsConnected && !backend.TryConnect())
            {
                Console.WriteLine($"[FAIL] 无法连接后端: {label}");
                return 1;
            }

            Console.WriteLine($"[OK] 已连接: {backend.DisplayName}");
            Console.WriteLine($"     能力: 机身={backend.Capabilities.HasBodyMotors}, 扳机振动={backend.Capabilities.HasTriggerRumble}, 物理阻尼={backend.Capabilities.HasAdaptiveResistance}, 后台保证={backend.Capabilities.SupportsBackgroundTriggerHaptics}");
            if (!string.IsNullOrWhiteSpace(backend.Capabilities.CapabilityNote))
                Console.WriteLine($"     通道: {backend.Capabilities.CapabilityNote}");
            if (backend is DualSenseHidBackend dsBackend)
                Console.WriteLine($"     HD音频: {dsBackend.HdAudioStatus}");

            if (unfocusedCountdown)
            {
                Console.WriteLine("\n>>> 请在 5 秒内点击桌面 / 记事本 / 浏览器，让本控制台失去窗口焦点！<<<");
                for (int s = 5; s >= 1; s--)
                {
                    Console.WriteLine($"    倒计时 {s} 秒...");
                    Thread.Sleep(1000);
                }
            }

            try
            {
                RunStage(backend, "阶段 1/4: 左握把低频马达 (Left Grip 80%)", 1200,
                    new HapticFrame(0.80f, 0f, TriggerCommand.Released, TriggerCommand.Released));
                RunStage(backend, "阶段 2/4: 右握把高频马达 (Right Grip 80%)", 1200,
                    new HapticFrame(0f, 0.80f, TriggerCommand.Released, TriggerCommand.Released));
                RunStage(backend, "阶段 3/4: L2/LT 左扳机 ABS 脉冲 (22 Hz, 85%)", 1600,
                    new HapticFrame(0f, 0f,
                        new TriggerCommand(new TriggerResistanceCommand(TriggerResistanceMode.Progressive, 0.1f, 0.35f, 0.85f), new TriggerVibrationCommand(0.85f, 22f, 0.08f, 0.55f)),
                        TriggerCommand.Released));
                RunStage(backend, "阶段 4/4: R2/RT 右扳机打滑脉冲 (26 Hz, 85%)", 1600,
                    new HapticFrame(0f, 0f,
                        TriggerCommand.Released,
                        new TriggerCommand(new TriggerResistanceCommand(TriggerResistanceMode.Off, 0f, 0f, 0f), new TriggerVibrationCommand(0.85f, 26f, 0.08f, 0.55f))));
            }
            finally
            {
                backend.ReleaseAll();
                Console.WriteLine("[OK] 测试结束，全部马达与扳机已归零释放。");
            }
        }
        return 0;
    }

    private static void RunStage(IHapticBackend backend, string title, int ms, HapticFrame frame)
    {
        Console.WriteLine($"  -> {title}");
        int steps = ms / 25;
        for (int i = 0; i < steps; i++)
        {
            backend.Submit(in frame);
            Thread.Sleep(25);
        }
        backend.ReleaseAll();
        Thread.Sleep(250);
    }

    private static int RunRemapperTest()
    {
        using var sink = new ViGEmX360Sink();
        if (!sink.TryStart())
        {
            Console.WriteLine($"[FAIL] {sink.StatusMessage}");
            return 1;
        }

        Console.WriteLine($"[OK] {sink.StatusMessage} — 执行 2 秒虚拟左摇杆正弦扫频并回读校验...");
        int vSlot = sink.VirtualXInputSlot;
        short maxReadBack = 0;
        for (int i = 0; i < 80; i++)
        {
            float x = MathF.Sin(i * 0.15f);
            sink.SubmitState(new RemappedGamepadState(x, 0f, 0f, 0f, 0f, 0f, GamepadButtons.None, i));
            Thread.Sleep(25);
            if (vSlot >= 0 && XInputNative.TryGetState(vSlot, out var readBack))
                maxReadBack = Math.Max(maxReadBack, Math.Abs(readBack.Gamepad.ThumbLX));
        }
        sink.ResetNeutral();
        Console.WriteLine(vSlot >= 0
            ? $"[OK] XInput #{vSlot} 实测峰值回读 |ThumbLX|={maxReadBack} (满分 32767)，虚拟手柄已回中并卸载。"
            : "[OK] 虚拟手柄已回中并卸载。");
        return 0;
    }

    private static int RunOfflineSimSmoke()
    {
        var sim = new OfflineTrackSimulator();
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var meta = sim.CurrentSession;

        Console.WriteLine("=== 离线左右路肩空间定位输出采样 ===");
        for (int i = 0; i < 400; i++)
        {
            var f = sim.Step(TrackSimScenario.KerbLeftRightSweep, 0.01);
            var d = est.Update(in f, meta, 0.01);
            var res = graph.Evaluate(in d, 0.01);
            if (i % 50 == 25)
            {
                Console.WriteLine($"  t={f.SessionTime:F2}s | KerbBias={d.KerbSideBias:+0.00;-0.00} | BodyLow(左)={res.Frame.BodyLowMotor:F2} | BodyHigh(右)={res.Frame.BodyHighMotor:F2}");
            }
        }
        return 0;
    }

    private static int RunPhysicsDiagnostic()
    {
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };

        void EvalScenario(string name, Func<int, TelemetryFrame> gen, int steps = 36)
        {
            est.Reset();
            graph.Reset();
            float maxL = 0f, maxH = 0f, sumL = 0f, sumH = 0f, maxL2 = 0f, maxR2 = 0f, maxXlt = 0f, maxXrt = 0f;
            var peaks = new Dictionary<string, float>(StringComparer.Ordinal);

            for (int i = 1; i <= steps; i++)
            {
                var f = gen(i);
                var d = est.Update(in f, meta, 1.0 / 60.0);
                var r = graph.Evaluate(in d, 1.0 / 60.0);
                maxL = Math.Max(maxL, r.Frame.BodyLowMotor);
                maxH = Math.Max(maxH, r.Frame.BodyHighMotor);
                sumL += r.Frame.BodyLowMotor;
                sumH += r.Frame.BodyHighMotor;
                maxL2 = Math.Max(maxL2, r.Frame.LeftTrigger.Vibration.Amplitude);
                maxR2 = Math.Max(maxR2, r.Frame.RightTrigger.Vibration.Amplitude);
                maxXlt = Math.Max(maxXlt, Math.Max(0f, r.Frame.LeftTriggerImpulse));
                maxXrt = Math.Max(maxXrt, Math.Max(0f, r.Frame.RightTriggerImpulse));
                foreach (var kv in r.NodeMeters)
                {
                    if (!peaks.TryGetValue(kv.Key, out float prev) || kv.Value > prev)
                        peaks[kv.Key] = kv.Value;
                }
            }

            string top = string.Join(", ", peaks
                .Where(kv => kv.Key.StartsWith("body.", StringComparison.Ordinal) && kv.Value > 0.03f)
                .OrderByDescending(kv => kv.Value)
                .Take(4)
                .Select(kv => $"{kv.Key["body.".Length..]}={kv.Value * 100f:F0}%"));

            Console.WriteLine($"{name,-22} | Avg L/H={sumL / steps * 100f,3:F0}%/{sumH / steps * 100f,3:F0}% | Peak L/H={maxL * 100f,3:F0}%/{maxH * 100f,3:F0}% | XLT/XRT={maxXlt * 100f,3:F0}%/{maxXrt * 100f,3:F0}% | {top}");
        }

        Console.WriteLine("=== iRacing 手柄工具箱 10 通道全工况动力学与动态余量体检 (60 Hz 同步) ===");
        EvalScenario("1.颠簸沥青直道 160kph", i =>
        {
            float j = (i % 2 == 0 ? 1f : -1f) * 0.11f;
            return new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 44f, Gear = 4, Rpm = 6000f, Throttle = 0.85f, ThrottleRaw = 0.85f, Clutch = 1.0f, LongitudinalAccel = 1.2f, VerticalAccel = 9.81f + (j * 7f), ShockVelLF = j, ShockVelRF = j * 0.8f, ShockVelLR = -j * 0.9f, ShockVelRR = -j * 0.7f };
        }, 45);
        EvalScenario("2.中速弯 0.85G(手柄)", i =>
            new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 35f, Gear = 3, Rpm = 6000f, Throttle = 0.5f, ThrottleRaw = 0.5f, Clutch = 1.0f, LateralAccel = 8.3f, YawRateRadPerSec = 8.3f / 35f, SteeringWheelAngleRad = 0.55f, SteeringWheelAngleMaxRad = 7.85f, VerticalAccel = 9.81f });
        EvalScenario("3.极限弯 1.05G(张力)", i =>
            new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 35f, Gear = 3, Rpm = 6500f, Throttle = 0.6f, ThrottleRaw = 0.6f, Clutch = 1.0f, LateralAccel = 10.3f, YawRateRadPerSec = 10.3f / 35f, SteeringWheelAngleRad = 0.70f, SteeringWheelAngleMaxRad = 7.85f, VerticalAccel = 9.81f });
        EvalScenario("4a.左弯推头(右外胎滑)", i =>
            new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 34f, Gear = 3, Rpm = 6200f, Throttle = 0.4f, ThrottleRaw = 0.4f, Clutch = 1.0f, LateralAccel = 11.2f, YawRateRadPerSec = 0.21f, SteeringWheelAngleRad = 1.25f, SteeringWheelAngleMaxRad = 7.85f, VerticalAccel = 9.81f });
        EvalScenario("4b.右弯推头(左外胎滑)", i =>
            new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 34f, Gear = 3, Rpm = 6200f, Throttle = 0.4f, ThrottleRaw = 0.4f, Clutch = 1.0f, LateralAccel = -11.2f, YawRateRadPerSec = -0.21f, SteeringWheelAngleRad = -1.25f, SteeringWheelAngleMaxRad = 7.85f, VerticalAccel = 9.81f });
        EvalScenario("5.后轮甩尾 Oversteer", i =>
            new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 28f, Gear = 2, Rpm = 6800f, Throttle = 0.85f, ThrottleRaw = 0.95f, Clutch = 1.0f, LongitudinalAccel = 1.0f, LateralAccel = -9.5f, YawRateRadPerSec = -0.82f, SteeringWheelAngleRad = 0.45f, SteeringWheelAngleMaxRad = 7.85f, VerticalAccel = 9.81f });
        EvalScenario("6.二挡全油门空转 Spin", i =>
            new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 18f, Gear = 2, Rpm = 5000f + (i * 150f), Throttle = 0.95f, ThrottleRaw = 0.95f, Clutch = 1.0f, LongitudinalAccel = 0.4f, VerticalAccel = 9.81f });
        EvalScenario("7.无ABS纯重刹俯仰载荷", i =>
            new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 55f, Gear = 4, Rpm = 5600f, Brake = 0.88f, BrakeRaw = 0.88f, Clutch = 1.0f, LongitudinalAccel = -11.5f, VerticalAccel = 9.81f });
        EvalScenario("8.重刹 ABS 触发", i =>
            new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 55f, Gear = 4, Rpm = 5600f, Brake = 0.95f, BrakeRaw = 0.95f, Clutch = 1.0f, BrakeAbsActive = true, BrakeAbsCutPct = 0.75f, LongitudinalAccel = -13.5f, VerticalAccel = 9.81f });
        EvalScenario("9a.左轮压路肩(车心沥青)", i =>
        {
            float w = (i % 2 == 0 ? 1f : -1f) * 0.28f;
            return new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 38f, Gear = 3, Rpm = 6000f, Throttle = 0.6f, ThrottleRaw = 0.6f, Clutch = 1.0f, HasSubTickShock = true, ShockVelLF = w, ShockVelLR = w * 0.85f, ShockVelRF = 0.02f, ShockVelRR = -0.02f, ShockVelPeakLF = w * 1.15f, ShockVelPeakLR = w, ShockVelPeakRF = 0.03f, ShockVelPeakRR = -0.03f, ShockVelSpanLF = 0.44f, ShockVelSpanLR = 0.36f, ShockVelSpanRF = 0.05f, ShockVelSpanRR = 0.04f, VerticalAccel = 9.81f };
        });
        EvalScenario("9b.右轮压路肩(车心沥青)", i =>
        {
            float w = (i % 2 == 0 ? 1f : -1f) * 0.28f;
            return new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 38f, Gear = 3, Rpm = 6000f, Throttle = 0.6f, ThrottleRaw = 0.6f, Clutch = 1.0f, HasSubTickShock = true, ShockVelLF = 0.02f, ShockVelLR = -0.02f, ShockVelRF = w, ShockVelRR = w * 0.85f, ShockVelPeakLF = 0.03f, ShockVelPeakLR = -0.03f, ShockVelPeakRF = w * 1.15f, ShockVelPeakRR = w, ShockVelSpanLF = 0.05f, ShockVelSpanLR = 0.04f, ShockVelSpanRF = 0.44f, ShockVelSpanRR = 0.36f, VerticalAccel = 9.81f };
        });
        EvalScenario("10a.左轮中等颠簸 0.32m/s", i =>
        {
            bool hit = i is >= 10 and <= 11;
            return new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 44f, Gear = 4, Rpm = 5800f, Throttle = 0.8f, ThrottleRaw = 0.8f, Clutch = 1.0f, HasSubTickShock = true, ShockVelLF = hit ? 0.26f : 0.01f, ShockVelPeakLF = hit ? 0.32f : 0.01f, ShockVelPeakLR = hit ? 0.24f : 0.01f, ShockVelPeakRF = 0.02f, ShockVelPeakRR = 0.02f, VerticalAccel = hit ? 12.2f : 9.81f };
        });
        EvalScenario("10b.右轮中等颠簸 0.32m/s", i =>
        {
            bool hit = i is >= 10 and <= 11;
            return new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 44f, Gear = 4, Rpm = 5800f, Throttle = 0.8f, ThrottleRaw = 0.8f, Clutch = 1.0f, HasSubTickShock = true, ShockVelRF = hit ? 0.26f : 0.01f, ShockVelPeakRF = hit ? 0.32f : 0.01f, ShockVelPeakRR = hit ? 0.24f : 0.01f, ShockVelPeakLF = 0.02f, ShockVelPeakLR = 0.02f, VerticalAccel = hit ? 12.2f : 9.81f };
        });
        EvalScenario("11a.无ShockVel左路肩(实时GT3)", i =>
        {
            float s = (i % 2 == 0 ? 1f : -1f);
            return new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 38f, Gear = 3, Rpm = 5800f, Throttle = 0.6f, ThrottleRaw = 0.6f, Clutch = 1.0f, HasSubTickVertAccel = true, VerticalAccel = 9.81f + (s * 1.9f), VertAccelMin = 8.1f, VertAccelMax = 11.7f, HasSubTickRollRate = true, RollRateRadPerSec = i == 1 ? 0.24f : s * 0.19f, RollRatePeak = i == 1 ? 0.26f : s * 0.22f, RollRateSpan = 0.30f, HasSubTickSteerTorque = true, SteeringWheelTorqueNm = 4.0f + (s * 2.1f), SteerTorquePeakNm = 4.0f + (s * 2.5f), SteerTorqueSpanNm = 3.2f };
        });
        EvalScenario("11b.无ShockVel过坑低频冲击", i =>
        {
            bool hit = i is >= 10 and <= 11;
            return new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 44f, Gear = 4, Rpm = 5600f, Throttle = 0.7f, ThrottleRaw = 0.7f, Clutch = 1.0f, VerticalAccel = hit ? 12.1f : 9.81f, PitchRateRadPerSec = hit ? 0.22f : 0f };
        });
        EvalScenario("12.三挡升四挡换挡顿挫", i =>
            new TelemetryFrame { TickCount = i, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 48f, Gear = i < 12 ? 3 : 4, Rpm = i < 12 ? 7100f : 5600f, Throttle = 0.95f, ThrottleRaw = 0.95f, Clutch = 1.0f, LongitudinalAccel = 4.2f, VerticalAccel = 9.81f });
        return 0;
    }

    private static int RunLiveIRacingDump()
    {
        using var src = new IRacingSharedMemorySource();
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var logLines = new List<string>
        {
            $"=== 实时 iRacing 动力学与 360Hz 通道监视 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ==="
        };
        Console.WriteLine(logLines[0]);
        Console.WriteLine("正在采样 10 秒（请保持 iRacing 在赛道上行驶并压几段路肩/颠簸）...");

        bool printedSession = false;
        for (int i = 0; i < 600; i++)
        {
            if (src.TryReadFrame(out var f))
            {
                if (!printedSession && !string.IsNullOrWhiteSpace(src.CurrentSession.CarScreenName))
                {
                    string hdr = $"车型: {src.CurrentSession.CarScreenName} ({src.CurrentSession.CarPath}) | 赛道: {src.CurrentSession.TrackDisplayName}";
                    string caps = $"实时导出通道: ShockVel={(f.HasLiveShockVel ? "有" : "无(仅IBT)")} Shock_ST={(f.HasSubTickShock ? "有" : "无")} Vert_ST={(f.HasSubTickVertAccel ? "有" : "无")} Roll_ST={(f.HasSubTickRollRate ? "有" : "无")} SteerTq_ST={(f.HasSubTickSteerTorque ? "有" : "无")}";
                    Console.WriteLine(hdr);
                    Console.WriteLine(caps);
                    logLines.Add(hdr);
                    logLines.Add(caps);
                    printedSession = true;
                }

                var d = est.Update(in f, src.CurrentSession, 1.0 / 60.0);
                var r = graph.Evaluate(in d, 1.0 / 60.0);
                if (i % 10 == 0)
                {
                    float svL = f.HasSubTickShock ? Math.Max(Math.Abs(f.ShockVelPeakLF), Math.Abs(f.ShockVelPeakLR)) : Math.Max(Math.Abs(f.ShockVelLF), Math.Abs(f.ShockVelLR));
                    float svR = f.HasSubTickShock ? Math.Max(Math.Abs(f.ShockVelPeakRF), Math.Abs(f.ShockVelPeakRR)) : Math.Max(Math.Abs(f.ShockVelRF), Math.Abs(f.ShockVelRR));
                    string line = $"v={f.SpeedKph,5:F1} Mat={f.TrackSurfaceMaterial,2} Brk={f.Brake:F2} Thr={f.Throttle:F2} ABS={(f.BrakeAbsActive ? 1 : 0)} | SV={svL:F2}/{svR:F2} Kerb={d.KerbEnergy:F2} Imp={d.SuspensionImpact:F2} | L/H={r.Frame.BodyLowMotor:F2}/{r.Frame.BodyHighMotor:F2} XLT/XRT={r.Frame.LeftTriggerImpulse:F2}/{r.Frame.RightTriggerImpulse:F2}";
                    Console.WriteLine(line);
                    logLines.Add(line);
                }
            }
            else if (i % 60 == 0)
            {
                Console.WriteLine("等待 iRacing 进入赛道...");
            }
            Thread.Sleep(16);
        }

        try
        {
            string dumpPath = Path.Combine(AppContext.BaseDirectory, "iracing_dump.txt");
            File.WriteAllLines(dumpPath, logLines, Encoding.UTF8);
            Console.WriteLine($"\n[OK] 实时采样日志已自动保存到: {dumpPath}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[WARN] 保存日志失败: {ex.Message}");
        }

        return 0;
    }
}
