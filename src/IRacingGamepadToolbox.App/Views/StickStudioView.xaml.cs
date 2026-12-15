using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IRacingGamepadToolbox.App.Services;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Runtime;

namespace IRacingGamepadToolbox.App.Views;

public partial class StickStudioView : UserControl
{
    private enum SelectedAxis { LeftStick, RightStick, LeftTrigger, RightTrigger }

    private ToolboxRuntimeEngine? _engine;
    private SelectedAxis _axis = SelectedAxis.LeftStick;
    private bool _loading;
    private RawGamepadState _lastRaw;
    private RuntimeSnapshot _lastSnapshot = RuntimeSnapshot.Empty;
    private string _lastBannerKey = string.Empty;

    public StickStudioView()
    {
        InitializeComponent();
        CurveCanvas.CurveChanged += OnCurveEdited;
        CurveCanvas.OutputCeilingChanged += OnCanvasCeilingEdited;
        ApplyLanguage();
    }

    public void Attach(ToolboxRuntimeEngine engine)
    {
        _engine = engine;
        LoadFromProfile(engine.CurrentProfile);
        ApplyLanguage();
    }

    public void ApplyLanguage()
    {
        AxisLeftStickTab.Content = Loc.T("左摇杆", "Left Stick");
        AxisRightStickTab.Content = Loc.T("右摇杆", "Right Stick");
        AxisL2Tab.Content = Loc.T("L2 / LT 刹车轴", "L2 / LT Brake");
        AxisR2Tab.Content = Loc.T("R2 / RT 油门轴", "R2 / RT Throttle");
        EnableRemapperCheck.Content = Loc.T("启用虚拟手柄重映射", "Enable Virtual Remapping");

        CalibGuideTitle.Text = Loc.T("转向校准", "Steering Calibration");
        CalibGuideSubtitle.Text = Loc.T("首次启用重映射后按步骤操作", "Follow once after enabling remapping");
        CalibStep1Title.Text = Loc.T("步骤 1 · 切换线性输出", "Step 1 · Set Linear Output");
        CalibStep1Body.Text = Loc.T(
            "勾选「启用虚拟手柄重映射」，临时切到「默认」预设，或将转向输出上限拉到 100%、点「线性输出」并将转向限速归零。",
            "Enable Virtual Remapping, temporarily set Output Ceiling to 100%, click Linear, and set Slew Limit to Off.");
        CalibStep2Title.Text = Loc.T("步骤 2 · 水平推杆校准", "Step 2 · Calibrate Horizontally");
        CalibStep2Body.Text = Loc.T(
            "在 iRacing 的 Configure Controls 转向校准中，切勿向前顶或画圆，水平向左顶死停半秒读到 0，再水平向右顶死停半秒读到 65535，松手回中读到 32767 后完成。",
            "In iRacing Configure Controls, push straight left (hold 0.5s for 0), straight right (hold 0.5s for 65535), then release to center (32767). Do not push forward along the rim.");
        CalibStep3Title.Text = Loc.T("步骤 3 · 恢复曲线设置", "Step 3 · Restore Your Curve");
        CalibStep3Body.Text = Loc.T(
            "校准点 Done 完成后，再切回「LMU」或「前顶摇杆转向」等曲线，将转向输出上限调至 50% 或 60% 等目标比例，死区、曲线与转角上限即刻生效。",
            "Click Done in iRacing, then switch back to LMU, Forward-Rim Steer, or your custom curve and target output ceiling (e.g. 50% or 60%).");

        CurveEditorTitle.Text = Loc.T("灵敏度曲线调节", "Sensitivity Curve");
        PresetLinearBtn.Content = Loc.T("线性输出", "Linear");
        PresetForwardRimBtn.Content = Loc.T("前顶摇杆转向", "Forward-Rim Steer");
        PresetLmuBtn.Content = "LMU";
        PresetForzaBtn.Content = Loc.T("极限竞速 8", "Forza Motorsport");

        OutputPreviewTitle.Text = Loc.T("输出预览", "Output Preview");
        LegendInnerDz.Text = Loc.T("● 红色虚线：内死区", "● Red dash: Inner Deadzone");
        LegendOuterSat.Text = Loc.T("● 琥珀虚线：外饱和与上限", "● Amber dash: Outer Sat & Ceiling");
        LegendLiveDots.Text = Loc.T("● 白点/青点：原始/输出", "● White/Cyan: Raw / Mapped");
        CalibrateCenterBtn.Content = Loc.T("校准中心零点", "Calibrate Center");
        TriggerRawLabel.Text = Loc.T("物理行程输入", "Physical Input");
        TriggerMappedLabel.Text = Loc.T("曲线映射输出", "Mapped Output");

        DeadzoneTitle.Text = Loc.T("死区调节", "Deadzone");
        DeadzoneSubtitle.Text = Loc.T("行程范围与平滑设置", "Travel range & smoothing");
        DeadzoneModeLabel.Text = Loc.T("死区模式", "Deadzone Mode");
        DeadzoneRadialItem.Content = Loc.T("圆形径向死区", "Radial Deadzone");
        DeadzoneAxialItem.Content = Loc.T("轴向独立死区", "Axial Deadzone");
        InnerDzLabel.Text = Loc.T("内死区", "Inner Deadzone");
        OuterSatLabel.Text = Loc.T("外饱和点", "Outer Saturation");
        AntiDzLabel.Text = Loc.T("反死区补偿", "Anti-Deadzone");
        SmoothLabel.Text = Loc.T("平滑滤波", "Smoothing");

        SensitivityCardTitle.Text = _axis == SelectedAxis.LeftStick
            ? Loc.T("转向灵敏度调节", "Steering Sensitivity")
            : Loc.T("摇杆灵敏度调节", "Stick Sensitivity");
        SensitivityCardSubtitle.Text = Loc.T("转角上限与轴向倍率", "Output ceiling & axis scale");
        MaxOutXTitle.Text = _axis == SelectedAxis.LeftStick
            ? Loc.T("转向输出上限", "Steering Output Ceiling")
            : Loc.T("X 轴输出上限", "X-Axis Output Ceiling");
        ScaleXLabel.Text = Loc.T("X 轴灵敏度倍率", "X-Axis Scale");
        ScaleYLabel.Text = Loc.T("Y 轴灵敏度倍率", "Y-Axis Scale");

        HighSpeedTitle.Text = Loc.T("高速转向调节", "High-Speed Steering");
        HighSpeedSubtitle.Text = Loc.T("仅作用于左摇杆转向轴", "Applies to Left Stick steering only");
        SpeedSensLabel.Text = Loc.T("车速转向衰减", "Speed Attenuation");
        RateLimitLabel.Text = Loc.T("转向限速", "Steering Slew Limit");
        ReturnMultLabel.Text = Loc.T("回正倍率", "Return Multiplier");

        _lastBannerKey = string.Empty;
        if (_engine is not null)
            LoadFromProfile(_engine.CurrentProfile);
        else
            UpdateValueLabels();
        CurveCanvas.InvalidateVisual();
    }

