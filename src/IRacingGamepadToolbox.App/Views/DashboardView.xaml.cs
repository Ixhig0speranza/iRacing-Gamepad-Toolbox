using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IRacingGamepadToolbox.App.Services;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Remapping;
using IRacingGamepadToolbox.Runtime;

namespace IRacingGamepadToolbox.App.Views;

public partial class DashboardView : UserControl
{
    private ToolboxRuntimeEngine? _engine;
    private bool _suppressRouteEvent;
    private RuntimeSnapshot _lastSnapshot = RuntimeSnapshot.Empty;

    private static readonly PreferredTriggerRoute[] RouteOrder =
    [
        PreferredTriggerRoute.Auto,
        PreferredTriggerRoute.DualSenseNativeHid,
        PreferredTriggerRoute.DsxUdp,
        PreferredTriggerRoute.XboxOneNative,
        PreferredTriggerRoute.XInputFallback
    ];

    public DashboardView()
    {
        InitializeComponent();
        PopulateRouteCombo(PreferredTriggerRoute.Auto);
    }

    public void Attach(ToolboxRuntimeEngine engine)
    {
        _engine = engine;
        PopulateRouteCombo(engine.CurrentSettings.TriggerRoute);
        ApplyLanguage();
    }

    public void ApplyLanguage()
    {
        ConnectionSectionTitle.Text = Loc.T("手柄连接", "Controller Connection");
        ConnModePrefixRun.Text = Loc.T("连接方式：", "Connection: ");
        HapticsSupportPrefixRun.Text = Loc.T("支持震动：", "Haptics: ");
        RouteLabelText.Text = Loc.T("连接通道", "Route");
        ReconnectBtn.Content = Loc.T("重连手柄", "Reconnect");

        SetupGuideTitle.Text = Loc.T("配置教程", "Setup Guide");
        XboxGuideHeader.Text = Loc.T("Xbox 配置", "Xbox Setup");
        XboxGuideBody.Text = Loc.T(
            "支持蓝牙、2.4G 与有线连接，选择「Xbox One」通道即可。",
            "Supports Bluetooth, 2.4G, and wired connections via Xbox One route.");
        WiredGuideHeader.Text = Loc.T("DS5 / DSE 有线配置", "DS5 / DSE Wired Setup");
        WiredGuideBody.Text = Loc.T(
            "直连后选择「DS5/DSE 有线连接」。打开 Windows 控制面板「声音 → 播放」，找到 DualSense Wireless Controller，在「属性 → 高级 / 增强」关闭所有音频增强和空间音效，并在「配置」中确认为 4 声道。",
            "Select DS5/DSE Wired. Open Windows Control Panel > Sound > Playback, select DualSense Wireless Controller, disable all audio enhancements and spatial sound under Properties, and confirm 4-channel Quadraphonic under Configure.");
        WirelessGuideHeader.Text = Loc.T("DS5 / DSE 无线配置 · 需使用 DSX", "DS5 / DSE Wireless Setup · Requires DSX");
        WirelessGuideBody.Text = Loc.T(
            "启动 DSX，开启 UDP 传入端口 6969，将 DSX 模拟模式设置为原生模式，再在此选择「DS5/DSE 无线连接」。",
            "Launch DSX, enable UDP incoming port 6969, set DSX emulation to Native mode, then select DS5/DSE Wireless here.");
        InGameGuideTip.Text = Loc.T(
            "提示：游玩 iRacing 时请关闭 Steam 输入。",
            "Tip: Disable Steam Input for iRacing.");

        RemappingSectionTitle.Text = Loc.T("手柄重映射", "Controller Remapping");
        AddWhitelistBtn.Content = Loc.T("加入白名单", "Add Whitelist");
        ForceUnhideBtn.Content = Loc.T("恢复手柄可见", "Restore Visibility");
        RefreshDriversBtn.Content = Loc.T("刷新驱动", "Refresh Drivers");

        RemapGuideTitle.Text = Loc.T("重映射说明", "Remapping Guide");
        RemapGuideLine1.Text = Loc.T(
            "• 为什么需要驱动：为遵守 iRacing 反作弊规则（不注入游戏），软件无法直接改写物理手柄原始输入；需由 ViGEmBus 生成虚拟 Xbox 360 手柄传递改后的死区与曲线，并由 HidHide 自动对游戏隐藏物理手柄，防止游戏直读原始摇杆。",
            "• Why drivers are needed: To stay 100% compliant with iRacing anti-cheat (zero game injection), the app cannot modify raw physical controller data directly. ViGEmBus exposes a virtual Xbox 360 controller carrying your custom deadzones and curves, while HidHide hides the physical controller from iRacing to prevent double input.");
        RemapGuideLine2.Text = Loc.T(
            "• 不开重映射（仅力反馈模式）：无需安装任何驱动，DS5 / Xbox One / 通用Xinput 的全部力反馈功能（扳机振动、物理阻尼、机身震动、左右轮胎独立定位、预设切换）照常 100% 实时生效，仅「摇杆/扳机调校」不生效。",
            "• Remapping Off (FFB-Only Mode): No drivers required. All haptics for DS5 / Xbox One / Generic XInput (trigger rumble, DS5 adaptive damping, 10-channel body rumble, left/right tire slip separation, presets) work 100% in real time; only Stick / Trigger Tuning is inactive.");
        RemapGuideLine3.Text = Loc.T(
            "• 开启重映射（完整调校模式）：安装 ViGEmBus 与 HidHide 后在「摇杆/扳机调校」开启，自定义死区、PCHIP 曲线与转向输出上限即刻生效，且物理手柄原生四马达力反馈与自适应扳机依然完整保留；关闭或退出时自动恢复物理手柄可见。",
            "• Remapping On (Full Tuning Mode): Install ViGEmBus & HidHide, then enable remapping in Stick / Trigger Tuning. Custom deadzones, PCHIP curves, and steering output caps take effect while native 4-motor trigger & grip haptics remain intact. Closing the app automatically restores physical controller visibility.");

        ChannelTestTitle.Text = Loc.T("通道测试", "Channel Test");
        ChannelTestSubtitle.Text = Loc.T("点击测试各通道马达", "Click to test each motor");
        TestLeftGripBtn.Content = Loc.T("左握把震动", "Left Grip");
        TestRightGripBtn.Content = Loc.T("右握把震动", "Right Grip");
        TestL2DampBtn.Content = Loc.T("L2 阻尼（仅DS5）", "L2 Damp (DS5 Only)");
        TestL2VibBtn.Content = Loc.T("L2 / LT 振动", "L2 / LT Rumble");
        TestR2VibBtn.Content = Loc.T("R2 / RT 振动", "R2 / RT Rumble");
        TestR2DampBtn.Content = Loc.T("R2 阻尼（仅DS5）", "R2 Damp (DS5 Only)");

        OutputLevelsTitle.Text = Loc.T("输出电平", "Output Levels");
        MeterLeftGripLabel.Text = Loc.T("左握把", "Left Grip");
        MeterRightGripLabel.Text = Loc.T("右握把", "Right Grip");
        MeterL2Label.Text = Loc.T("L2 / LT 刹车", "L2 / LT Brake");
        MeterR2Label.Text = Loc.T("R2 / RT 油门", "R2 / RT Throttle");

        var currentRoute = _engine?.CurrentSettings.TriggerRoute ?? PreferredTriggerRoute.Auto;
        PopulateRouteCombo(currentRoute);
        RefreshDriverCards();
        UpdateSnapshot(_lastSnapshot);
    }

