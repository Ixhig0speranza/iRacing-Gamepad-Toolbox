# iRacing 手柄工具箱 (iRacing Gamepad Toolbox) v0.1

**iRacing 手柄工具箱 v0.1** 是一款基于 **C# / .NET 8 + WPF** 从零洁净室原创设计的 Windows 赛车遥测触觉与手柄输入调校桌面软件，专为 **iRacing** 玩家打造，同时支持 **PS5 DualSense / DualSense Edge**（USB/蓝牙原生 HID & DSX v3 UDP）与 **Xbox One / Series X|S**（蓝牙 HID 4 马达 / GameInput / XInput）。

## 核心特性
- **多手柄统一力反馈**：DS5 自适应阻尼 + 变频振动、DSX v3 UDP 零冲突协同、Xbox One 蓝牙无焦点 4 马达独立脉冲、硬件能力自动感知与 UI 置灰提示。
- **左右轮胎 / 路肩独立空间定位**：基于 iRacing 360 Hz 四轮独立避震器实时定位左/右红白路肩与悬架冲击，并结合横向载荷转移实现推头/甩尾/滑移左右握把独立分离。
- **高精度合规摇杆曲线**：Fritsch–Carlson 保单调 PCHIP 自由拖拽曲线 + 圆形/轴向死区 + 反死区 + One-Euro 平滑 + 车速敏感转向衰减 + ViGEmBus 虚拟 Xbox 360 + HidHide 一键白名单（**严禁且不含任何自动反打辅助，100% 遵守 iRacing Sporting Code**）。
- **内置七大预设与车型自动切换**：`iRacing 原生基准`、`LMU 风格`、`极限竞速 8 风格`、`GT3 / 带 ABS`、`Formula / 无 ABS`、`Oval / 纳斯卡`、`纯振动轻手模式`，支持按 iRacing Session YAML 自动匹配切换。
- **离线赛道模拟器**：无需打开 iRacing 即可一键播放直道升挡、重刹 ABS、无 ABS 抱死、左右路肩交替、出弯甩尾场景，边震边调参。

## 快速运行（v0.1 单文件绿色版）
1. 前往本仓库右侧 **Releases** 页面下载 `iRacing-Gamepad-Toolbox_v0.1_win-x64.zip` 并解压：
   - 桌面主程序：`IRacingGamepadToolbox.exe`（单文件绿色版，双击即用）
   - 硬件与遥测诊断工具：`IRacingGamepadToolbox.Probe.exe`（支持双击进入中文菜单）
2. **运行前提**：Windows 10 / 11 (x64) 已安装 [.NET 8.0 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)。
3. **详细配置与使用指南**：见 [`docs/user-guide.md`](docs/user-guide.md)。
4. **洁净室架构与技术说明**：见 [`docs/architecture.md`](docs/architecture.md)。

## 从源码构建与测试（零外部 NuGet 依赖）

```powershell
# 编译整个解决方案
dotnet build IRacingGamepadToolbox.sln -c Release

# 运行核心单元测试
dotnet run --project tests/IRacingGamepadToolbox.Core.Tests -c Release
```

## 开源协议

本项目基于 **GNU General Public License v3.0 (GPL-3.0)** 协议开源，详见 [`LICENSE`](LICENSE)。
任何基于本项目的修改与再分发均须遵循 GPL-3.0 协议并公开对应源代码。
