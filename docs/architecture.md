# iRacing 手柄工具箱 — 洁净室架构与契约设计文档

## 1. 设计目标与原创性声明

**iRacing 手柄工具箱（IRacingGamepadToolbox）** 是一款基于 Windows（C# / .NET 8 + WPF）从零原创设计的赛车遥测触觉与手柄输入调校桌面软件，严格遵循 **洁净室（Clean-Room）** 原则：
- 与第三方插件零代码复用，不借鉴其类结构、内部魔数或私有资源；
- 所有外部硬件/遥测通信均严格依据公开规范（iRacing Shared Memory `Local\IRSDKMemMapFileName`、Sony DualSense USB/BT HID 报告规范、DSX v3 Legacy UDP JSON 协议、Xbox One HID Output Report `0x03` / Microsoft GameInput / XInput、Nefarius ViGEmBus 与 HidHide）；
- 车辆动力学估计与 10 机身 + 10 扳机效果节点均由第一性原理独立建模。

---

## 2. 解决方案目录结构

```text
iRacingGamepadToolbox/
├── Directory.Build.props                       # 统一 C# 12 / Nullable / Deterministic / v0.2.0 配置
├── IRacingGamepadToolbox.sln                   # 解决方案入口
├── LICENSE                                     # GNU GPL-3.0 开源许可证
├── README.md                                   # 项目说明与快速上手
├── docs/
│   ├── architecture.md                         # 本文档：架构、契约、线程模型与依赖清单
│   └── user-guide.md                           # 安装、HidHide/ViGEmBus/DSX/Xbox One 配置指南
├── src/
│   ├── IRacingGamepadToolbox.Core/             # 纯平台无关核心（契约、数据模型、PCHIP/死区数学、动力学、Effect Graph、XboxOneTriggerShaper、预设）
│   │   ├── Contracts/
│   │   │   ├── ITelemetrySource.cs
│   │   │   ├── IEffectNode.cs
│   │   │   ├── IInputCurve.cs
│   │   │   ├── IPhysicalInputReader.cs
│   │   │   ├── IVirtualControllerSink.cs
│   │   │   └── IHapticBackend.cs
│   │   └── Models/
│   │       ├── TelemetryFrame.cs
│   │       ├── DynamicsState.cs
│   │       ├── HapticFrame.cs
│   │       ├── InputModels.cs
│   │       ├── EffectModels.cs
│   │       └── AppProfile.cs
│   ├── IRacingGamepadToolbox.Telemetry/        # iRacing 共享内存读取器、YAML 解析器、离线模拟赛道发生器
│   ├── IRacingGamepadToolbox.Hardware/         # DS5 USB/BT HID、DSX v3 UDP、Xbox One (HID 0x03 + GameInput + XInput)、ViGEmBus、HidHide
│   ├── IRacingGamepadToolbox.Runtime/          # 三线程调度引擎、无锁原子快照、异常/断连归零守卫、按车切预设
│   ├── IRacingGamepadToolbox.Probe/            # 独立命令行硬件与无焦点后台扳机自测工具
│   └── IRacingGamepadToolbox.App/              # WPF 纯黑无边框 5 页面 GUI、DS5/XBOX 参数自动切换与系统托盘
└── tests/
    └── IRacingGamepadToolbox.Core.Tests/       # 零依赖自动化单元测试宿主
```

---

## 3. 核心接口契约

| 接口 | 职责 | 线程归属 | 热路径约束 |
| :--- | :--- | :--- | :--- |
| `ITelemetrySource` | 提供 iRacing 实时共享内存或离线模拟赛道的遥测帧与车型元数据 | Thread 2 (60–120 Hz) | 非阻塞读取，`TelemetryFrame` 为 `readonly record struct` 零堆分配 |
| `IEffectNode` | 效果节点图中的单个可插拔触觉节点（L2 4 节点 / R2 6 节点 / 机身 10 节点） | Thread 2 (60–120 Hz) | 无锁纯计算，返回值类型 `EffectOutput` 与实时电平 |
| `IInputCurve` | 将归一化幅值 $[0,1]$ 单调映射至 $[0,1]$（参数化或 Fritsch–Carlson PCHIP） | Thread 1 ($\ge 250\text{ Hz}$) & UI 预览 | 不可变对象，配置变更时整块原子替换 |
| `IPhysicalInputReader` | 高频读取物理手柄摇杆、扳机与按键（DS5 HID / Xbox / XInput） | Thread 1 ($\ge 250\text{ Hz}$) | 返回值类型 `RawGamepadState`，零阻塞 |
| `IVirtualControllerSink` | 将曲线重映射结果写入 ViGEmBus 虚拟 Xbox 360 手柄 | Thread 1 ($\ge 250\text{ Hz}$) | 支持“仅力反馈模式”彻底停用，不占虚拟槽位 |
| `IHapticBackend` | 四通道触觉统一输出（机身低/高频 + 左/右扳机振动与阻尼） | Thread 2 (60–120 Hz) | 诚实上报 `HapticCapabilities`，断开/退出必须 `ReleaseAll()` |

