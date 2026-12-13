# iRacing 手柄工具箱 使用与配置指南 (v0.1)

> **iRacing 手柄工具箱** 是一款基于 **C# / .NET 8 + WPF** 从零洁净室原创打造的 iRacing 多手柄触觉与自定义摇杆曲线调校台。
> 100% 合规于 iRacing Sporting Code：**严禁且不包含任何自动反打 / 自动修方向闭环辅助**，全部摇杆曲线与车速敏感衰减均为纯手动输入调理。

---

## 一、快速上手（直接运行 v0.1 单文件成品）

从 GitHub Releases 下载 `iRacing-Gamepad-Toolbox_v0.1_win-x64.zip` 并解压，包含以下文件：
- **桌面图形化主程序（单文件）**：`IRacingGamepadToolbox.exe`
- **硬件与遥测诊断工具（单文件）**：`IRacingGamepadToolbox.Probe.exe`

首次双击启动 `IRacingGamepadToolbox.exe` 后：
1. 程序会自动在同目录生成 `iracing-gamepad-toolbox-config.json` 保存你的配置（可在「配置预设与设置」手动替换本地 `.ico` 托盘/窗口图标）。
2. 软件默认以 **「仅力反馈模式（不挂载虚拟手柄）」** 启动，且切换任意内置预设（包括 LMU 风格 / 极限竞速 8 风格）均**不会**私自挂载或断开虚拟手柄；如需启用自定义摇杆死区与 PCHIP 曲线，请在「摇杆与曲线调校」手动勾选「启用虚拟手柄重映射 (ViGEmBus)」。
3. 无需先打开 iRacing！在「总览与设备通道」最下方直接点击 **「🏁 左/右路肩交替（测左右独立）」** 或 **「🛑 重刹 ABS 弹脚」**，手握柄即可实时边震边调参。

---

## 二、多手柄连接与通道配置

### 1. PS5 DualSense / DualSense Edge（两种模式任选）
- **模式 A：原生 USB / 蓝牙 HID（推荐，不依赖 DSX）**
  - 在「总览与设备通道」选择 **自动侦测** 或 **PS5 DualSense 原生 HID**。
  - **USB 直连**：最低延迟，直接走 Report `0x02` 驱动机身双马达 + L2/R2 渐进阻尼与 1–40 Hz 变频振动。
  - **蓝牙直连**：自动执行 Feature Report `0x05` 握手并启用 78 字节 Report `0x31` + `0xA2` IEEE CRC-32（限频 $\le 40\text{ Hz}$），后台全功能稳定。
  - *注意*：若此前用 DSX v3 + HidHide 隐藏了物理 DS5，请先关闭 DSX 或点击「一键加入 HidHide 白名单」，让 iRacing 手柄工具箱看得到物理 DS5。
- **模式 B：DSX v3 UDP 协同模式（继续用 DSX 映射 Xbox 360 时选此项）**
  - 在 DSX v3 设置中开启 **UDP Incoming Server**（默认端口 `127.0.0.1:6969`）。
  - 在 iRacing 手柄工具箱「总览与设备通道」切换至 **PS5 DualSense · DSX v3 UDP 协同**。
  - 机身震动自动走 DSX 虚拟 XInput，L2/R2 自适应扳机走本地 UDP JSON，**完全不碰物理 HID，零抢占冲突**。

### 2. Xbox One / Xbox Series X|S（蓝牙 & 2.4G 无线接收器）
- **蓝牙连接（最推荐！后台 100% 稳定触发扳机）**
  - 直接将 Xbox One S / Series X|S 通过 Windows 蓝牙配对连接。
  - 工具箱自动命中 **Tier 1：Xbox 原生 HID Output Report `0x03`**，绕过 Windows 窗口焦点限制，在全屏游玩 iRacing 时 4 颗马达（左/右握把 + LT/RT 扳机脉冲）全部独立生效！
- **2.4G 微软无线接收器 / USB 有线（GIP 驱动 `xboxgip.sys`）**
  - 自动切换 **Tier 2：Microsoft GameInput (`GameInput.dll`)** 并启用后台访问策略。
  - **重要验证步骤**：微软系统级 `GameInputSvc` 在部分 Windows 版本上可能会限制后台无焦点进程的 GIP 震动。请先在 PowerShell 运行：
    ```powershell
    .\IRacingGamepadToolbox.Probe.exe --test-xbox-unfocused
    ```
    在 5 秒倒计时内点击桌面/记事本让窗口失焦，亲手感受左右扳机是否仍在震动；如果 2.4G 模式下被系统焦点策略拦截，建议改用**蓝牙连接**以获得 100% 稳定的后台扳机脉冲。