    public void UpdateSnapshot(RuntimeSnapshot snap)
    {
        _lastSnapshot = snap;
        LoopHzText.Text = Loc.T(
            $"输入 {snap.InputLoopHz:F0} Hz · 触觉 {snap.HapticsLoopHz:F0} Hz",
            $"Input {snap.InputLoopHz:F0} Hz · Haptics {snap.HapticsLoopHz:F0} Hz");

        var caps = snap.BackendCapabilities;
        BackendNameText.Text = Loc.FormatBackendName(snap.ActiveBackendName, caps, snap.BackendConnected);
        var (connMode, hapticsSupport) = Loc.FormatConnectionDetails(caps, snap.BackendConnected);
        ConnModeValueRun.Text = connMode;
        HapticsSupportValueRun.Text = hapticsSupport;

        bool isXboxMode = snap.ActiveParameterFamily == ControllerFamily.XboxOne;
        string maskKey = isXboxMode ? "XboxIconMaskBrush" : "DualSenseIconMaskBrush";
        if (TryFindResource(maskKey) is Brush maskBrush)
            ControllerFamilyIcon.OpacityMask = maskBrush;
        if (TryFindResource(isXboxMode ? "AccentGreenBrush" : "AccentCyanBrush") is Brush tintBrush)
        {
            ControllerFamilyIcon.Fill = tintBrush;
            BackendNameText.Foreground = tintBrush;
            AutoModeBadgeText.Foreground = tintBrush;
        }

        AutoModeBadge.Background = new SolidColorBrush(isXboxMode ? Color.FromRgb(12, 34, 24) : Color.FromRgb(13, 38, 46));
        AutoModeBadge.BorderBrush = new SolidColorBrush(isXboxMode ? Color.FromRgb(29, 98, 67) : Color.FromRgb(28, 90, 107));
        AutoModeBadgeText.Text = isXboxMode
            ? Loc.T("自动参数：XBOX", "Auto Mode: XBOX")
            : Loc.T("自动参数：DS5", "Auto Mode: DS5");

        SetBadge(CapBodyBadge, CapBodyText, caps.HasBodyMotors, Loc.T("机身双马达", "Dual Grips"));
        SetBadge(CapTrigVibBadge, CapTrigVibText, caps.HasTriggerRumble, Loc.T("扳机振动", "Trigger Rumble"));
        SetBadge(CapDampBadge, CapDampText, caps.HasAdaptiveResistance, Loc.T("物理阻尼（仅DS5）", "Trigger Damping (DS5 Only)"));
        SetBadge(CapBgBadge, CapBgText, caps.SupportsBackgroundTriggerHaptics, Loc.T("后台稳定", "Background Safe"));

        bool canDamp = snap.BackendConnected && caps.HasAdaptiveResistance;
        TestL2DampBtn.IsEnabled = canDamp;
        TestR2DampBtn.IsEnabled = canDamp;
        TestL2DampBtn.ToolTip = canDamp
            ? Loc.T("测试 DualSense L2 渐进阻尼", "Test DualSense L2 progressive damping")
            : Loc.T("当前硬件无自适应齿轮阻尼机构", "Current controller has no adaptive trigger gears");
        TestR2DampBtn.ToolTip = canDamp
            ? Loc.T("测试 DualSense R2 渐进阻尼", "Test DualSense R2 progressive damping")
            : Loc.T("当前硬件无自适应齿轮阻尼机构", "Current controller has no adaptive trigger gears");

        float lg = snap.OutputFrame.BodyLowMotor * 100f;
        float rg = snap.OutputFrame.BodyHighMotor * 100f;
        bool isXboxRoute = caps.Family == ControllerFamily.XboxOne;
        float l2 = isXboxRoute && snap.OutputFrame.LeftTriggerImpulse >= 0f
            ? snap.OutputFrame.LeftTriggerImpulse * 100f
            : Math.Max(snap.OutputFrame.LeftTrigger.Vibration.Amplitude, snap.OutputFrame.LeftTrigger.Resistance.EndStrength) * 100f;
        float r2 = isXboxRoute && snap.OutputFrame.RightTriggerImpulse >= 0f
            ? snap.OutputFrame.RightTriggerImpulse * 100f
            : Math.Max(snap.OutputFrame.RightTrigger.Vibration.Amplitude, snap.OutputFrame.RightTrigger.Resistance.EndStrength) * 100f;

        MeterLeftGripBar.Value = lg;
        MeterLeftGripVal.Text = $"{lg:F0}%";
        MeterRightGripBar.Value = rg;
        MeterRightGripVal.Text = $"{rg:F0}%";
        MeterL2Bar.Value = l2;
        MeterL2Val.Text = isXboxRoute
            ? FormatXboxTriggerLabel(snap.OutputFrame.LeftTriggerImpulse)
            : FormatTriggerLabel(snap.OutputFrame.LeftTrigger);
        MeterR2Bar.Value = r2;
        MeterR2Val.Text = isXboxRoute
            ? FormatXboxTriggerLabel(snap.OutputFrame.RightTriggerImpulse)
            : FormatTriggerLabel(snap.OutputFrame.RightTrigger);

        RemapperRuntimeText.Text = Loc.FormatRemapperStatus(snap);
        RemapperRuntimeText.Foreground = new SolidColorBrush(snap.RemapperActive
            ? Color.FromRgb(52, 211, 153)
            : Color.FromRgb(161, 161, 170));

        if (snap.HidHideDetected)
        {
            string liveHidHide = snap.HidHidePhysicalCloaked
                ? Loc.T(
                    $"HidHide 运行中 · 已自动隐藏 {snap.HidHideCloakedCount} 个物理手柄接口，仅本工具箱可见",
                    $"HidHide Active · {snap.HidHideCloakedCount} physical controller interfaces hidden from games")
                : snap.HidHideSelfWhitelisted
                    ? Loc.T(
                        "HidHide 已安装 · 白名单已就绪，开启虚拟重映射时自动隐藏物理手柄",
                        "HidHide Installed · Whitelisted and ready to auto-hide physical controllers on remapping")
                    : Loc.T(
                        "HidHide 已安装 · 开启虚拟重映射时将自动加入白名单并隐藏物理手柄",
                        "HidHide Installed · Will auto-whitelist and cloak physical controllers when remapping starts");
            if (!string.Equals(HidHideStatusText.Text, liveHidHide, StringComparison.Ordinal))
                HidHideStatusText.Text = liveHidHide;
            ForceUnhideBtn.IsEnabled = snap.HidHidePhysicalCloaked || snap.HidHideCloakedCount > 0;
        }
    }

