# iRacing 手柄工具箱 / iRacing Gamepad Toolbox (v1.0)

[中文](#中文) | [English](#english)

---

## 中文

**iRacing 手柄工具箱 v1.0** 是一款基于 **C# / .NET 8 + WPF** 洁净室原创设计的 Windows 赛车遥测触觉与手柄输入调校桌面软件，专为 **iRacing** 手柄玩家打造。

### 核心特性
- **四大连接通道与自动侦测**：
  - **`DS5有线连接`**：PS5 DualSense / DualSense Edge 原生 USB (`0x02`) 直连，支持机身双音圈左右独立震动、L2/R2 渐进物理阻尼与 4–40 Hz 变频扳机振动，平直路面巡航安静不麻手。
  - **`DS5无线连接`**：配合 DSX（开启 UDP 传入端口 `6969`，模拟模式设为**原生模式**，支持自定义主机 IP / UDP 端口 / 手柄序号）实现无线 DS5 的左右独立握把震动、自适应阻尼与变频扳机振动。
  - **`Xbox One`**：Xbox One / Series X|S 与兼容 GIP 手柄有线 / 2.4G / 蓝牙统一走原生 HID `0x03` 四马达后台直驱，全屏游玩 iRacing 时 LT/RT 扳机脉冲稳定触发。
  - **`通用Xinput`**：兼容 Xbox 360 及普通两马达手柄，输出高分离度左右独立机身震动。
  - **`自动侦测`**：自动区分 DS5 有线、DSX 无线、Xbox One 与通用 XInput，并支持插拔数据线自动热切换。
- **全通道左右轮胎滑移独立震动**：20 路独立可调效果（10 路机身握把 + 4 路刹车扳机 + 6 路油门扳机），左侧轮胎滑移/压路肩时左握把明显强于右侧，右侧反之；结合 360 Hz 四轮避震器精准定位路肩与悬架冲击。
- **高精度合规摇杆调校与转向输出上限**：Fritsch–Carlson 保单调 PCHIP 自由拖拽曲线 + **转向输出上限（默认 72%，支持 15%–100% 滑块与画布端点双向拖拽）** + 圆形/轴向死区 + 反死区 + 平滑滤波 + 高速转向调节 + ViGEmBus 虚拟 Xbox 360 + HidHide 自动隐藏物理手柄（**不含任何自动反打辅助，100% 遵守 iRacing Sporting Code**）。
- **内置预设与自由管理**：内置 `默认设置`、`前顶摇杆设置`、`LMU设置`、`极限竞速8设置`、`GT3设置`、`方程式设置`、`纳斯卡设置`，支持按 iRacing 车型自动切换、新建/导入/导出预设，除默认设置外均可自由删除。
- **简洁的现代化 UI，支持中英双语**。

### 快速使用（v1.0 单文件绿色版）
1. 前往本仓库右侧 **Releases** 页面下载 `iRacing-Gamepad-Toolbox_v1.0_win-x64.zip` 并解压：
   - 桌面主程序：`IRacingGamepadToolbox.exe`（单文件绿色版，双击即用）
   - 硬件与遥测诊断工具：`IRacingGamepadToolbox.Probe.exe`
2. **运行前提**：Windows 10 / 11 (x64) 已安装 [.NET 8.0 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)。
3. **游玩提醒**：在 Steam 中启动 iRacing 时请务必关闭 **Steam 输入**；如需自定义摇杆死区与曲线，请安装 **ViGEmBus** 与 **HidHide** 并在「摇杆调校」开启重映射。
4. **更多文档**：[使用指南 (`docs/user-guide.md`)](docs/user-guide.md) · [架构说明 (`docs/architecture.md`)](docs/architecture.md)。

### 从源码构建与测试（零外部 NuGet 依赖）

```powershell
# 编译整个解决方案
dotnet build IRacingGamepadToolbox.sln -c Release

# 运行核心单元测试
dotnet run --project tests/IRacingGamepadToolbox.Core.Tests -c Release
```

### 开源协议
本项目基于 **GNU General Public License v3.0 (GPL-3.0)** 协议开源，详见 [`LICENSE`](LICENSE)。

---

## English

**iRacing Gamepad Toolbox v1.0** is a clean-room Windows desktop application built with **C# / .NET 8 + WPF** for **iRacing** gamepad drivers, providing real-time telemetry haptics (grip rumble, trigger vibration & DualSense adaptive damping) alongside precision stick curve tuning.

### Key Features
- **Four Connection Routes + Smart Auto Detect**:
  - **`DS5 Wired`**: Native USB HID (`0x02`) direct link for PS5 DualSense / DualSense Edge with independent left/right voice-coil grip rumble, L2/R2 progressive physical damping, 4–40 Hz variable trigger vibration, and silent flat-asphalt cruising.
  - **`DS5 Wireless (DSX)`**: Wireless DualSense haptics via DSX (enable UDP incoming port `6969` and set DSX emulation to **Native mode**; customizable host IP, UDP port, and controller index in System Settings), delivering full wireless grip rumble, adaptive damping, and trigger vibration.
  - **`Xbox One`**: Unified wired / 2.4G / Bluetooth native HID `0x03` 4-motor output for Xbox One / Series X|S & compatible GIP controllers with background-safe LT/RT impulse trigger pulses while iRacing is fullscreen.
  - **`Generic XInput`**: Compatible with Xbox 360 and standard dual-motor controllers for independent left/right grip rumble.
  - **`Auto Detect`**: Automatically distinguishes DS5 Wired, DS5 Wireless (DSX), Xbox One, and Generic XInput, with automatic hot-switching when plugging or unplugging USB.
- **Independent Left/Right Tire Slip Rumble Across All Routes**: 20 individually tunable channels (10 body grip + 4 brake trigger + 6 throttle trigger) with high-contrast spatial panning—left tire slip/kerbs punch the left grip, right tire slip/kerbs punch the right grip—paired with 360 Hz shock-velocity kerb and suspension impact detection.
- **Compliant Precision Stick Tuning & Steering Output Cap**: Monotone Fritsch–Carlson PCHIP draggable sensitivity curves + **Steering Output Ceiling (72% default, adjustable 15%–100% via slider or curve endpoint)** + Radial/Axial deadzones + Anti-Deadzone + Smoothing + High-Speed Steering attenuation via ViGEmBus virtual Xbox 360 & automatic HidHide cloaking (**zero auto-countersteer, 100% compliant with the iRacing Sporting Code**).
- **Flexible Preset Management**: Ships with 7 presets (`Default Preset`, `Forward-Rim Preset`, `LMU Preset`, `Forza 8 Preset`, `GT3 Preset`, `Formula Preset`, `NASCAR Preset`), automatic car-based switching via iRacing Session YAML, JSON import/export, and full creation/deletion (all presets except Default can be removed).
- **Clean modern UI with live Chinese & English support**.

### Quick Start (v1.0 Portable Single-File)
1. Download `iRacing-Gamepad-Toolbox_v1.0_win-x64.zip` from **Releases** and extract:
   - Main app: `IRacingGamepadToolbox.exe` (portable single-file)
   - Diagnostics CLI: `IRacingGamepadToolbox.Probe.exe`
2. **Requirement**: Windows 10 / 11 (x64) with [.NET 8.0 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
3. **Important Tips**: Disable **Steam Input** for iRacing. For custom stick deadzones and curves, install **ViGEmBus** and **HidHide**, then enable virtual remapping in **Stick Tuning**.
4. **Docs**: [User Guide (`docs/user-guide.md`)](docs/user-guide.md) · [Architecture (`docs/architecture.md`)](docs/architecture.md).

### Build & Test from Source (Zero External NuGet Dependencies)

```powershell
# Build solution
dotnet build IRacingGamepadToolbox.sln -c Release

# Run unit tests
dotnet run --project tests/IRacingGamepadToolbox.Core.Tests -c Release
```

### License
Licensed under the **GNU General Public License v3.0 (GPL-3.0)**. See [`LICENSE`](LICENSE) for details.
