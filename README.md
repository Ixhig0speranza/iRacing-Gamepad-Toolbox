# iRacing 手柄工具箱 (iRacing Gamepad Toolbox) v0.3

**iRacing 手柄工具箱 v0.3** 是一款基于 **C# / .NET 8 + WPF** 从零洁净室原创设计的 Windows 赛车遥测触觉与手柄输入调校桌面软件，专为 **iRacing** 玩家打造。支持 **PS5 DualSense / DualSense Edge**（USB/蓝牙原生 HID 与 DSX v3 UDP）以及 **Xbox One / Series X|S 与兼容 GIP 手柄**（有线 / 2.4G / 蓝牙全兼容原生 HID `0x03` 后台四马达直驱 + GameInput 兼容备选），并可根据当前连接手柄**自动切换对应的扳机力反馈参数**。

## 核心特性
- **DS5 / XBOX 双生态自动切换**：
  - 检测到 **DS5** 时自动启用 DS5 参数集，支持自适应齿轮渐进阻尼与 4–40 Hz 变频扳机振动（原生 USB/蓝牙 HID 或 DSX v3 UDP）。
  - 检测到 **XBOX** 手柄时自动切换为 XBOX 脉冲参数集，内置专属 ERM 偏心马达调制器（硬门控 ABS 弹脚脉冲、TC/空转脉动、满幅换挡顿挫、渐进重刹与抓地极限预警），并自动隐藏仅 DS5 可用的物理阻尼项，两套参数互不覆盖。
- **左右轮胎 / 路肩独立空间定位**：基于 iRacing 360 Hz 四轮避震器实时定位左/右红白路肩与悬架冲击，并结合横向载荷转移实现推头、甩尾、轮胎滑移的左右握把独立震动分离。
- **高精度合规摇杆曲线与自定义最大转向角**：Fritsch–Carlson 保单调 PCHIP 自由拖拽曲线（内置 `线性输出`、`前顶摇杆转向`、`LMU`、`极限竞速 8` 四套一键曲线）+ **最大转向输出上限（15%–100%，支持滑块与画布端点双向拖拽）** + 圆形/轴向死区 + 反死区 + One-Euro 平滑 + 车速敏感转向衰减 + ViGEmBus 虚拟 Xbox 360 + HidHide 自动隐藏物理手柄，并内置 **iRacing 转向完美校准三步指南**（未开启虚拟重映射时编辑区自动置灰防误调，**严禁且不含任何自动反打辅助，100% 遵守 iRacing Sporting Code**）。
- **内置八大预设与车型自动切换**：`默认`、`前顶摇杆转向`、`LMU`、`极限竞速 8`、`GT3 / 带 ABS 专用`、`Formula / 无 ABS 专用`、`Oval / 纳斯卡专用`、`纯振动轻手模式`，支持按 iRacing Session YAML 自动匹配切换。
- **纯黑无白条界面与黑白图标**：采用无边框纯黑自定义标题栏与深炭黑高对比度排版，内置黑白配色 iRacing 应用图标，一键硬件自检与四通道实时电平直观清晰。

## 快速运行（v0.3 单文件绿色版）
1. 前往本仓库右侧 **Releases** 页面下载 `iRacing-Gamepad-Toolbox_v0.3_win-x64.zip` 并解压：
   - 桌面主程序：`IRacingGamepadToolbox.exe`（单文件绿色版，双击即用）
   - 硬件与遥测诊断工具：`IRacingGamepadToolbox.Probe.exe`（支持双击进入中文菜单）
2. **运行前提**：Windows 10 / 11 (x64) 已安装 [.NET 8.0 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)。
3. **详细配置与使用指南**：见 [`docs/user-guide.md`](docs/user-guide.md)。
4. **洁净室架构与技术说明**：见 [`docs/architecture.md`](docs/architecture.md)。

## 从源码构建与测试（零外部 NuGet 依赖）

```powershell
# 编译整个解决方案
dotnet build IRacingGamepadToolbox.sln -c Release

# 运行核心单元测试（43 项）
dotnet run --project tests/IRacingGamepadToolbox.Core.Tests -c Release
```

## 开源协议

本项目基于 **GNU General Public License v3.0 (GPL-3.0)** 协议开源，详见 [`LICENSE`](LICENSE)。
任何基于本项目的修改与再分发均须遵循 GPL-3.0 协议并公开对应源代码。