    public void SyncRouteCombo(PreferredTriggerRoute route)
    {
        _suppressRouteEvent = true;
        int idx = Array.IndexOf(RouteOrder, route);
        RouteComboBox.SelectedIndex = idx >= 0 ? idx : 0;
        _suppressRouteEvent = false;
    }

    private void PopulateRouteCombo(PreferredTriggerRoute selectedRoute)
    {
        _suppressRouteEvent = true;
        RouteComboBox.Items.Clear();
        RouteComboBox.Items.Add(Loc.T("自动侦测", "Auto Detect"));
        RouteComboBox.Items.Add(Loc.T("DS5/DSE 有线连接", "DS5/DSE Wired"));
        RouteComboBox.Items.Add(Loc.T("DS5/DSE 无线连接", "DS5/DSE Wireless"));
        RouteComboBox.Items.Add("Xbox One");
        RouteComboBox.Items.Add(Loc.T("通用Xinput", "Generic XInput"));
        int idx = Array.IndexOf(RouteOrder, selectedRoute);
        RouteComboBox.SelectedIndex = idx >= 0 ? idx : 0;
        _suppressRouteEvent = false;
    }

    private void RefreshDriverCards()
    {
        _engine?.RefreshDriverDiagnostics();
        bool vigem = ViGEmX360Sink.IsDriverInstalled();
        ViGEmStatusText.Text = vigem
            ? Loc.T("ViGEmBus 虚拟手柄驱动：已安装", "ViGEmBus Driver: Installed")
            : Loc.T("ViGEmBus 虚拟手柄驱动：未安装，仅力反馈模式不受影响", "ViGEmBus Driver: Not installed (FFB-only mode unaffected)");
        ViGEmStatusText.Foreground = new SolidColorBrush(vigem ? Color.FromRgb(52, 211, 153) : Color.FromRgb(251, 191, 36));

        var hh = HidHideManager.QueryStatus();
        HidHideStatusText.Text = FormatHidHideSummary(hh);
        AddWhitelistBtn.IsEnabled = hh.IsInstalled && !hh.SelfWhitelisted;
        ForceUnhideBtn.IsEnabled = hh.IsInstalled && (hh.IsActive || hh.HiddenDeviceInstances.Count > 0);
    }