- **硬件能力说明**：Xbox One 扳机内部仅含偏心震动马达、无 DualSense 的齿轮阻力机构，因此「扳机振动与阻尼」页中的两张物理阻尼卡片会自动置灰并标注提示，所有振动效果均自动转为脉冲占空比驱动。

---

## 三、摇杆曲线重映射 + ViGEmBus + HidHide 防双重输入指南

如果你想把 **LMU 风格 / 极限竞速 8 风格 / 自定义多点 PCHIP 摇杆曲线** 真正作用于 iRacing：

1. **确认驱动**：在「总览与设备通道」确认 **ViGEmBus** 显示 `已安装 ✅`（若未安装，从 Nefarius 官方 GitHub 下载安装 ViGEmBus 与 HidHide）。
2. **防止双重输入（HidHide 白名单）**：
   - 在工具箱「总览与设备通道」点击 **「一键加入 HidHide 白名单」**（无需管理员权限，自动写入 `\\.\HidHide`）。
   - 打开 HidHide Configuration Client，在 Devices 页勾选隐藏你的物理手柄（DualSense 或 Xbox），使 iRacing **只能看到工具箱虚拟出来的 Xbox 360 手柄**，而工具箱自己因在白名单中可同时读取物理摇杆 + 写入物理扳机震动！
3. **开启重映射**：进入「摇杆与曲线调校」，勾选右上角 **「启用虚拟手柄重映射 (ViGEmBus)」**。
4. **iRacing 内校准**：进入 iRacing → Options → Drive → 重新校准 Steering / Throttle / Brake 轴，同时把 iRacing 内置的 `Force Feedback` 保持关闭或仅保留辅助提示，由 iRacing 手柄工具箱全权输出精准触觉。

---

## 四、三大核心预设与左右轮胎定位说明

| 预设名称 | 摇杆手感定位 | 力反馈与扳机特点 | 适用场景 |
| :--- | :--- | :--- | :--- |
| **iRacing 原生基准** | 1:1 纯线性、2% 死区、0% 车速衰减、零速率限幅 | 中性均衡 100% 母版 | 喜欢纯原汁原味、打算从零精调的基准模板 |
| **LMU 风格（耐力赛稳健细腻）** | 中心柔化 PCHIP 曲线 + 42% 车速敏感转向衰减 + 温和转向速率限幅 | 克制直道底噪、强路肩左右定位、清晰推头/甩尾与扎实刹车阻尼 | LMDh / LMP2 / GTE / 高速下压力耐力赛车 |
| **极限竞速 8 风格（Forza 跟手）** | 1.5% 极低死区 + 饱满微 S 顺滑曲线 + 26% 轻度车速阻尼 | 极低阈值渐进扳机脉冲（刚逼近抱死/打滑即弹指提醒）+ 顺滑 72% 机身震动 | 习惯 Forza 手柄跟手感与细腻扳机预警的玩家 |

另外预设库中还内置了 `GT3 / 带 ABS`、`Formula / 无 ABS`、`Oval / 纳斯卡`、`纯振动轻手模式`，开启 **「按 iRacing 车型自动切换预设」** 后，进赛道读取 Session YAML 即可自动匹配切换。

### 左右轮胎 / 路肩独立空间定位（机身震动调节页）
- **压路肩 / 悬架冲击**：直接读取 iRacing 四轮独立避震器速度（`LF/RF/LR/RRshockVel`），**左轮压路肩就左强右弱，右轮压路肩就右强左弱**（默认定位强度 `85%`）。
- **轮胎滑移 / 抱死左右偏置**：基于横向载荷转移与前轮避震高频颤动差估计左右偏置（默认 `65%`），并配备 **「左右马达感知均衡补偿」** 滑块，用来平衡手柄左握把重低频马达与右握把轻高频马达的体感响度差异。

---

## 五、命令行自测工具速查（`IRacingGamepadToolbox.Probe.exe`）

```powershell
# 1. 体检本机全部 DS5 / Xbox / XInput / ViGEmBus / HidHide / iRacing 状态
.\IRacingGamepadToolbox.Probe.exe --list

# 2. 原生 HID 测试 DualSense L2/R2 阻尼与振动
.\IRacingGamepadToolbox.Probe.exe --test-ds5-hid

# 3. 测试 DSX v3 UDP (127.0.0.1:6969)
.\IRacingGamepadToolbox.Probe.exe --test-dsx

# 4. 倒计时 5 秒切走窗口焦点，实测 Xbox One 后台 4 马达
.\IRacingGamepadToolbox.Probe.exe --test-xbox-unfocused

# 5. 验证 ViGEmBus 虚拟 Xbox 360 挂载与扫频
.\IRacingGamepadToolbox.Probe.exe --test-remapper

# 6. 打印离线左右路肩模拟输出电平
.\IRacingGamepadToolbox.Probe.exe --test-sim
```
