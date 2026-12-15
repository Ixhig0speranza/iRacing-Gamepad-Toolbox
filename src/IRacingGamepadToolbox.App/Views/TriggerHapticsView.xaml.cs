using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IRacingGamepadToolbox.App.Services;
using IRacingGamepadToolbox.Core.Effects;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Runtime;

namespace IRacingGamepadToolbox.App.Views;

public partial class TriggerHapticsView : UserControl
{
    private ToolboxRuntimeEngine? _engine;
    private bool _loading;
    private ControllerFamily _activeFamily = ControllerFamily.DualSense;

    private readonly Dictionary<string, ProgressBar> _meters = new(StringComparer.Ordinal);
    private readonly List<Action<TriggerHapticsConfig>> _syncActions = [];
    private readonly List<Action> _langActions = [];
    private readonly List<Border> _ds5DampingCards = [];
    private readonly List<UIElement> _ds5FrequencyRows = [];

    public TriggerHapticsView()
    {
        InitializeComponent();
        BuildAllCards();
        ApplyLanguage();
    }

    public void Attach(ToolboxRuntimeEngine engine)
    {
        _engine = engine;
        _activeFamily = engine.ActiveParameterFamily;
        LoadFromProfile(engine.CurrentProfile);
        ApplyLanguage();
    }

    public void ApplyLanguage()
    {
        MasterEnabledCheck.Content = Loc.T("启用扳机力反馈", "Enable Trigger Haptics");
        PureVibCheck.Content = Loc.T("纯振动模式（仅DS5）", "Pure Vibration (DS5 Only)");
        MasterGainLabel.Text = Loc.T("扳机总增益", "Trigger Master Gain");

        foreach (var act in _langActions)
            act();

        ApplyControllerModePresentation();
    }

    public void SetActiveParameterFamily(ControllerFamily family)
    {
        var normalized = family is ControllerFamily.XboxOne or ControllerFamily.GenericXInput
            ? ControllerFamily.XboxOne
            : ControllerFamily.DualSense;

        if (_activeFamily == normalized)
            return;

        _activeFamily = normalized;
        if (_engine is not null)
            LoadFromProfile(_engine.CurrentProfile);
        else
            ApplyControllerModePresentation();
    }

    public void LoadFromProfile(AppProfile profile)
    {
        _loading = true;
        var t = profile.GetEffectiveTriggers(_activeFamily);
        MasterEnabledCheck.IsChecked = t.MasterEnabled;
        PureVibCheck.IsChecked = t.PureVibrationMode;
        MasterGainSlider.Value = Math.Clamp(t.MasterGain * 100.0, 0.0, 250.0);
        MasterGainVal.Text = $"{t.MasterGain * 100f:F0}%";

        foreach (var sync in _syncActions)
            sync(t);

        ApplyControllerModePresentation();
        _loading = false;
    }

    public void UpdateSnapshot(RuntimeSnapshot snap)
    {
        if (snap.ActiveParameterFamily != _activeFamily)
            SetActiveParameterFamily(snap.ActiveParameterFamily);

        foreach (var (nodeId, bar) in _meters)
        {
            if (snap.NodeMeters.TryGetValue(nodeId, out float val))
                bar.Value = val * 100.0;
        }
    }

    private void ApplyControllerModePresentation()
    {
        bool isXbox = _activeFamily == ControllerFamily.XboxOne;
        bool pureVib = PureVibCheck.IsChecked == true;

        LeftColumnHeader.Text = isXbox
            ? Loc.T("LT 刹车调节", "LT Brake Haptics")
            : Loc.T("L2 刹车调节", "L2 Brake Haptics");
        RightColumnHeader.Text = isXbox
            ? Loc.T("RT 油门调节", "RT Throttle Haptics")
            : Loc.T("R2 油门调节", "R2 Throttle Haptics");

        // Hide DS5-only options automatically when an Xbox controller is active
        PureVibCheck.Visibility = isXbox ? Visibility.Collapsed : Visibility.Visible;

        foreach (var freqRow in _ds5FrequencyRows)
            freqRow.Visibility = isXbox ? Visibility.Collapsed : Visibility.Visible;

        foreach (var card in _ds5DampingCards)
        {
            if (isXbox)
            {
                card.Visibility = Visibility.Collapsed;
            }
            else
            {
                card.Visibility = Visibility.Visible;
                card.IsEnabled = !pureVib;
                card.Opacity = pureVib ? 0.42 : 1.0;
            }
        }
    }