    private static string FormatHidHideSummary(HidHideStatus hh)
    {
        if (!Loc.IsEnglish)
            return hh.Summary;

        if (!hh.IsInstalled)
            return "HidHide: Not installed (optional for FFB-only; recommended when remapping is enabled)";
        if (hh.IsActive && hh.SelfWhitelisted && hh.HiddenDeviceInstances.Count > 0)
            return $"HidHide Active · {hh.HiddenDeviceInstances.Count} physical controller interfaces hidden";
        if (hh.SelfWhitelisted)
            return "HidHide Installed · App whitelisted, ready to cloak physical controllers";
        return "HidHide Installed · Click Add Whitelist or enable remapping to auto-configure";
    }

    private static string FormatXboxTriggerLabel(float impulse) =>
        impulse > 0.015f
            ? Loc.T($"脉冲 {impulse * 100f:F0}%", $"Pulse {impulse * 100f:F0}%")
            : Loc.T("静止", "Idle");

    private static string FormatTriggerLabel(TriggerCommand cmd)
    {
        if (cmd.Vibration.Amplitude > 0.02f)
            return Loc.T(
                $"振动 {cmd.Vibration.Amplitude * 100f:F0}% · {cmd.Vibration.FrequencyHz:F0}Hz",
                $"Vib {cmd.Vibration.Amplitude * 100f:F0}% · {cmd.Vibration.FrequencyHz:F0}Hz");
        if (cmd.Resistance.Mode != TriggerResistanceMode.Off && cmd.Resistance.EndStrength > 0.02f)
            return Loc.T(
                $"阻尼 {cmd.Resistance.EndStrength * 100f:F0}%",
                $"Damp {cmd.Resistance.EndStrength * 100f:F0}%");
        return Loc.T("释放", "Released");
    }

