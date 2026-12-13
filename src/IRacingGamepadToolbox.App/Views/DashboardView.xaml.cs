using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Remapping;
using IRacingGamepadToolbox.Runtime;

namespace IRacingGamepadToolbox.App.Views;

public partial class DashboardView : UserControl
{
    private ToolboxRuntimeEngine? _engine;
    private bool _suppressRouteEvent;

    private static readonly (PreferredTriggerRoute Route, string Label)[] RouteItems =
    [
        (PreferredTriggerRoute.Auto, "自动侦测 · 根据已连接手柄自动匹配"),
        (PreferredTriggerRoute.DualSenseNativeHid, "DS5 · USB 或蓝牙直连时使用原生 HID"),
        (PreferredTriggerRoute.DsxUdp, "DS5 · 开启 DSX v3 映射虚拟手柄时使用 UDP"),
        (PreferredTriggerRoute.XboxOneAuto, "XBOX · 有线、2.4G 或蓝牙自动择优"),
        (PreferredTriggerRoute.XboxOneBluetoothHid, "XBOX · 有线、2.4G 或蓝牙使用原生 HID 0x03 后台直驱"),
        (PreferredTriggerRoute.XboxOneGameInput, "XBOX · 仅前台兼容备选使用 GameInput"),
        (PreferredTriggerRoute.XInputFallback, "XBOX / 通用 · 仅需机身双马达时使用 XInput")
    ];

    public DashboardView()
    {
        InitializeComponent();
        foreach (var item in RouteItems)
            RouteComboBox.Items.Add(item.Label);
    }

    public void Attach(ToolboxRuntimeEngine engine)
    {
        _engine = engine;
        SyncRouteCombo(engine.CurrentSettings.TriggerRoute);
        RefreshDriverCards();
    }

