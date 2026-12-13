# iRacing 手柄工具箱 使用与配置指南 (v0.3)

> **iRacing 手柄工具箱** 是一款基于 **C# / .NET 8 + WPF** 从零洁净室原创打造的 iRacing 多手柄触觉与自定义摇杆曲线调校台。
> 100% 合规于 iRacing Sporting Code：**严禁且不包含任何自动反打 / 自动修方向闭环辅助**，全部摇杆曲线与车速敏感衰减均为纯手动输入调理。

---

## 一、快速上手（直接运行 v0.3 单文件绿色版）

从 GitHub Releases 下载 `iRacing-Gamepad-Toolbox_v0.3_win-x64.zip` 并解压，包含以下文件：
- **桌面图形化主程序（单文件）**：`IRacingGamepadToolbox.exe`
- **硬件与遥测诊断工具（单文件）**：`IRacingGamepadToolbox.Probe.exe`

首次双击启动 `IRacingGamepadToolbox.exe` 后：
1. 程序会自动在同目录生成 `iracing-gamepad-toolbox-config.json` 保存你的配置与预设。
2. 软件默认以 **「仅力反馈模式（不挂载虚拟手柄）」** 启动，切换任意内置预设均**不会**私自挂载或断开虚拟手柄；如需启用自定义摇杆死区与 PCHIP 曲线，请在「摇杆与曲线调校」手动勾选 **「启用虚拟手柄重映射」**。
3. 在「总览与设备通道」的 **「一键硬件通道自检」** 中，点击任意测试按钮即可立即验证左/右握把与左/右扳机输出，同时在底部实时观察四通道电平条。

---

## 二、多手柄连接与自动参数切换

在「总览与设备通道 → 连接通道」中可直接保持 **「自动侦测 · 根据已连接手柄自动匹配」**，也可按实际连接条件手动指定：

### 1. PS5 DualSense / DualSense Edge
- **`DS5 · USB 或蓝牙直连时使用原生 HID`**（推荐，不依赖 DSX）：
  - **USB 直连**：最低延迟，直接走 Report `0x02` 驱动机身双马达 + L2/R2 渐进阻尼与 4–40 Hz 变频振动。
  - **蓝牙直连**：自动执行 Feature Report `0x05` 握手并启用 78 字节 Report `0x31` + `0xA2` IEEE CRC-32（限频 $\le 40\text{ Hz}$），后台全功能稳定。
  - *注意*：若此前用 DSX v3 + HidHide 隐藏了物理 DS5，请先关闭 DSX 或在总览页点击「一键加入 HidHide 白名单」。
- **`DS5 · 开启 DSX v3 映射虚拟手柄时使用 UDP`**：
  - 在 DSX v3 设置中确认 **传入 UDP（Incoming UDP）** 已开启且端口为 `6969`（本地 `127.0.0.1`）。
  - 机身震动走虚拟 XInput，L2/R2 自适应扳机走本地 UDP JSON，完全不抢占物理 HID。

### 2. Xbox One / Xbox Series X|S 与兼容 GIP 手柄
- **`XBOX · 有线、2.4G 或蓝牙自动择优`**（推荐）：
  - **有线 / 2.4G / 蓝牙原生 HID（`XBOX · 有线、2.4G 或蓝牙使用原生 HID 0x03 后台直驱`）**：通过 Windows `xinputhid` (`PID 0x02FF`) 与蓝牙 HID 直发 9 字节 Output Report `0x03`，彻底绕过 Windows 前台焦点限制，全屏游玩 iRacing 时左/右握把与 LT/RT 扳机四马达 100% 后台稳定触发。
  - **GameInput 备选（`XBOX · 仅前台兼容备选使用 GameInput`）**：经 Microsoft `GameInput.dll` 驱动四马达，作为特殊环境备选通道。
  - **建议设置**：请关闭 iRacing 游戏内置的手柄震动/力反馈选项，避免游戏本身发送的指令覆盖本工具的扳机脉冲；如果希望 ABS 纯粹震在左扳机、不带动握把，可在「手柄机身震动」中将「刹车抱死 / ABS 联动」调低或关闭。

### 3. 自动参数切换机制
- 检测到 **DS5** 时：自动加载当前预设下的 DS5 参数，显示「纯振动模式（仅DS5）」、「峰值频率」以及两张「（仅DS5）」物理阻尼卡片。
- 检测到 **XBOX** 时：自动切换为当前预设下的 XBOX 脉冲参数（硬门控 ABS/TC 弹脚脉冲、满幅换挡顿挫与渐进踏板载荷映射），自动隐藏仅 DS5 有效的频率与物理阻尼选项；你在两类手柄下调节的参数各自独立保存，插拔换手柄时自动恢复、互不干扰。

---

## 三、摇杆曲线重映射 + ViGEmBus + HidHide 防双重输入指南