    private static void SetBadge(Border badge, TextBlock text, bool active, string label)
    {
        badge.Background = new SolidColorBrush(active ? Color.FromRgb(12, 34, 24) : Color.FromRgb(22, 22, 27));
        badge.BorderBrush = new SolidColorBrush(active ? Color.FromRgb(30, 96, 67) : Color.FromRgb(42, 42, 52));
        text.Foreground = new SolidColorBrush(active ? Color.FromRgb(52, 211, 153) : Color.FromRgb(138, 138, 152));
        text.Text = active ? $"✓ {label}" : $"✕ {label}";
    }

    private void RouteComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressRouteEvent || _engine is null || RouteComboBox.SelectedIndex < 0)
            return;

        var chosen = RouteOrder[RouteComboBox.SelectedIndex];
        _engine.UpdateSettingsHot(_engine.CurrentSettings with { TriggerRoute = chosen }, reconnectBackend: true);
    }

    private void ReconnectButton_Click(object sender, RoutedEventArgs e) => _engine?.RequestReconnectBackend();
    private void RefreshDriversBtn_Click(object sender, RoutedEventArgs e) => RefreshDriverCards();

    private void AddWhitelistBtn_Click(object sender, RoutedEventArgs e)
    {
        bool ok = HidHideManager.TryAddSelfToWhitelist(out string msg);
        WhitelistResultText.Text = Loc.IsEnglish
            ? (ok ? "Added app to HidHide whitelist." : $"Failed to add HidHide whitelist: {msg}")
            : msg;
        WhitelistResultText.Foreground = new SolidColorBrush(ok ? Color.FromRgb(52, 211, 153) : Color.FromRgb(251, 191, 36));
        RefreshDriverCards();
    }

    private void ForceUnhideBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null)
            return;
        bool ok = _engine.ForceRestoreHidHideVisibility(out string msg);
        WhitelistResultText.Text = Loc.IsEnglish
            ? (ok ? "Cleared HidHide cloak list; physical controllers are visible again." : $"Failed to restore HidHide: {msg}")
            : msg;
        WhitelistResultText.Foreground = new SolidColorBrush(ok ? Color.FromRgb(52, 211, 153) : Color.FromRgb(251, 191, 36));
        RefreshDriverCards();
    }

    private void TestLeftGrip_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.LeftGrip);
    private void TestRightGrip_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.RightGrip);
    private void TestL2Damp_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.LeftTriggerDamping, 3.0f);
    private void TestL2Vib_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.LeftTriggerVibration);
    private void TestR2Damp_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.RightTriggerDamping, 3.0f);
    private void TestR2Vib_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.RightTriggerVibration);
}