    private void BuildAllCards()
    {
        // Left Brake Trigger Cards
        AddVibrationCard(LeftTriggerCardsHost, EffectIds.L2Abs,
            "1. ABS 激活弹脚", "1. ABS Kickback",
            "读取 iRacing 原生 ABS 介入信号输出脉冲弹脚", "Pulses the brake trigger when native iRacing ABS intervenes",
            t => t.LeftTrigger.AbsPulse, (t, v) => t with { LeftTrigger = t.LeftTrigger with { AbsPulse = v } }, showPulseMs: false);
        AddVibrationCard(LeftTriggerCardsHost, EffectIds.L2NonAbsLockup,
            "2. 轮胎抱死抖动", "2. Non-ABS Lockup",
            "适配方程式与无 ABS 车型重刹抱死预警", "Brake lockup chatter for Formula and non-ABS cars",
            t => t.LeftTrigger.NonAbsLockup, (t, v) => t with { LeftTrigger = t.LeftTrigger with { NonAbsLockup = v } }, showPulseMs: false);
        AddVibrationCard(LeftTriggerCardsHost, EffectIds.L2BrakeOnKerb,
            "3. 压路肩抖动", "3. Brake on Kerb",
            "踩刹车压过路肩时叠加四轮高频冲击", "Adds kerb chatter to the brake trigger while braking over kerbs",
            t => t.LeftTrigger.BrakeOnKerb, (t, v) => t with { LeftTrigger = t.LeftTrigger with { BrakeOnKerb = v } }, showPulseMs: false);
        AddDampingCard(LeftTriggerCardsHost, EffectIds.L2ProgressiveDamping,
            "4. 刹车阻尼调节（仅DS5）", "4. Brake Damping (DS5 Only)",
            "随制动压力渐进变硬模拟真实刹车脚感", "Progressive brake resistance scaled by pedal load and deceleration",
            t => t.LeftTrigger.ProgressiveDamping, (t, v) => t with { LeftTrigger = t.LeftTrigger with { ProgressiveDamping = v } });

        // Right Throttle Trigger Cards
        AddVibrationCard(RightTriggerCardsHost, EffectIds.R2TractionControl,
            "1. TC 介入提示", "1. TC Cut Alert",
            "电子牵引力限扭介入时触发清晰脉冲", "Crisp throttle pulse whenever traction control cuts power",
            t => t.RightTrigger.TractionControl, (t, v) => t with { RightTrigger = t.RightTrigger with { TractionControl = v } }, showPulseMs: false);
        AddVibrationCard(RightTriggerCardsHost, EffectIds.R2Wheelspin,
            "2. 驱动轮打滑", "2. Driven Wheelspin",
            "后轮转速超前或抓地丧失时即时提醒收油", "Warns on driven-wheel spin during hard acceleration",
            t => t.RightTrigger.Wheelspin, (t, v) => t with { RightTrigger = t.RightTrigger with { Wheelspin = v } }, showPulseMs: false);
        AddVibrationCard(RightTriggerCardsHost, EffectIds.R2PowerOversteer,
            "3. 出弯甩尾警示", "3. Power Oversteer",
            "出弯给油伴随车尾横摆发散时提示修正", "Alerts when corner-exit throttle induces rear oversteer",
            t => t.RightTrigger.PowerOversteer, (t, v) => t with { RightTrigger = t.RightTrigger with { PowerOversteer = v } }, showPulseMs: false);
        AddVibrationCard(RightTriggerCardsHost, EffectIds.R2GearShiftKick,
            "4. 换挡顿挫触发", "4. Gear Shift Kick",
            "升降挡瞬间触发干脆利落的机械换挡反馈", "Crisp mechanical punch on every upshift and downshift",
            t => t.RightTrigger.GearShiftKick, (t, v) => t with { RightTrigger = t.RightTrigger with { GearShiftKick = v } }, showPulseMs: true);
        AddVibrationCard(RightTriggerCardsHost, EffectIds.R2RedlineCue,
            "5. 红线换挡提示", "5. Redline Shift Cue",
            "临近最佳换挡转速时触发高频换挡提示", "High-frequency buzz near optimal upshift RPM",
            t => t.RightTrigger.RedlineCue, (t, v) => t with { RightTrigger = t.RightTrigger with { RedlineCue = v } }, showPulseMs: false);
        AddDampingCard(RightTriggerCardsHost, EffectIds.R2ThrottleDamping,
            "6. 油门阻尼调节（仅DS5）", "6. Throttle Damping (DS5 Only)",
            "弯中临近轮胎抓地极限时油门变重提醒控制油门", "Adds throttle resistance as tires approach cornering grip limit",
            t => t.RightTrigger.ThrottleDamping, (t, v) => t with { RightTrigger = t.RightTrigger with { ThrottleDamping = v } });
    }

