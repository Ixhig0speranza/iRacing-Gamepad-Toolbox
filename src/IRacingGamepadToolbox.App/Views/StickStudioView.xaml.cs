using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
    }

    public void Attach(ToolboxRuntimeEngine engine)
    {
        _engine = engine;
        LoadFromProfile(engine.CurrentProfile);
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

        if (isStick)
        {
            var s = _axis == SelectedAxis.LeftStick ? profile.Input.LeftStick : profile.Input.RightStick;
            float maxOutX = s.MaxOutputX <= 0.01f ? 1.0f : Math.Clamp(s.MaxOutputX, 0.15f, 1.0f);
            SensitivityCardTitle.Text = _axis == SelectedAxis.LeftStick ? "转向灵敏度调节" : "摇杆灵敏度调节";
            MaxOutXTitle.Text = _axis == SelectedAxis.LeftStick ? "转向输出上限" : "X 轴输出上限";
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
            CenterOffsetText.Text = $"偏移 X={s.CenterOffsetX:+0.000;-0.000}, Y={s.CenterOffsetY:+0.000;-0.000}";
        }
        else
        {
            var t = _axis == SelectedAxis.LeftTrigger ? profile.Input.LeftTrigger : profile.Input.RightTrigger;
            CenterOffsetText.Text = _axis == SelectedAxis.LeftTrigger ? "L2 / LT 刹车行程" : "R2 / RT 油门行程";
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
                LiveAxisReadoutText.Text = $"原始 X={snap.RawInput.LeftStickX:+0.00;-0.00} → 映射 X={snap.RemappedInput.LeftStickX:+0.00;-0.00}";
                break;
            case SelectedAxis.RightStick:
                StickRadar.UpdateLiveAxes(snap.RawInput.RightStickX, snap.RawInput.RightStickY, snap.RemappedInput.RightStickX, snap.RemappedInput.RightStickY);
                CurveCanvas.SetLivePoint(Math.Abs(snap.RawInput.RightStickX), Math.Abs(snap.RemappedInput.RightStickX));
                LiveAxisReadoutText.Text = $"原始 X={snap.RawInput.RightStickX:+0.00;-0.00} → 映射 X={snap.RemappedInput.RightStickX:+0.00;-0.00}";
                break;
            case SelectedAxis.LeftTrigger:
                CurveCanvas.SetLivePoint(snap.RawInput.LeftTrigger, snap.RemappedInput.LeftTrigger);
                LiveAxisReadoutText.Text = $"原始 LT={snap.RawInput.LeftTrigger * 100f:F0}% → 映射 LT={snap.RemappedInput.LeftTrigger * 100f:F0}%";
                TriggerRawBar.Value = snap.RawInput.LeftTrigger * 100.0;
                TriggerRawVal.Text = $"{snap.RawInput.LeftTrigger * 100f:F0}%";
                TriggerMappedBar.Value = snap.RemappedInput.LeftTrigger * 100.0;
                TriggerMappedVal.Text = $"{snap.RemappedInput.LeftTrigger * 100f:F0}%";
                break;
            case SelectedAxis.RightTrigger:
                CurveCanvas.SetLivePoint(snap.RawInput.RightTrigger, snap.RemappedInput.RightTrigger);
                LiveAxisReadoutText.Text = $"原始 RT={snap.RawInput.RightTrigger * 100f:F0}% → 映射 RT={snap.RemappedInput.RightTrigger * 100f:F0}%";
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
        string key = $"{enabled}|{snap.ViGEmAvailable}|{snap.RemapperActive}|{snap.VirtualXInputSlot}|{snap.ActiveInputReaderName}|{snap.HidHideDetected}|{snap.HidHideSelfWhitelisted}|{snap.HidHidePhysicalCloaked}|{snap.HidHideCloakedCount}|{snap.RemapperStatusMessage}";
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
                title: "虚拟手柄重映射未开启 · 摇杆与曲线调节已锁定",
                detail: "仅力反馈模式下，游戏直接读取物理手柄，本页调节的死区与灵敏度曲线不会传入游戏。请先勾选右上角「启用虚拟手柄重映射」后再进行调校。");
            return;
        }

        if (!snap.ViGEmAvailable)
        {
            SetBanner(
                bg: Color.FromRgb(38, 12, 16),
                border: Color.FromRgb(127, 29, 29),
                titleColor: Color.FromRgb(248, 113, 113),
                title: "未检测到 ViGEmBus 驱动 · 虚拟重映射无法生效",
                detail: "调节摇杆死区与曲线必须依赖 ViGEmBus 虚拟手柄驱动。请先安装 ViGEmBus 驱动，再到「设备总览」点击刷新驱动。");
            return;
        }

        if (!snap.RemapperActive)
        {
            SetBanner(
                bg: Color.FromRgb(13, 30, 38),
                border: Color.FromRgb(28, 90, 107),
                titleColor: Color.FromRgb(34, 211, 238),
                title: "正在挂载虚拟 Xbox 360 手柄...",
                detail: string.IsNullOrWhiteSpace(snap.RemapperStatusMessage)
                    ? "正在通过 ViGEmBus 初始化虚拟手柄输出通道。"
                    : snap.RemapperStatusMessage);
            return;
        }

        string slotTag = snap.VirtualXInputSlot >= 0 ? $"XInput #{snap.VirtualXInputSlot}" : "ViGEmBus";
        string srcTag = string.IsNullOrWhiteSpace(snap.ActiveInputReaderName) ? "未绑定" : snap.ActiveInputReaderName;
        if (snap.HidHidePhysicalCloaked)
        {
            SetBanner(
                bg: Color.FromRgb(11, 31, 22),
                border: Color.FromRgb(29, 98, 67),
                titleColor: Color.FromRgb(52, 211, 153),
                title: $"虚拟重映射运行中 · 输入源 {srcTag} → 虚拟 Xbox 360 {slotTag} · 已自动隐藏物理手柄",
                detail: $"已通过 HidHide 自动对游戏隐藏 {snap.HidHideCloakedCount} 个物理手柄接口（含父容器），死区、曲线与转向输出上限已实时生效。若此前在 iRacing 中直连绑定过 DualSense 或物理手柄，请重启 iRacing 并在 Configure Controls 重新校准一次转向，将游戏绑定切换至 Controller (XBOX 360 For Windows)。");
        }
        else if (snap.HidHideDetected && !snap.HidHideSelfWhitelisted)
        {
            SetBanner(
                bg: Color.FromRgb(31, 23, 8),
                border: Color.FromRgb(107, 76, 18),
                titleColor: Color.FromRgb(251, 191, 36),
                title: $"虚拟重映射运行中 · 虚拟 Xbox 360 {slotTag} · 需加入 HidHide 白名单",
                detail: "检测到已安装 HidHide，但本程序尚未加入白名单。请回到「设备总览」点击「加入白名单」，确保工具箱可读取并自动隔离物理手柄。");
        }
        else if (snap.HidHideDetected)
        {
            SetBanner(
                bg: Color.FromRgb(31, 23, 8),
                border: Color.FromRgb(107, 76, 18),
                titleColor: Color.FromRgb(251, 191, 36),
                title: $"虚拟重映射运行中 · 虚拟 Xbox 360 {slotTag} · 等待检测物理手柄以自动隐藏",
                detail: "HidHide 已就绪，插入或唤醒物理手柄后将自动对游戏隐藏物理手柄，防止 iRacing 直读原始手柄数据。");
        }
        else
        {
            SetBanner(
                bg: Color.FromRgb(31, 23, 8),
                border: Color.FromRgb(107, 76, 18),
                titleColor: Color.FromRgb(251, 191, 36),
                title: $"虚拟重映射运行中 · 虚拟 Xbox 360 {slotTag} · 未安装 HidHide",
                detail: "虚拟手柄已实时输出调校后的轴向死区、曲线与上限，但电脑同时存在物理手柄和虚拟手柄。建议安装 HidHide 自动隐藏物理手柄，否则 iRacing 极易继续直读原始物理手柄导致设置不生效。");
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
        RateLimitVal.Text = RateLimitSlider.Value < 0.1 ? "关闭" : $"{RateLimitSlider.Value:F1} /s";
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
            nextHint = $"右摇杆 X 轴推到底最高输出 {pct:F0}% · 也可直接拖拽上方曲线最右端黄点上下调节。";
        }
        else
        {
            float maxRad = _lastSnapshot.Telemetry.SteeringWheelAngleMaxRad;
            if (_lastSnapshot.TelemetryConnected && maxRad > 0.2f)
            {
                double halfLockDeg = maxRad * 0.5 * (180.0 / Math.PI);
                double cappedDeg = halfLockDeg * ratio;
                nextHint = $"当前车单边满舵约 ±{halfLockDeg:F0}° → 推到底约 ±{cappedDeg:F0}° · 先按 100% 在 iRacing 校准转向后再调低上限即可生效。";
            }
            else
            {
                double refDeg = 180.0 * ratio;
                nextHint = $"按单边 180° 满舵参考 · 推到底约 ±{refDeg:F0}°；可拖上方曲线右端黄点调节，请先在 100% 下完成一次 iRacing 校准后再调低上限。";
            }
        }

        if (!string.Equals(MaxOutAngleHintText.Text, nextHint, StringComparison.Ordinal))
            MaxOutAngleHintText.Text = nextHint;
    }
}