---

## 4. 三线程实时调度与无锁数据流

```mermaid
flowchart LR
    subgraph T1["Thread 1: Input Remapper (>=250 Hz)"]
        R["IPhysicalInputReader"] --> P["Calibration + Deadzone + IInputCurve"] --> V["IVirtualControllerSink (ViGEm X360)"]
    end

    subgraph T2["Thread 2: Telemetry & Haptics (60-120 Hz)"]
        S["ITelemetrySource (iRacing SHM / Offline Sim)"] --> D["VehicleDynamicsEstimator"] --> G["EffectGraph (IEffectNode[])"] --> B["IHapticBackend"]
    end

    subgraph ATOMIC["Lock-Free Atomic Exchange"]
        CFG["AppProfile (Volatile Swap)"]
        SNAP["RuntimeSnapshot (Volatile Swap)"]
    end

    subgraph T3["Thread 3: WPF UI (30-60 Hz)"]
        UI["5-Page Motorsport Toolbox + System Tray"]
    end

    CFG -. "Millisecond Hot-Reload" .-> P
    CFG -. "Millisecond Hot-Reload" .-> G
    P -. "Raw/Mapped Crosshair" .-> SNAP
    G -. "20-Channel Live Meters" .-> SNAP
    B -. "Capabilities & Auto Mode" .-> SNAP
    SNAP -. "Zero-Lock Read" .-> UI
    UI -. "Atomic Publish" .-> CFG
```

### 异常安全与硬件归零机制
以下任一事件触发时，运行时守卫立即向当前 `IHapticBackend` 下发 `ReleaseAll()` 并向 `IVirtualControllerSink` 下发 `ResetNeutral()`：
1. 用户关闭窗口 / 托盘退出（`Window.Closing` / `Application.Exit`）；
2. 进程异常或控制台中断（`AppDomain.ProcessExit`、`DispatcherUnhandledException`、`Console.CancelKeyPress`）；
3. 车辆离开赛道或进入车库（`IsOnTrack == false || IsInGarage`）；
4. 手柄热拔出或通信连续失败。

---

## 5. 多手柄输出矩阵与能力边界

| 后端 ID | 适用设备与连接 | 机身双马达 | 独立扳机振动 | 自适应物理阻尼 | 后台无焦点支持 |
| :--- | :--- | :---: | :---: | :---: | :--- |
| `dualsense-hid` | PS5 DualSense / Edge（USB `0x02` / BT `0x31`+CRC32） | ✅ | ✅ (`0x26`) | ✅ (`0x21`) | ✅ 完全支持 |
| `dsx-udp` | PS5 DualSense + DSX v3（UDP `6969` + 机身 XInput） | ✅ | ✅ (`AutomaticGun`) | ✅ (`Resistance`) | ✅ 完全支持 |
| `xbox-hid` | Xbox One S / Series X\|S 与兼容蓝牙手柄（原生 HID `0x03`） | ✅ | ✅ (4 马达硬脉冲) | ❌ 硬件无齿轮 | ✅ 完全支持 |
| `xbox-gameinput` | Xbox One / Series X\|S 与兼容 GIP 手柄（2.4G / USB `GameInput`） | ✅ | ✅ (4 马达硬脉冲) | ❌ 硬件无齿轮 | ⚠️ 取决于系统策略，建议用 Probe 实测 |
| `xinput` | 通用 XInput 手柄 / 降级兜底 | ✅ | ❌ 无扳机通道 | ❌ 无阻尼 | ✅ 完全支持 |

---

## 6. 开源协议与依赖清单

本项目本身基于 **GNU General Public License v3.0 (GPL-3.0)** 开源，且采用 **零外部 NuGet 依赖的纯 .NET 8 洁净室构建策略**，可完全离线高速编译与测试：

| 组件 / 规范 | 版本 / 协议 | 许可证 | 用途 | 所在工程 |
| :--- | :--- | :--- | :--- | :--- |
| `.NET 8 Runtime & WPF` | 8.0.x | MIT | 运行时、内存映射文件、桌面 UI | 全工程 |
| `ViGEmBus` 公开 IOCTL 协议 | 内核驱动接口 | MIT（Nefarius 公开规范） | 通过原生 Win32 `DeviceIoControl` 驱动虚拟 Xbox 360 手柄 | `IRacingGamepadToolbox.Hardware` |
| `HidHide` 公开 IOCTL 协议 | `\\.\HidHide` | MIT（Nefarius 公开规范） | 通过原生 Win32 `DeviceIoControl` 检测隐藏与白名单状态 | `IRacingGamepadToolbox.Hardware` |
| Windows 系统 API | Win32 HID / XInput / GameInput | 系统原生组件 | DualSense HID、Xbox One HID `0x03` / GameInput / XInput | `IRacingGamepadToolbox.Hardware` |
| 自研零依赖测试宿主 | `IRacingGamepadToolbox.Core.Tests` | GPL-3.0 | 反射发现 `[Fact]` 单元测试并输出详细耗时与退出码 | `IRacingGamepadToolbox.Core.Tests` |