    private void AddVibrationCard(
        Panel host,
        string nodeId,
        string titleZh,
        string titleEn,
        string subtitleZh,
        string subtitleEn,
        Func<TriggerHapticsConfig, TriggerVibrationEffectConfig> getter,
        Func<TriggerHapticsConfig, TriggerVibrationEffectConfig, TriggerHapticsConfig> setter,
        bool showPulseMs)
    {
        var card = new Border { Style = (Style)FindResource("StudioCard"), Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(18, 14, 18, 14) };
        var stack = new StackPanel();

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var enableChk = new CheckBox { Content = titleZh, FontWeight = FontWeights.SemiBold, FontSize = 13.5 };
        var testBtn = new Button { Content = "试震", Style = (Style)FindResource("SubtleButton"), Padding = new Thickness(12, 4, 12, 4), FontSize = 11.5 };
        DockPanel.SetDock(testBtn, Dock.Right);
        testBtn.Click += (_, _) => _engine?.TriggerNodeTest(nodeId, durationSeconds: 0.85f);
        header.Children.Add(testBtn);
        header.Children.Add(enableChk);
        stack.Children.Add(header);

        var subBlock = new TextBlock { Text = subtitleZh, FontSize = 12, Foreground = (Brush)FindResource("TextMutedBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        stack.Children.Add(subBlock);

        var meter = new ProgressBar
        {
            Height = 6,
            Maximum = 100,
            Foreground = (Brush)FindResource("AccentCyanBrush"),
            Margin = new Thickness(0, 0, 0, 12)
        };
        _meters[nodeId] = meter;
        stack.Children.Add(meter);

        var (gainRow, gainName, gainSlider, gainLabel) = MakeSliderRow("强度", 0, 200, "100%");
        var (threshRow, threshName, threshSlider, threshLabel) = MakeSliderRow("触发阈值", 0, 95, "8%");
        var (freqRow, freqName, freqSlider, freqLabel) = MakeSliderRow("峰值频率", 8, 40, "34 Hz");
        _ds5FrequencyRows.Add(freqRow);

        stack.Children.Add(gainRow);
        stack.Children.Add(threshRow);
        stack.Children.Add(freqRow);

        Slider? pulseSlider = null;
        TextBlock? pulseName = null;
        TextBlock? pulseLabel = null;
        if (showPulseMs)
        {
            var (pRow, pName, pSl, pLb) = MakeSliderRow("顿挫脉冲时长", 30, 220, "140 ms");
            pulseName = pName;
            pulseSlider = pSl;
            pulseLabel = pLb;
            stack.Children.Add(pRow);
        }

        _langActions.Add(() =>
        {
            enableChk.Content = Loc.T(titleZh, titleEn);
            testBtn.Content = Loc.T("试震", "Test");
            subBlock.Text = Loc.T(subtitleZh, subtitleEn);
            gainName.Text = Loc.T("强度", "Gain");
            threshName.Text = Loc.T("触发阈值", "Threshold");
            freqName.Text = Loc.T("峰值频率", "Peak Freq");
            if (pulseName is not null)
                pulseName.Text = Loc.T("顿挫脉冲时长", "Pulse Length");
        });

        void Commit()
        {
            if (_loading || _engine is null) return;
            gainLabel.Text = $"{gainSlider.Value:F0}%";
            threshLabel.Text = $"{threshSlider.Value:F0}%";
            freqLabel.Text = $"{freqSlider.Value:F0} Hz";
            if (pulseSlider is not null && pulseLabel is not null)
                pulseLabel.Text = $"{pulseSlider.Value:F0} ms";

            var p = _engine.CurrentProfile;
            var activeTriggers = p.GetEffectiveTriggers(_activeFamily);
            var cur = getter(activeTriggers);
            float maxHz = (float)freqSlider.Value;
            float minHz = showPulseMs
                ? maxHz
                : Math.Clamp(MathF.Round(maxHz * 0.58f), 6f, maxHz);
            var updatedEffect = cur with
            {
                Enabled = enableChk.IsChecked == true,
                Gain = (float)(gainSlider.Value / 100.0),
                Threshold = (float)(threshSlider.Value / 100.0),
                MinFrequencyHz = minHz,
                MaxFrequencyHz = maxHz,
                PulseDurationMs = pulseSlider is not null ? (float)pulseSlider.Value : cur.PulseDurationMs
            };
            var nextTriggers = setter(activeTriggers, updatedEffect);
            _engine.ApplyProfileHot(p.WithTriggersForFamily(_activeFamily, nextTriggers));
        }

        enableChk.Checked += (_, _) => Commit();
        enableChk.Unchecked += (_, _) => Commit();
        gainSlider.ValueChanged += (_, _) => Commit();
        threshSlider.ValueChanged += (_, _) => Commit();
        freqSlider.ValueChanged += (_, _) => Commit();
        if (pulseSlider is not null)
            pulseSlider.ValueChanged += (_, _) => Commit();

        _syncActions.Add(root =>
        {
            var c = getter(root);
            enableChk.IsChecked = c.Enabled;
            gainSlider.Value = c.Gain * 100.0;
            threshSlider.Value = c.Threshold * 100.0;
            freqSlider.Value = c.MaxFrequencyHz;
            gainLabel.Text = $"{c.Gain * 100f:F0}%";
            threshLabel.Text = $"{c.Threshold * 100f:F0}%";
            freqLabel.Text = $"{c.MaxFrequencyHz:F0} Hz";
            if (pulseSlider is not null && pulseLabel is not null)
            {
                pulseSlider.Value = c.PulseDurationMs;
                pulseLabel.Text = $"{c.PulseDurationMs:F0} ms";
            }
        });

        card.Child = stack;
        host.Children.Add(card);
    }

    private void AddDampingCard(
        Panel host,
        string nodeId,
        string titleZh,
        string titleEn,
        string subtitleZh,
        string subtitleEn,
        Func<TriggerHapticsConfig, TriggerDampingConfig> getter,
        Func<TriggerHapticsConfig, TriggerDampingConfig, TriggerHapticsConfig> setter)
    {
        var card = new Border
        {
            Style = (Style)FindResource("StudioCard"),
            Margin = new Thickness(0, 0, 0, 12),
            Padding = new Thickness(18, 14, 18, 14),
            BorderBrush = new SolidColorBrush(Color.FromRgb(28, 76, 92))
        };
        _ds5DampingCards.Add(card);
        var stack = new StackPanel();

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var enableChk = new CheckBox { Content = titleZh, FontWeight = FontWeights.SemiBold, FontSize = 13.5, Foreground = (Brush)FindResource("AccentCyanBrush") };
        var testBtn = new Button { Content = "试阻尼", Style = (Style)FindResource("SubtleButton"), Padding = new Thickness(12, 4, 12, 4), FontSize = 11.5 };
        DockPanel.SetDock(testBtn, Dock.Right);
        testBtn.Click += (_, _) => _engine?.TriggerNodeTest(nodeId, durationSeconds: 3.0f);
        header.Children.Add(testBtn);
        header.Children.Add(enableChk);
        stack.Children.Add(header);

        var subBlock = new TextBlock { Text = subtitleZh, FontSize = 12, Foreground = (Brush)FindResource("TextMutedBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        stack.Children.Add(subBlock);

        var meter = new ProgressBar
        {
            Height = 6,
            Maximum = 100,
            Foreground = (Brush)FindResource("AccentAmberBrush"),
            Margin = new Thickness(0, 0, 0, 12)
        };
        _meters[nodeId] = meter;
        stack.Children.Add(meter);

        var (baseRow, baseName, baseSlider, baseLabel) = MakeSliderRow("基础阻尼大小", 0, 100, "25%");
        var (startRow, startName, startSlider, startLabel) = MakeSliderRow("起始行程位置", 0, 80, "10%");
        var (dynRow, dynName, dynSlider, dynLabel) = MakeSliderRow("动态增硬比例", 0, 150, "55%");
        stack.Children.Add(baseRow);
        stack.Children.Add(startRow);
        stack.Children.Add(dynRow);

        _langActions.Add(() =>
        {
            enableChk.Content = Loc.T(titleZh, titleEn);
            testBtn.Content = Loc.T("试阻尼", "Test Damp");
            subBlock.Text = Loc.T(subtitleZh, subtitleEn);
            baseName.Text = Loc.T("基础阻尼大小", "Base Damping");
            startName.Text = Loc.T("起始行程位置", "Start Position");
            dynName.Text = Loc.T("动态增硬比例", "Dynamic Stiffen");
        });

        void Commit()
        {
            if (_loading || _engine is null) return;
            baseLabel.Text = $"{baseSlider.Value:F0}%";
            startLabel.Text = $"{startSlider.Value:F0}%";
            dynLabel.Text = $"{dynSlider.Value:F0}%";

            var p = _engine.CurrentProfile;
            var activeTriggers = p.GetEffectiveTriggers(_activeFamily);
            var updatedDamp = new TriggerDampingConfig
            {
                Enabled = enableChk.IsChecked == true,
                BaseStrength = (float)(baseSlider.Value / 100.0),
                StartPosition = (float)(startSlider.Value / 100.0),
                DynamicStiffening = (float)(dynSlider.Value / 100.0)
            };
            var nextTriggers = setter(activeTriggers, updatedDamp);
            _engine.ApplyProfileHot(p.WithTriggersForFamily(_activeFamily, nextTriggers));
        }

        enableChk.Checked += (_, _) => Commit();
        enableChk.Unchecked += (_, _) => Commit();
        baseSlider.ValueChanged += (_, _) => Commit();
        startSlider.ValueChanged += (_, _) => Commit();
        dynSlider.ValueChanged += (_, _) => Commit();

        _syncActions.Add(root =>
        {
            var c = getter(root);
            enableChk.IsChecked = c.Enabled;
            baseSlider.Value = c.BaseStrength * 100.0;
            startSlider.Value = c.StartPosition * 100.0;
            dynSlider.Value = c.DynamicStiffening * 100.0;
            baseLabel.Text = $"{c.BaseStrength * 100f:F0}%";
            startLabel.Text = $"{c.StartPosition * 100f:F0}%";
            dynLabel.Text = $"{c.DynamicStiffening * 100f:F0}%";
        });

        card.Child = stack;
        host.Children.Add(card);
    }

    private (Grid Row, TextBlock NameBlock, Slider Slider, TextBlock Label) MakeSliderRow(string label, double min, double max, string initial)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });

        var lbl = new TextBlock { Text = label, FontSize = 12, Foreground = (Brush)FindResource("TextSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center };
        var sl = new Slider { Minimum = min, Maximum = max };
        var val = new TextBlock { Text = initial, FontSize = 12, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Right, Foreground = (Brush)FindResource("AccentCyanBrush"), VerticalAlignment = VerticalAlignment.Center };

        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(sl, 1);
        Grid.SetColumn(val, 2);
        g.Children.Add(lbl);
        g.Children.Add(sl);
        g.Children.Add(val);
        return (g, lbl, sl, val);
    }

    private void Global_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _engine is null) return;
        ApplyControllerModePresentation();

        var p = _engine.CurrentProfile;
        var activeTriggers = p.GetEffectiveTriggers(_activeFamily);
        var updated = activeTriggers with
        {
            MasterEnabled = MasterEnabledCheck.IsChecked == true,
            PureVibrationMode = _activeFamily == ControllerFamily.XboxOne || PureVibCheck.IsChecked == true
        };
        _engine.ApplyProfileHot(p.WithTriggersForFamily(_activeFamily, updated));
    }

    private void MasterGain_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _engine is null) return;
        MasterGainVal.Text = $"{MasterGainSlider.Value:F0}%";

        var p = _engine.CurrentProfile;
        var activeTriggers = p.GetEffectiveTriggers(_activeFamily);
        var updated = activeTriggers with { MasterGain = (float)(MasterGainSlider.Value / 100.0) };
        _engine.ApplyProfileHot(p.WithTriggersForFamily(_activeFamily, updated));
    }
}