如果你想把 **前顶摇杆转向 / LMU 风格 / 极限竞速 8 风格 / 自定义多点 PCHIP 摇杆曲线** 真正作用于 iRacing：

1. **确认驱动**：在「总览与设备通道」确认 **ViGEmBus** 显示 `已安装`（若未安装，从 Nefarius 官方 GitHub 下载安装 ViGEmBus 与 HidHide）。
2. **防止双重输入（HidHide 白名单）**：
   - 在总览页点击 **「一键加入 HidHide 白名单」**（自动写入 `\\.\HidHide`）。
   - 打开 HidHide Configuration Client，在 Devices 页勾选隐藏你的物理手柄，使 iRacing **只能看到工具箱虚拟出来的 Xbox 360 手柄**，而工具箱自己同时拥有读取物理摇杆 + 写入物理扳机震动的双权限。
3. **开启重映射**：进入「摇杆与曲线调校」，勾选右上角 **「启用虚拟手柄重映射」**（未勾选时摇杆与曲线编辑区会自动置灰锁定，避免误以为调节已生效）。
4. **iRacing 内校准与自定义最大转向角**：
   - 先保持「最大转向输出上限」为 `100%`，进入 iRacing → Options → Drive → 重新校准 Steering / Throttle / Brake 轴，并关闭 iRacing 内置手柄震动。
   - 校准完成后，如需限制推摇杆到底的最大方向盘角度（例如从单边 180° 限制到 90° 或 108°），在「摇杆与曲线调校」中将 **「最大转向输出上限」** 调至 `50%`、`60%` 或直接拖动左侧曲线最右端黄点即可，全程保留 100% 摇杆物理行程精度且绝不超出上限。

---

## 四、内置预设与左右轮胎定位说明

| 预设名称 | 摇杆手感定位 | 力反馈与扳机特点 | 适用场景 |
| :--- | :--- | :--- | :--- |
| **iRacing 原生基准** | 1:1 纯线性、2% 死区、0% 车速衰减 | 中性均衡 100% 母版 | 喜欢纯原味、从零自由微调 |
| **前顶摇杆转向** | 轴向独立死区 + 7 点前顶贴边专用 PCHIP 曲线 + 42% 车速敏感衰减 | 前顶贴边画圆转向顺滑不突变，70–100% 顺滑衔接满舵，完整四马达反馈 | 左摇杆前顶推边精细转向玩家 |
| **LMU 风格** | 中心柔化 PCHIP 曲线 + 42% 车速敏感衰减 + 温和速率限幅 | 强路肩左右定位、清晰推头/甩尾与扎实刹车阻尼 | LMDh / LMP2 / GTE 耐力赛车 |
| **极限竞速 8 风格** | 1.5% 极低死区 + 微 S 跟手曲线 + 26% 轻度车速阻尼 | 低阈值渐进扳机脉冲与顺滑左右路肩体感 | 习惯 Forza 跟手感的玩家 |

此外还内置 `GT3 / 带 ABS 专用`、`Formula / 无 ABS 专用`、`Oval / 纳斯卡专用`、`纯振动轻手模式`，开启 **「按 iRacing 车型自动切换匹配预设」** 后，进入赛道即可按车型自动匹配。

### 左右轮胎 / 路肩独立空间定位（手柄机身震动页）
- **压路肩 / 悬架冲击**：读取 iRacing 360 Hz 四轮避震器速度，左轮压路肩左强右弱、右轮压路肩右强左弱。
- **轮胎滑移 / 抱死左右偏置**：结合横向载荷转移分离左右握把震动，并提供 **「左右马达感知均衡补偿」** 平衡左低频与右高频马达响度差。

---

## 五、命令行自测工具速查（`IRacingGamepadToolbox.Probe.exe`）

```powershell
# 1. 体检本机全部 DS5 / Xbox / GameInput / XInput / ViGEmBus / HidHide / iRacing 状态
.\IRacingGamepadToolbox.Probe.exe --list

# 2. 原生 HID 测试 DualSense L2/R2 阻尼与振动
.\IRacingGamepadToolbox.Probe.exe --test-ds5-hid

# 3. 测试 DSX v3 UDP (127.0.0.1:6969)
.\IRacingGamepadToolbox.Probe.exe --test-dsx

# 4. 前台 + 5 秒失焦两步实测 Xbox One 后台 4 马达
.\IRacingGamepadToolbox.Probe.exe --test-xbox-unfocused

# 5. 验证 ViGEmBus 虚拟 Xbox 360 挂载与扫频
.\IRacingGamepadToolbox.Probe.exe --test-remapper

# 6. 打印 15 工况物理动力学与 XBOX 扳机脉冲诊断表
.\IRacingGamepadToolbox.Probe.exe --diag-physics
```
