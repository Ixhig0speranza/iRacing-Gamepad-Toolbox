using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Remapping;
using IRacingGamepadToolbox.Runtime;
using IRacingGamepadToolbox.Telemetry;

namespace IRacingGamepadToolbox.App.Views;

public partial class DashboardView : UserControl
{
    private ToolboxRuntimeEngine? _engine;
    private bool _suppressRouteEvent;

    private static readonly (PreferredTriggerRoute Route, string Label)[] RouteItems =
    [
        (PreferredTriggerRoute.Auto, "自动侦测"),
        (PreferredTriggerRoute.DualSenseNativeHid, "PS5 DualSense 原生 HID"),
        (PreferredTriggerRoute.DsxUdp, "PS5 DualSense · DSX v3 UDP 协同"),
        (PreferredTriggerRoute.XboxOneAuto, "Xbox One / Series 蓝牙原生 HID"),
        (PreferredTriggerRoute.XboxOneGameInput, "Xbox One 2.4G / USB 实验性 GameInput"),
        (PreferredTriggerRoute.XInputFallback, "通用 XInput 降级")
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
        // Telemetry card
        bool connected = snap.TelemetryConnected;
        TelemetryStatusText.Text = connected ? snap.TelemetrySourceName : "等待 iRacing 连接";
        TelemetryStatusPill.Background = new SolidColorBrush(connected ? Color.FromRgb(22, 66, 48) : Color.FromRgb(38, 49, 68));
        TelemetryStatusText.Foreground = new SolidColorBrush(connected ? Color.FromRgb(46, 213, 115) : Color.FromRgb(148, 163, 184));

        if (connected)
        {
            string car = string.IsNullOrWhiteSpace(snap.Session.CarScreenName) ? snap.Session.CarPath : snap.Session.CarScreenName;
            string track = string.IsNullOrWhiteSpace(snap.Session.TrackDisplayName) ? "未知赛道" : snap.Session.TrackDisplayName;
            CarTrackText.Text = $"{car}  @  {track}";
            SpeedValueText.Text = $"{snap.Telemetry.SpeedKph:F0} km/h";
            GearValueText.Text = snap.Telemetry.Gear switch { < 0 => "R", 0 => "N", int g => g.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            RpmValueText.Text = $"{snap.Telemetry.Rpm:F0}";
        }
        else
        {
            CarTrackText.Text = "尚未进入赛道，可在下方启动离线模拟赛道调参";
            SpeedValueText.Text = "0 km/h";
            GearValueText.Text = "N";
            RpmValueText.Text = "0";
        }

        LoopHzText.Text = $"{snap.InputLoopHz:F0} / {snap.HapticsLoopHz:F0} Hz";

        // Controller & capabilities card
        var caps = snap.BackendCapabilities;
        BackendNameText.Text = snap.ActiveBackendName;
        CapabilityNoteText.Text = string.IsNullOrWhiteSpace(caps.CapabilityNote)
            ? "连接 DualSense（USB/蓝牙/DSX）或 Xbox One（蓝牙/2.4G）后将自动识别能力。"
            : caps.CapabilityNote;
        BatteryText.Text = caps.BatteryPercent.HasValue ? $"电量: {caps.BatteryPercent}%" : "电量: 有线/未知";

        string iconKey = caps.Family == ControllerFamily.XboxOne || caps.Family == ControllerFamily.GenericXInput
            ? "XboxIconGeometry"
            : "DualSenseIconGeometry";
        if (TryFindResource(iconKey) is Geometry geo)
            ControllerFamilyPath.Data = geo;

        SetBadge(CapBodyBadge, CapBodyText, caps.HasBodyMotors, "机身双马达");
        SetBadge(CapTrigVibBadge, CapTrigVibText, caps.HasTriggerRumble, "独立扳机振动");
        SetBadge(CapDampBadge, CapDampText, caps.HasAdaptiveResistance, "物理阻尼（仅DS5）");
        SetBadge(CapBgBadge, CapBgText, caps.SupportsBackgroundTriggerHaptics, "后台无焦点稳定");

        // Disable DS5-only damping self-test buttons honestly when hardware has no adaptive gears
        bool canDamp = snap.BackendConnected && caps.HasAdaptiveResistance;
        TestL2DampBtn.IsEnabled = canDamp;
        TestR2DampBtn.IsEnabled = canDamp;
        TestL2DampBtn.ToolTip = canDamp ? "测试 DualSense L2 渐进阻尼" : "当前硬件无自适应齿轮阻尼机构（Xbox One 仅支持扳机振动）";
        TestR2DampBtn.ToolTip = canDamp ? "测试 DualSense R2 渐进阻尼" : "当前硬件无自适应齿轮阻尼机构（Xbox One 仅支持扳机振动）";

        // Live 4-channel meters
        float lg = snap.OutputFrame.BodyLowMotor * 100f;
        float rg = snap.OutputFrame.BodyHighMotor * 100f;
        float l2 = Math.Max(snap.OutputFrame.LeftTrigger.Vibration.Amplitude, snap.OutputFrame.LeftTrigger.Resistance.EndStrength) * 100f;
        float r2 = Math.Max(snap.OutputFrame.RightTrigger.Vibration.Amplitude, snap.OutputFrame.RightTrigger.Resistance.EndStrength) * 100f;

        MeterLeftGripBar.Value = lg;
        MeterLeftGripVal.Text = $"{lg:F0}%";
        MeterRightGripBar.Value = rg;
        MeterRightGripVal.Text = $"{rg:F0}%";
        MeterL2Bar.Value = l2;
        MeterL2Val.Text = FormatTriggerLabel(snap.OutputFrame.LeftTrigger);
        MeterR2Bar.Value = r2;
        MeterR2Val.Text = FormatTriggerLabel(snap.OutputFrame.RightTrigger);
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
        ViGEmStatusText.Text = vigem ? "ViGEmBus 虚拟手柄驱动: 已安装 ✅" : "ViGEmBus 虚拟手柄驱动: 未安装，仅力反馈模式不受影响";
        ViGEmStatusText.Foreground = new SolidColorBrush(vigem ? Color.FromRgb(46, 213, 115) : Color.FromRgb(255, 176, 32));

        var hh = HidHideManager.QueryStatus();
        HidHideStatusText.Text = hh.Summary;
        AddWhitelistBtn.IsEnabled = hh.IsInstalled && !hh.SelfWhitelisted;
    }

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
        badge.Background = new SolidColorBrush(active ? Color.FromRgb(21, 56, 44) : Color.FromRgb(42, 34, 40));
        text.Foreground = new SolidColorBrush(active ? Color.FromRgb(46, 213, 115) : Color.FromRgb(148, 163, 184));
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
        WhitelistResultText.Foreground = new SolidColorBrush(ok ? Color.FromRgb(46, 213, 115) : Color.FromRgb(255, 176, 32));
        RefreshDriverCards();
    }

    private void TestLeftGrip_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.LeftGrip);
    private void TestRightGrip_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.RightGrip);
    private void TestL2Damp_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.LeftTriggerDamping);
    private void TestL2Vib_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.LeftTriggerVibration);
    private void TestR2Damp_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.RightTriggerDamping);
    private void TestR2Vib_Click(object sender, RoutedEventArgs e) => _engine?.TriggerHardwareQuickTest(HardwareQuickTestKind.RightTriggerVibration);

    private void SimStop_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is not null)
            _engine.OfflineScenario = TrackSimScenario.Idle;
    }

    private void SimScenario_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is not null && sender is Button btn && btn.Tag is string tag &&
            Enum.TryParse<TrackSimScenario>(tag, out var sc))
        {
            _engine.OfflineScenario = sc;
        }
    }
}