    public void LoadFromProfile(AppProfile profile)
    {
        _loading = true;
        EnableRemapperCheck.IsChecked = profile.Input.EnableVirtualRemapper;

        bool isStick = _axis is SelectedAxis.LeftStick or SelectedAxis.RightStick;
        StickPreviewPanel.Visibility = isStick ? Visibility.Visible : Visibility.Collapsed;
        TriggerPreviewPanel.Visibility = isStick ? Visibility.Collapsed : Visibility.Visible;
        DeadzoneModeRow.Visibility = isStick ? Visibility.Visible : Visibility.Collapsed;
        SensitivityCard.Visibility = isStick ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(DeadzoneCard, isStick ? 1 : 3);
        SteeringConditioningCard.Visibility = _axis == SelectedAxis.LeftStick ? Visibility.Visible : Visibility.Collapsed;
        SteeringCalibrationCard.Visibility = _axis == SelectedAxis.LeftStick ? Visibility.Visible : Visibility.Collapsed;

        if (isStick)
        {
            var s = _axis == SelectedAxis.LeftStick ? profile.Input.LeftStick : profile.Input.RightStick;
            float maxOutX = s.MaxOutputX <= 0.01f ? 1.0f : Math.Clamp(s.MaxOutputX, 0.15f, 1.0f);
            SensitivityCardTitle.Text = _axis == SelectedAxis.LeftStick
                ? Loc.T("转向灵敏度调节", "Steering Sensitivity")
                : Loc.T("摇杆灵敏度调节", "Stick Sensitivity");
            MaxOutXTitle.Text = _axis == SelectedAxis.LeftStick
                ? Loc.T("转向输出上限", "Steering Output Ceiling")
                : Loc.T("X 轴输出上限", "X-Axis Output Ceiling");
            CurveCanvas.SetCurve(s.Curve);
            CurveCanvas.SetOutputCeiling(maxOutX, allowEdit: true);
            StickRadar.UpdateTuning(s.InnerDeadzone, s.OuterSaturation, s.DeadzoneMode, maxOutX);
            InnerDzSlider.Value = s.InnerDeadzone * 100.0;
            OuterSatSlider.Value = s.OuterSaturation * 100.0;
            DeadzoneModeCombo.SelectedIndex = s.DeadzoneMode == DeadzoneMode.Radial ? 0 : 1;
            MaxOutXSlider.Value = Math.Round(maxOutX * 100.0);
            ScaleXSlider.Value = s.SensitivityScaleX * 100.0;
            ScaleYSlider.Value = s.SensitivityScaleY * 100.0;
            AntiDzSlider.Value = s.AntiDeadzone * 100.0;
            SmoothSlider.Value = s.Smoothing * 100.0;
            SpeedSensSlider.Value = s.SpeedSensitivity * 100.0;
            RateLimitSlider.Value = s.SteeringRateLimit;
            ReturnMultSlider.Value = s.SteeringReturnRateMultiplier;
            CenterOffsetText.Text = Loc.T(
                $"偏移 X={s.CenterOffsetX:+0.000;-0.000}, Y={s.CenterOffsetY:+0.000;-0.000}",
                $"Offset X={s.CenterOffsetX:+0.000;-0.000}, Y={s.CenterOffsetY:+0.000;-0.000}");
        }
        else
        {
            var t = _axis == SelectedAxis.LeftTrigger ? profile.Input.LeftTrigger : profile.Input.RightTrigger;
            CenterOffsetText.Text = _axis == SelectedAxis.LeftTrigger
                ? Loc.T("L2 / LT 刹车行程", "L2 / LT Brake Travel")
                : Loc.T("R2 / RT 油门行程", "R2 / RT Throttle Travel");
            CurveCanvas.SetCurve(t.Curve);
            CurveCanvas.SetOutputCeiling(1.0, allowEdit: false);
            InnerDzSlider.Value = t.InnerDeadzone * 100.0;
            OuterSatSlider.Value = t.OuterSaturation * 100.0;
            AntiDzSlider.Value = t.AntiDeadzone * 100.0;
            SmoothSlider.Value = t.Smoothing * 100.0;
        }

        UpdateValueLabels();
        ApplyRemapperLockState(profile.Input.EnableVirtualRemapper, _lastSnapshot);
        _loading = false;
    }

