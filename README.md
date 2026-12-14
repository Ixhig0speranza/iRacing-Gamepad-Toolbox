# iRacing 手柄工具箱 (iRacing Gamepad Toolbox) v0.5

**iRacing 手柄工具箱 v0.5** 是一款基于 **C# / .NET 8 + WPF** 从零洁净室原创设计的 Windows 赛车遥测触觉与手柄输入调校桌面软件，专为 **iRacing** 玩家打造。内置 **中文 / English** 一键实时双语切换，彻底收敛为 **DS5 / Xbox One / 通用Xinput** 三大直连原生方案，支持自动识别手柄并自动切换对应的扳机力反馈参数。

## 核心特性
- **四大清晰连接路线**：
  - **`DS5有线连接`**：PS5 DualSense / DualSense Edge 原生 USB (`0x02`) / 蓝牙 (`0x31`) 直连，支持机身双音圈左右独立震动、L2/R2 渐进物理阻尼与 4–40 Hz 变频扳机振动，平直路面巡航彻底安静不麻手。
  - **`DS5无线连接`**：配合 DSX（v3，UDP 端口 `6969`）实现无线 DS5 的全功能机身左右独立震动、L2/R2 自适应物理阻尼与变频扳机振动。
  - **`Xbox One`**：Xbox One / Series X|S 与兼容 GIP 手柄有线 / 2.4G / 蓝牙统一走原生 HID `0x03` 四马达后台直驱，全屏游玩 iRacing 时 LT/RT 扳机脉冲稳定触发。
  - **`通用Xinput`**：兼容 Xbox 360 及普通两马达手柄，输出高分离度左右独立机身震动。
- **全方案左右轮胎滑移独立震动**：在 `DS5`、`Xbox One` 与 `通用Xinput` 三条路线下，通过高对比度空间声像混音与混音后对侧抑制门，实现左侧轮胎滑移/压路肩时左握把明显强于右侧、右侧轮胎滑移/压路肩时右握把明显强于左侧，结合 360 Hz 四轮避震器定位路肩与悬架冲击。
- **高精度合规摇杆曲线与转向输出上限**：Fritsch–Carlson 保单调 PCHIP 自由拖拽曲线（内置 `线性输出`、`前顶摇杆转向`、`LMU`、`极限竞速 8` 四套快捷曲线）+ **转向输出上限（15%–100%，支持滑块与画布端点双向拖拽）** + 圆形/轴向死区 + 反死区 + 平滑滤波 + 高速转向调节 + ViGEmBus 虚拟 Xbox 360 + HidHide 自动隐藏物理手柄，并在状态栏下方内置 **转向校准** 三步说明（未开启虚拟重映射时编辑区自动置灰锁定，**严禁且不含任何自动反打辅助，100% 遵守 iRacing Sporting Code**）。
- **内置七大预设与车型自动切换**：`默认设置`、`前顶摇杆设置`、`LMU设置`、`极限竞速8设置`、`GT3设置`、`方程式设置`、`纳斯卡设置`，支持按 iRacing Session YAML 自动匹配切换。
- **纯黑无白条界面、双语切换与黑白图标**：采用无边框纯黑自定义标题栏与深炭黑高对比度排版，左下角支持 **中文 / English** 一键无重启实时切换，内置黑白配色 iRacing 应用图标，通道测试与输出电平并排直观清晰。

## 快速运行（v0.5 单文件绿色版）
1. 前往本仓库右侧 **Releases** 页面下载 `iRacing-Gamepad-Toolbox_v0.5_win-x64.zip` 并解压：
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