    public void UpdateSnapshot(RuntimeSnapshot snap)
    {
        LoopHzText.Text = $"输入 {snap.InputLoopHz:F0} Hz · 触觉 {snap.HapticsLoopHz:F0} Hz";

        var caps = snap.BackendCapabilities;
        BackendNameText.Text = snap.ActiveBackendName;
        CapabilityNoteText.Text = string.IsNullOrWhiteSpace(caps.CapabilityNote)
            ? "连接 DS5 或 XBOX 手柄后将自动识别硬件能力，并自动切换对应的力反馈参数。"
            : caps.CapabilityNote;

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
        AutoModeBadgeText.Text = isXboxMode ? "自动参数：XBOX" : "自动参数：DS5";

        SetBadge(CapBodyBadge, CapBodyText, caps.HasBodyMotors, "机身双马达");
        SetBadge(CapTrigVibBadge, CapTrigVibText, caps.HasTriggerRumble, "独立扳机振动");
        SetBadge(CapDampBadge, CapDampText, caps.HasAdaptiveResistance, "物理阻尼（仅DS5）");
        SetBadge(CapBgBadge, CapBgText, caps.SupportsBackgroundTriggerHaptics, "后台无焦点稳定");

        bool canDamp = snap.BackendConnected && caps.HasAdaptiveResistance;
        TestL2DampBtn.IsEnabled = canDamp;
        TestR2DampBtn.IsEnabled = canDamp;
        TestL2DampBtn.ToolTip = canDamp ? "测试 DualSense L2 渐进阻尼" : "当前硬件无自适应齿轮阻尼机构";
        TestR2DampBtn.ToolTip = canDamp ? "测试 DualSense R2 渐进阻尼" : "当前硬件无自适应齿轮阻尼机构";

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

        if (snap.RemapperActive)
        {
            string slotInfo = snap.VirtualXInputSlot >= 0 ? $" · XInput #{snap.VirtualXInputSlot}" : string.Empty;
            string cloakInfo = snap.HidHidePhysicalCloaked ? $" · 已自动隐藏 {snap.HidHideCloakedCount} 个物理接口" : string.Empty;
            RemapperRuntimeText.Text = $"虚拟重映射：运行中 · 虚拟 Xbox 360{slotInfo}{cloakInfo}";
            RemapperRuntimeText.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
        }
        else
        {
            RemapperRuntimeText.Text = $"虚拟重映射：{snap.RemapperStatusMessage}";
            RemapperRuntimeText.Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170));
        }

        if (snap.HidHideDetected)
        {
            string liveHidHide = snap.HidHidePhysicalCloaked
                ? $"HidHide 运行中 · 已自动隐藏 {snap.HidHideCloakedCount} 个物理手柄接口，仅本工具箱可见"
                : snap.HidHideSelfWhitelisted
                    ? "HidHide 已安装 · 白名单已就绪，开启虚拟重映射时自动隐藏物理手柄"
                    : "HidHide 已安装 · 开启虚拟重映射时将自动加入白名单并隐藏物理手柄";
            if (!string.Equals(HidHideStatusText.Text, liveHidHide, StringComparison.Ordinal))
                HidHideStatusText.Text = liveHidHide;
            ForceUnhideBtn.IsEnabled = snap.HidHidePhysicalCloaked || snap.HidHideCloakedCount > 0;
        }
    }

    public void SyncRouteCombo(PreferredTriggerRoute route)
    {
        _suppressRouteEvent = true;
        int idx = Array.FindIndex(RouteItems, x => x.Route == route);
        RouteComboBox.SelectedIndex = idx >= 0 ? idx : 0;
        _suppressRouteEvent = false;
    }

    private void RefreshDriverCards()
    {
        _engine?.RefreshDriverDiagnostics();
        bool vigem = ViGEmX360Sink.IsDriverInstalled();
        ViGEmStatusText.Text = vigem ? "ViGEmBus 虚拟手柄驱动：已安装" : "ViGEmBus 虚拟手柄驱动：未安装，仅力反馈模式不受影响";
        ViGEmStatusText.Foreground = new SolidColorBrush(vigem ? Color.FromRgb(52, 211, 153) : Color.FromRgb(251, 191, 36));

        var hh = HidHideManager.QueryStatus();
        HidHideStatusText.Text = hh.Summary;
        AddWhitelistBtn.IsEnabled = hh.IsInstalled && !hh.SelfWhitelisted;
        ForceUnhideBtn.IsEnabled = hh.IsInstalled && (hh.IsActive || hh.HiddenDeviceInstances.Count > 0);
    }

    private static string FormatXboxTriggerLabel(float impulse) =>
        impulse > 0.015f ? $"脉冲 {impulse * 100f:F0}%" : "静止";

    private static string FormatTriggerLabel(TriggerCommand cmd)
    {
        if (cmd.Vibration.Amplitude > 0.02f)
            return $"振动 {cmd.Vibration.Amplitude * 100f:F0}% · {cmd.Vibration.FrequencyHz:F0}Hz";
        if (cmd.Resistance.Mode != TriggerResistanceMode.Off && cmd.Resistance.EndStrength > 0.02f)
            return $"阻尼 {cmd.Resistance.EndStrength * 100f:F0}%";
        return "释放";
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

        var chosen = RouteItems[RouteComboBox.SelectedIndex].Route;
        _engine.UpdateSettingsHot(_engine.CurrentSettings with { TriggerRoute = chosen }, reconnectBackend: true);
    }

    private void ReconnectButton_Click(object sender, RoutedEventArgs e) => _engine?.RequestReconnectBackend();
    private void RefreshDriversBtn_Click(object sender, RoutedEventArgs e) => RefreshDriverCards();

    private void AddWhitelistBtn_Click(object sender, RoutedEventArgs e)
    {
        bool ok = HidHideManager.TryAddSelfToWhitelist(out string msg);
        WhitelistResultText.Text = msg;
        WhitelistResultText.Foreground = new SolidColorBrush(ok ? Color.FromRgb(52, 211, 153) : Color.FromRgb(251, 191, 36));
        RefreshDriverCards();
    }

    private void ForceUnhideBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null)
            return;
        bool ok = _engine.ForceRestoreHidHideVisibility(out string msg);
        WhitelistResultText.Text = msg;
        WhitelistResultText.Foreground = new SolidColorBrush(ok ? Color.FromRgb(52, 211, 153) : Color.FromRgb(251, 191, 36));
        RefreshDriverCards();
    }

    private void TestLeftGrip_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.LeftGrip);
    private void TestRightGrip_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.RightGrip);
    private void TestL2Damp_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.LeftTriggerDamping);
    private void TestL2Vib_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.LeftTriggerVibration);
    private void TestR2Damp_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.RightTriggerDamping);
    private void TestR2Vib_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.RightTriggerVibration);
}