    public void UpdateSnapshot(RuntimeSnapshot snap)
    {
        _lastSnapshot = snap;
        _lastRaw = snap.RawInput;
        ApplyRemapperLockState(EnableRemapperCheck.IsChecked == true, snap);
        if (_axis == SelectedAxis.LeftStick)
            UpdateMaxOutputAngleHint();
        switch (_axis)
        {
            case SelectedAxis.LeftStick:
                StickRadar.UpdateLiveAxes(snap.RawInput.LeftStickX, snap.RawInput.LeftStickY, snap.RemappedInput.LeftStickX, snap.RemappedInput.LeftStickY);
                CurveCanvas.SetLivePoint(Math.Abs(snap.RawInput.LeftStickX), Math.Abs(snap.RemappedInput.LeftStickX));
                LiveAxisReadoutText.Text = Loc.T(
                    $"原始 X={snap.RawInput.LeftStickX:+0.00;-0.00} → 映射 X={snap.RemappedInput.LeftStickX:+0.00;-0.00}",
                    $"Raw X={snap.RawInput.LeftStickX:+0.00;-0.00} → Out X={snap.RemappedInput.LeftStickX:+0.00;-0.00}");
                break;
            case SelectedAxis.RightStick:
                StickRadar.UpdateLiveAxes(snap.RawInput.RightStickX, snap.RawInput.RightStickY, snap.RemappedInput.RightStickX, snap.RemappedInput.RightStickY);
                CurveCanvas.SetLivePoint(Math.Abs(snap.RawInput.RightStickX), Math.Abs(snap.RemappedInput.RightStickX));
                LiveAxisReadoutText.Text = Loc.T(
                    $"原始 X={snap.RawInput.RightStickX:+0.00;-0.00} → 映射 X={snap.RemappedInput.RightStickX:+0.00;-0.00}",
                    $"Raw X={snap.RawInput.RightStickX:+0.00;-0.00} → Out X={snap.RemappedInput.RightStickX:+0.00;-0.00}");
                break;
            case SelectedAxis.LeftTrigger:
                CurveCanvas.SetLivePoint(snap.RawInput.LeftTrigger, snap.RemappedInput.LeftTrigger);
                LiveAxisReadoutText.Text = Loc.T(
                    $"原始 LT={snap.RawInput.LeftTrigger * 100f:F0}% → 映射 LT={snap.RemappedInput.LeftTrigger * 100f:F0}%",
                    $"Raw LT={snap.RawInput.LeftTrigger * 100f:F0}% → Out LT={snap.RemappedInput.LeftTrigger * 100f:F0}%");
                TriggerRawBar.Value = snap.RawInput.LeftTrigger * 100.0;
                TriggerRawVal.Text = $"{snap.RawInput.LeftTrigger * 100f:F0}%";
                TriggerMappedBar.Value = snap.RemappedInput.LeftTrigger * 100.0;
                TriggerMappedVal.Text = $"{snap.RemappedInput.LeftTrigger * 100f:F0}%";
                break;
            case SelectedAxis.RightTrigger:
                CurveCanvas.SetLivePoint(snap.RawInput.RightTrigger, snap.RemappedInput.RightTrigger);
                LiveAxisReadoutText.Text = Loc.T(
                    $"原始 RT={snap.RawInput.RightTrigger * 100f:F0}% → 映射 RT={snap.RemappedInput.RightTrigger * 100f:F0}%",
                    $"Raw RT={snap.RawInput.RightTrigger * 100f:F0}% → Out RT={snap.RemappedInput.RightTrigger * 100f:F0}%");
                TriggerRawBar.Value = snap.RawInput.RightTrigger * 100.0;
                TriggerRawVal.Text = $"{snap.RawInput.RightTrigger * 100f:F0}%";
                TriggerMappedBar.Value = snap.RemappedInput.RightTrigger * 100.0;
                TriggerMappedVal.Text = $"{snap.RemappedInput.RightTrigger * 100f:F0}%";
                break;
        }
    }

