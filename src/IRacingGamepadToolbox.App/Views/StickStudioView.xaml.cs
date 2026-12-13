using System.Windows;
using System.Windows.Controls;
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

    public StickStudioView()
    {
        InitializeComponent();
        CurveCanvas.CurveChanged += OnCurveEdited;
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
        StickRadarCard.Visibility = isStick ? Visibility.Visible : Visibility.Collapsed;
        StickOnlyPanel.Visibility = isStick ? Visibility.Visible : Visibility.Collapsed;
        SteeringConditioningCard.Visibility = _axis == SelectedAxis.LeftStick ? Visibility.Visible : Visibility.Collapsed;

        if (isStick)
        {
            var s = _axis == SelectedAxis.LeftStick ? profile.Input.LeftStick : profile.Input.RightStick;
            CurveCanvas.SetCurve(s.Curve);
            StickRadar.UpdateTuning(s.InnerDeadzone, s.OuterSaturation, s.DeadzoneMode);
            InnerDzSlider.Value = s.InnerDeadzone * 100.0;
            OuterSatSlider.Value = s.OuterSaturation * 100.0;
            DeadzoneModeCombo.SelectedIndex = s.DeadzoneMode == DeadzoneMode.Radial ? 0 : 1;
            ScaleXSlider.Value = s.SensitivityScaleX * 100.0;
            ScaleYSlider.Value = s.SensitivityScaleY * 100.0;
            AntiDzSlider.Value = s.AntiDeadzone * 100.0;
            SmoothSlider.Value = s.Smoothing * 100.0;
            SpeedSensSlider.Value = s.SpeedSensitivity * 100.0;
            RateLimitSlider.Value = s.SteeringRateLimit;
            ReturnMultSlider.Value = s.SteeringReturnRateMultiplier;
            CenterOffsetText.Text = $"中心偏移: X={s.CenterOffsetX:+0.000;-0.000}, Y={s.CenterOffsetY:+0.000;-0.000}";
        }
        else
        {
            var t = _axis == SelectedAxis.LeftTrigger ? profile.Input.LeftTrigger : profile.Input.RightTrigger;
            CurveCanvas.SetCurve(t.Curve);
            InnerDzSlider.Value = t.InnerDeadzone * 100.0;
            OuterSatSlider.Value = t.OuterSaturation * 100.0;
            AntiDzSlider.Value = t.AntiDeadzone * 100.0;
            SmoothSlider.Value = t.Smoothing * 100.0;
        }

        UpdateValueLabels();
        _loading = false;
    }

    public void UpdateSnapshot(RuntimeSnapshot snap)
    {
        _lastRaw = snap.RawInput;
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
                break;
            case SelectedAxis.RightTrigger:
                CurveCanvas.SetLivePoint(snap.RawInput.RightTrigger, snap.RemappedInput.RightTrigger);
                LiveAxisReadoutText.Text = $"原始 RT={snap.RawInput.RightTrigger * 100f:F0}% → 映射 RT={snap.RemappedInput.RightTrigger * 100f:F0}%";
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
        var p = _engine.CurrentProfile;
        var updated = p with { Input = p.Input with { EnableVirtualRemapper = EnableRemapperCheck.IsChecked == true } };
        _engine.ApplyProfileHot(updated);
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
            var nextStick = cur with
            {
                InnerDeadzone = inner,
                OuterSaturation = outer,
                DeadzoneMode = dzMode,
                AntiDeadzone = anti,
                Smoothing = smooth,
                SensitivityScaleX = (float)(ScaleXSlider.Value / 100.0),
                SensitivityScaleY = (float)(ScaleYSlider.Value / 100.0),
                SpeedSensitivity = _axis == SelectedAxis.LeftStick ? (float)(SpeedSensSlider.Value / 100.0) : cur.SpeedSensitivity,
                SteeringRateLimit = _axis == SelectedAxis.LeftStick ? (float)RateLimitSlider.Value : cur.SteeringRateLimit,
                SteeringReturnRateMultiplier = _axis == SelectedAxis.LeftStick ? (float)ReturnMultSlider.Value : cur.SteeringReturnRateMultiplier,
                Curve = overrideCurve ?? cur.Curve
            };
            StickRadar.UpdateTuning(inner, outer, dzMode);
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

    private void PresetFineCenter_Click(object sender, RoutedEventArgs e) => ApplyPresetCurve(new AxisCurveSettings
    {
        Mode = CurveMode.CustomPchip,
        ControlPoints = [new(0, 0), new(0.25, 0.11), new(0.50, 0.30), new(0.75, 0.60), new(1, 1)]
    });

    private void PresetSCurve_Click(object sender, RoutedEventArgs e) => ApplyPresetCurve(new AxisCurveSettings
    {
        Mode = CurveMode.CustomPchip,
        ControlPoints = [new(0, 0), new(0.25, 0.14), new(0.50, 0.50), new(0.75, 0.86), new(1, 1)]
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
                CenterOffsetY = p.Input.LeftStick.CenterOffsetY
            };
            _engine.ApplyProfileHot(p with { Input = p.Input with { LeftStick = nextStick } });
            LoadFromProfile(_engine.CurrentProfile);
            return;
        }

        ApplyPresetCurve(tuned.Curve);
    }

    private void PresetLmuCurve_Click(object sender, RoutedEventArgs e) => ApplyPresetCurve(new AxisCurveSettings
    {
        Mode = CurveMode.CustomPchip,
        ControlPoints = [new(0, 0), new(0.25, 0.13), new(0.50, 0.34), new(0.75, 0.64), new(1, 1)]
    });

    private void PresetForzaCurve_Click(object sender, RoutedEventArgs e) => ApplyPresetCurve(new AxisCurveSettings
    {
        Mode = CurveMode.CustomPchip,
        ControlPoints = [new(0, 0), new(0.20, 0.15), new(0.50, 0.46), new(0.80, 0.79), new(1, 1)]
    });

    private void UpdateValueLabels()
    {
        InnerDzVal.Text = $"{InnerDzSlider.Value:F1}%";
        OuterSatVal.Text = $"{OuterSatSlider.Value:F0}%";
        ScaleXVal.Text = $"{ScaleXSlider.Value:F0}%";
        ScaleYVal.Text = $"{ScaleYSlider.Value:F0}%";
        AntiDzVal.Text = $"{AntiDzSlider.Value:F1}%";
        SmoothVal.Text = $"{SmoothSlider.Value:F0}%";
        SpeedSensVal.Text = $"{SpeedSensSlider.Value:F0}%";
        RateLimitVal.Text = RateLimitSlider.Value < 0.1 ? "关闭" : $"{RateLimitSlider.Value:F1} /s";
        ReturnMultVal.Text = $"{ReturnMultSlider.Value:F2}x";
    }
}