    private void AxisTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _axis = sender == AxisLeftStickTab ? SelectedAxis.LeftStick
            : sender == AxisRightStickTab ? SelectedAxis.RightStick
            : sender == AxisL2Tab ? SelectedAxis.LeftTrigger
            : SelectedAxis.RightTrigger;

        if (_engine is not null)
            LoadFromProfile(_engine.CurrentProfile);
    }

    private void RemapperToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _engine is null) return;
        bool enabled = EnableRemapperCheck.IsChecked == true;
        var p = _engine.CurrentProfile;
        var updated = p with { Input = p.Input with { EnableVirtualRemapper = enabled } };
        _engine.ApplyProfileHot(updated);
        ApplyRemapperLockState(enabled, _lastSnapshot);
    }

    private void ApplyRemapperLockState(bool enabled, RuntimeSnapshot snap)
    {
        string key = $"{Loc.CurrentCode}|{enabled}|{snap.ViGEmAvailable}|{snap.RemapperActive}|{snap.VirtualXInputSlot}|{snap.ActiveInputReaderName}|{snap.HidHideDetected}|{snap.HidHideSelfWhitelisted}|{snap.HidHidePhysicalCloaked}|{snap.HidHideCloakedCount}|{snap.RemapperStatusMessage}";
        if (string.Equals(key, _lastBannerKey, StringComparison.Ordinal))
            return;
        _lastBannerKey = key;

        EditorBodyGrid.IsEnabled = enabled;
        EditorBodyGrid.Opacity = enabled ? 1.0 : 0.36;
        CurveCanvas.InvalidateVisual();

        if (!enabled)
        {
            SetBanner(
                bg: Color.FromRgb(31, 23, 8),
                border: Color.FromRgb(107, 76, 18),
                titleColor: Color.FromRgb(251, 191, 36),
                title: Loc.T("虚拟手柄重映射未开启 · 摇杆与曲线调节已锁定", "Virtual Remapping Off · Stick & Curve Controls Locked"),
                detail: Loc.T(
                    "仅力反馈模式下，游戏直接读取物理手柄，本页调节的死区与灵敏度曲线不会传入游戏。请先勾选右上角「启用虚拟手柄重映射」后再进行调校。",
                    "In FFB-Only mode, iRacing reads your physical controller directly, so deadzones and curves on this page do not apply. Check Enable Virtual Remapping above to activate stick tuning."));
            return;
        }

        if (!snap.ViGEmAvailable)
        {
            SetBanner(
                bg: Color.FromRgb(38, 12, 16),
                border: Color.FromRgb(127, 29, 29),
                titleColor: Color.FromRgb(248, 113, 113),
                title: Loc.T("未检测到 ViGEmBus 驱动 · 虚拟重映射无法生效", "ViGEmBus Not Detected · Virtual Remapping Unavailable"),
                detail: Loc.T(
                    "调节摇杆死区与曲线必须依赖 ViGEmBus 虚拟手柄驱动。请先安装 ViGEmBus 驱动，再到「设备总览」点击刷新驱动。",
                    "Stick deadzone and curve remapping requires the ViGEmBus driver. Install ViGEmBus, then click Refresh Drivers on Dashboard."));
            return;
        }

        if (!snap.RemapperActive)
        {
            SetBanner(
                bg: Color.FromRgb(13, 30, 38),
                border: Color.FromRgb(28, 90, 107),
                titleColor: Color.FromRgb(34, 211, 238),
                title: Loc.T("正在挂载虚拟 Xbox 360 手柄...", "Mounting Virtual Xbox 360 Controller..."),
                detail: Loc.IsEnglish
                    ? "Initializing virtual Xbox 360 output channel through ViGEmBus."
                    : (string.IsNullOrWhiteSpace(snap.RemapperStatusMessage)
                        ? "正在通过 ViGEmBus 初始化虚拟手柄输出通道。"
                        : snap.RemapperStatusMessage));
            return;
        }

        string slotTag = snap.VirtualXInputSlot >= 0 ? $"XInput #{snap.VirtualXInputSlot}" : "ViGEmBus";
        string srcTag = Loc.FormatInputReaderName(snap.ActiveInputReaderName);
        if (snap.HidHidePhysicalCloaked)
        {
            SetBanner(
                bg: Color.FromRgb(11, 31, 22),
                border: Color.FromRgb(29, 98, 67),
                titleColor: Color.FromRgb(52, 211, 153),
                title: Loc.T(
                    $"虚拟重映射运行中 · 输入源 {srcTag} → 虚拟 Xbox 360 {slotTag} · 已自动隐藏物理手柄",
                    $"Remapping Active · {srcTag} → Virtual Xbox 360 {slotTag} · Physical Controller Hidden"),
                detail: Loc.T(
                    $"已通过 HidHide 自动对游戏隐藏 {snap.HidHideCloakedCount} 个物理手柄接口，死区、曲线与转向输出上限已实时生效。若此前在 iRacing 中直连绑定过 DualSense 或物理手柄，请重启 iRacing 并在 Configure Controls 重新校准一次转向，将游戏绑定切换至虚拟 Xbox 360 手柄。",
                    $"HidHide is cloaking {snap.HidHideCloakedCount} physical controller interfaces from games. Deadzones, curves, and steering caps are live. If iRacing was previously bound directly to a physical controller, restart iRacing and re-run Configure Controls once to bind the virtual Xbox 360 controller."));
        }
        else if (snap.HidHideDetected && !snap.HidHideSelfWhitelisted)
        {
            SetBanner(
                bg: Color.FromRgb(31, 23, 8),
                border: Color.FromRgb(107, 76, 18),
                titleColor: Color.FromRgb(251, 191, 36),
                title: Loc.T(
                    $"虚拟重映射运行中 · 虚拟 Xbox 360 {slotTag} · 需加入 HidHide 白名单",
                    $"Remapping Active · Virtual Xbox 360 {slotTag} · HidHide Whitelist Required"),
                detail: Loc.T(
                    "检测到已安装 HidHide，但本程序尚未加入白名单。请回到「设备总览」点击「加入白名单」，确保工具箱可读取并自动隔离物理手柄。",
                    "HidHide is installed, but this app is not whitelisted yet. Go to Dashboard and click Add Whitelist so the toolbox can read and cloak your physical controller."));
        }
        else if (snap.HidHideDetected)
        {
            SetBanner(
                bg: Color.FromRgb(31, 23, 8),
                border: Color.FromRgb(107, 76, 18),
                titleColor: Color.FromRgb(251, 191, 36),
                title: Loc.T(
                    $"虚拟重映射运行中 · 虚拟 Xbox 360 {slotTag} · 等待检测物理手柄以自动隐藏",
                    $"Remapping Active · Virtual Xbox 360 {slotTag} · Waiting for Physical Controller"),
                detail: Loc.T(
                    "HidHide 已就绪，插入或唤醒物理手柄后将自动对游戏隐藏物理手柄，防止 iRacing 直读原始手柄数据。",
                    "HidHide is ready. Connect or wake your physical controller to automatically hide it from iRacing."));
        }
        else
        {
            SetBanner(
                bg: Color.FromRgb(31, 23, 8),
                border: Color.FromRgb(107, 76, 18),
                titleColor: Color.FromRgb(251, 191, 36),
                title: Loc.T(
                    $"虚拟重映射运行中 · 虚拟 Xbox 360 {slotTag} · 未安装 HidHide",
                    $"Remapping Active · Virtual Xbox 360 {slotTag} · HidHide Not Installed"),
                detail: Loc.T(
                    "虚拟手柄已实时输出调校后的轴向死区、曲线与上限，但电脑同时存在物理手柄和虚拟手柄。建议安装 HidHide 自动隐藏物理手柄，否则 iRacing 极易继续直读原始物理手柄导致设置不生效。",
                    "The virtual controller is active, but both physical and virtual devices are visible to Windows. Install HidHide so iRacing cannot keep reading raw physical stick inputs."));
        }
    }

    private void SetBanner(Color bg, Color border, Color titleColor, string title, string detail)
    {
        RemapperStatusBanner.Background = new SolidColorBrush(bg);
        RemapperStatusBanner.BorderBrush = new SolidColorBrush(border);
        RemapperBannerTitle.Foreground = new SolidColorBrush(titleColor);
        RemapperBannerTitle.Text = title;
        RemapperBannerDetail.Text = detail;
    }

    private void ParamSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => CommitCurrentAxisSettings();
    private void DeadzoneModeCombo_Changed(object sender, SelectionChangedEventArgs e) => CommitCurrentAxisSettings();

    private void CommitCurrentAxisSettings(AxisCurveSettings? overrideCurve = null)
    {
        if (_loading || _engine is null) return;
        UpdateValueLabels();

        var p = _engine.CurrentProfile;
        float inner = (float)(InnerDzSlider.Value / 100.0);
        float outer = (float)(OuterSatSlider.Value / 100.0);
        float anti = (float)(AntiDzSlider.Value / 100.0);
        float smooth = (float)(SmoothSlider.Value / 100.0);
        var dzMode = DeadzoneModeCombo.SelectedIndex == 1 ? DeadzoneMode.Axial : DeadzoneMode.Radial;

        InputRemapperConfig nextInput;
        if (_axis is SelectedAxis.LeftStick or SelectedAxis.RightStick)
        {
            var cur = _axis == SelectedAxis.LeftStick ? p.Input.LeftStick : p.Input.RightStick;
            float maxOutX = Math.Clamp((float)(MaxOutXSlider.Value / 100.0), 0.15f, 1.0f);
            var nextStick = cur with
            {
                InnerDeadzone = inner,
                OuterSaturation = outer,
                DeadzoneMode = dzMode,
                AntiDeadzone = anti,
                Smoothing = smooth,
                SensitivityScaleX = (float)(ScaleXSlider.Value / 100.0),
                SensitivityScaleY = (float)(ScaleYSlider.Value / 100.0),
                MaxOutputX = maxOutX,
                SpeedSensitivity = _axis == SelectedAxis.LeftStick ? (float)(SpeedSensSlider.Value / 100.0) : cur.SpeedSensitivity,
                SteeringRateLimit = _axis == SelectedAxis.LeftStick ? (float)RateLimitSlider.Value : cur.SteeringRateLimit,
                SteeringReturnRateMultiplier = _axis == SelectedAxis.LeftStick ? (float)ReturnMultSlider.Value : cur.SteeringReturnRateMultiplier,
                Curve = overrideCurve ?? cur.Curve
            };
            CurveCanvas.SetOutputCeiling(maxOutX, allowEdit: true);
            StickRadar.UpdateTuning(inner, outer, dzMode, maxOutX);
            nextInput = _axis == SelectedAxis.LeftStick
                ? p.Input with { LeftStick = nextStick }
                : p.Input with { RightStick = nextStick };
        }
        else
        {
            var cur = _axis == SelectedAxis.LeftTrigger ? p.Input.LeftTrigger : p.Input.RightTrigger;
            var nextTrig = cur with
            {
                InnerDeadzone = inner,
                OuterSaturation = outer,
                AntiDeadzone = anti,
                Smoothing = smooth,
                Curve = overrideCurve ?? cur.Curve
            };
            nextInput = _axis == SelectedAxis.LeftTrigger
                ? p.Input with { LeftTrigger = nextTrig }
                : p.Input with { RightTrigger = nextTrig };
        }

        _engine.ApplyProfileHot(p with { Input = nextInput });
    }

    private void OnCurveEdited(AxisCurveSettings updatedCurve) => CommitCurrentAxisSettings(updatedCurve);

    private void OnCanvasCeilingEdited(double ceiling01)
    {
        if (_loading || _axis is SelectedAxis.LeftTrigger or SelectedAxis.RightTrigger)
            return;
        double pct = Math.Round(Math.Clamp(ceiling01 * 100.0, 15.0, 100.0));
        if (Math.Abs(MaxOutXSlider.Value - pct) >= 0.5)
            MaxOutXSlider.Value = pct;
        else
            CommitCurrentAxisSettings();
    }

    private void QuickMaxOut50_Click(object sender, RoutedEventArgs e) => MaxOutXSlider.Value = 50;
    private void QuickMaxOut60_Click(object sender, RoutedEventArgs e) => MaxOutXSlider.Value = 60;
    private void QuickMaxOut75_Click(object sender, RoutedEventArgs e) => MaxOutXSlider.Value = 75;
    private void QuickMaxOut100_Click(object sender, RoutedEventArgs e) => MaxOutXSlider.Value = 100;

    private void CalibrateCenter_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null || _axis is SelectedAxis.LeftTrigger or SelectedAxis.RightTrigger)
            return;

        var p = _engine.CurrentProfile;
        if (_axis == SelectedAxis.LeftStick)
        {
            var next = p.Input.LeftStick with { CenterOffsetX = _lastRaw.LeftStickX, CenterOffsetY = _lastRaw.LeftStickY };
            _engine.ApplyProfileHot(p with { Input = p.Input with { LeftStick = next } });
        }
        else
        {
            var next = p.Input.RightStick with { CenterOffsetX = _lastRaw.RightStickX, CenterOffsetY = _lastRaw.RightStickY };
            _engine.ApplyProfileHot(p with { Input = p.Input with { RightStick = next } });
        }
        LoadFromProfile(_engine.CurrentProfile);
    }

    private void ApplyPresetCurve(AxisCurveSettings curve)
    {
        CurveCanvas.SetCurve(curve);
        CommitCurrentAxisSettings(curve);
    }

    private void PresetLinear_Click(object sender, RoutedEventArgs e) => ApplyPresetCurve(new AxisCurveSettings
    {
        Mode = CurveMode.CustomPchip,
        ControlPoints = [new(0, 0), new(0.25, 0.25), new(0.50, 0.50), new(0.75, 0.75), new(1, 1)]
    });

    private void PresetForwardRimCurve_Click(object sender, RoutedEventArgs e)
    {
        var tuned = Core.Profiles.BuiltInProfiles.CreateForwardRimLeftStickTuning();
        if (_axis == SelectedAxis.LeftStick && _engine is not null)
        {
            var p = _engine.CurrentProfile;
            var nextStick = tuned with
            {
                CenterOffsetX = p.Input.LeftStick.CenterOffsetX,
                CenterOffsetY = p.Input.LeftStick.CenterOffsetY,
                MaxOutputX = p.Input.LeftStick.MaxOutputX <= 0.01f ? 1.0f : p.Input.LeftStick.MaxOutputX
            };
            _engine.ApplyProfileHot(p with { Input = p.Input with { LeftStick = nextStick } });
            LoadFromProfile(_engine.CurrentProfile);
            return;
        }

        ApplyPresetCurve(tuned.Curve);
    }

    private void PresetLmuCurve_Click(object sender, RoutedEventArgs e)
    {
        var tuned = Core.Profiles.BuiltInProfiles.CreateLmuLeftStickTuning();
        if (_axis == SelectedAxis.LeftStick && _engine is not null)
        {
            var p = _engine.CurrentProfile;
            var nextStick = tuned with
            {
                CenterOffsetX = p.Input.LeftStick.CenterOffsetX,
                CenterOffsetY = p.Input.LeftStick.CenterOffsetY
            };
            _engine.ApplyProfileHot(p with { Input = p.Input with { LeftStick = nextStick } });
            LoadFromProfile(_engine.CurrentProfile);
            return;
        }

        ApplyPresetCurve(tuned.Curve);
    }

    private void PresetForzaCurve_Click(object sender, RoutedEventArgs e) => ApplyPresetCurve(new AxisCurveSettings
    {
        Mode = CurveMode.CustomPchip,
        ControlPoints = [new(0, 0), new(0.20, 0.15), new(0.50, 0.46), new(0.80, 0.79), new(1, 1)]
    });

    private void UpdateValueLabels()
    {
        InnerDzVal.Text = $"{InnerDzSlider.Value:F1}%";
        OuterSatVal.Text = $"{OuterSatSlider.Value:F0}%";
        MaxOutXVal.Text = $"{MaxOutXSlider.Value:F0}%";
        ScaleXVal.Text = $"{ScaleXSlider.Value:F0}%";
        ScaleYVal.Text = $"{ScaleYSlider.Value:F0}%";
        AntiDzVal.Text = $"{AntiDzSlider.Value:F1}%";
        SmoothVal.Text = $"{SmoothSlider.Value:F0}%";
        SpeedSensVal.Text = $"{SpeedSensSlider.Value:F0}%";
        RateLimitVal.Text = RateLimitSlider.Value < 0.1 ? Loc.T("关闭", "Off") : $"{RateLimitSlider.Value:F1} /s";
        ReturnMultVal.Text = $"{ReturnMultSlider.Value:F2}x";
        UpdateMaxOutputAngleHint();
    }

    private void UpdateMaxOutputAngleHint()
    {
        double pct = Math.Clamp(MaxOutXSlider.Value, 15.0, 100.0);
        double ratio = pct / 100.0;
        string nextHint;
        if (_axis == SelectedAxis.RightStick)
        {
            nextHint = Loc.T(
                $"右摇杆 X 轴推到底最高输出 {pct:F0}% · 也可直接拖拽上方曲线最右端黄点上下调节。",
                $"Full right-stick X deflection outputs {pct:F0}% · You can also drag the yellow endpoint on the curve above.");
        }
        else
        {
            float maxRad = _lastSnapshot.Telemetry.SteeringWheelAngleMaxRad;
            if (_lastSnapshot.TelemetryConnected && maxRad > 0.2f)
            {
                double halfLockDeg = maxRad * 0.5 * (180.0 / Math.PI);
                double cappedDeg = halfLockDeg * ratio;
                nextHint = Loc.T(
                    $"当前车单边满舵约 ±{halfLockDeg:F0}° → 推到底约 ±{cappedDeg:F0}° · 先按 100% 在 iRacing 校准转向后再调低上限即可生效。",
                    $"Current car half-lock ±{halfLockDeg:F0}° → capped at ±{cappedDeg:F0}° · Calibrate iRacing at 100% first, then lower this ceiling.");
            }
            else
            {
                double refDeg = 180.0 * ratio;
                nextHint = Loc.T(
                    $"按单边 180° 满舵参考 · 推到底约 ±{refDeg:F0}°；可拖上方曲线右端黄点调节，请先在 100% 下完成一次 iRacing 校准后再调低上限。",
                    $"Ref ±180° half-lock → capped at ±{refDeg:F0}°. Drag the yellow curve endpoint or slider after calibrating iRacing at 100%.");
            }
        }

        if (!string.Equals(MaxOutAngleHintText.Text, nextHint, StringComparison.Ordinal))
            MaxOutAngleHintText.Text = nextHint;
    }
}
