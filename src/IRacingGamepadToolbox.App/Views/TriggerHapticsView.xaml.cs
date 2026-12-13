using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IRacingGamepadToolbox.Core.Effects;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Runtime;

namespace IRacingGamepadToolbox.App.Views;

public partial class TriggerHapticsView : UserControl
{
    private ToolboxRuntimeEngine? _engine;
    private bool _loading;
    private bool _dampingSupported = true;

    private readonly Dictionary<string, ProgressBar> _meters = new(StringComparer.Ordinal);
    private readonly List<Action<TriggerHapticsConfig>> _syncActions = [];
    private readonly List<Border> _dampingCards = [];

    public TriggerHapticsView()
    {
        InitializeComponent();
        BuildAllCards();
    }

    public void Attach(ToolboxRuntimeEngine engine)
    {
        _engine = engine;
        LoadFromProfile(engine.CurrentProfile);
    }

    public void LoadFromProfile(AppProfile profile)
    {
        _loading = true;
        var t = profile.Triggers;
        MasterEnabledCheck.IsChecked = t.MasterEnabled;
        PureVibCheck.IsChecked = t.PureVibrationMode;
        MasterGainSlider.Value = t.MasterGain * 100.0;
        MasterGainVal.Text = $"{t.MasterGain * 100f:F0}%";
        foreach (var sync in _syncActions)
            sync(t);
        ApplyDampingCapabilityState();
        _loading = false;
    }

    public void UpdateSnapshot(RuntimeSnapshot snap)
    {
        foreach (var (nodeId, bar) in _meters)
        {
            if (snap.NodeMeters.TryGetValue(nodeId, out float val))
                bar.Value = val * 100.0;
        }

        bool supported = !snap.BackendConnected || snap.BackendCapabilities.HasAdaptiveResistance;
        if (supported != _dampingSupported)
        {
            _dampingSupported = supported;
            ApplyDampingCapabilityState();
        }
    }

    private void ApplyDampingCapabilityState()
    {
        bool pureVib = PureVibCheck.IsChecked == true;
        XboxCapabilityBanner.Visibility = _dampingSupported ? Visibility.Collapsed : Visibility.Visible;
        foreach (var card in _dampingCards)
        {
            card.IsEnabled = _dampingSupported && !pureVib;
            card.Opacity = (_dampingSupported && !pureVib) ? 1.0 : 0.42;
        }
    }

    private void BuildAllCards()
    {
        // L2 / LT Brake (4 cards)
        AddVibrationCard(LeftTriggerCardsHost, EffectIds.L2Abs, "1. 原生 ABS 激活弹脚", "BrakeABSactive / CutPct",
            t => t.LeftTrigger.AbsPulse, (t, v) => t with { LeftTrigger = t.LeftTrigger with { AbsPulse = v } }, showPulseMs: false);
        AddVibrationCard(LeftTriggerCardsHost, EffectIds.L2NonAbsLockup, "2. 非 ABS 轮胎抱死抖动", "适配方程式 / 保时捷杯减速度抱死估算",
            t => t.LeftTrigger.NonAbsLockup, (t, v) => t with { LeftTrigger = t.LeftTrigger with { NonAbsLockup = v } }, showPulseMs: false);
        AddVibrationCard(LeftTriggerCardsHost, EffectIds.L2BrakeOnKerb, "3. 制动压路肩抖动", "踩刹车叠加四轮避震高频冲击",
            t => t.LeftTrigger.BrakeOnKerb, (t, v) => t with { LeftTrigger = t.LeftTrigger with { BrakeOnKerb = v } }, showPulseMs: false);
        AddDampingCard(LeftTriggerCardsHost, EffectIds.L2ProgressiveDamping, "4. 渐进式刹车基础阻尼（仅DS5）", "模拟真实刹车脚感随制动压力渐进变硬",
            t => t.LeftTrigger.ProgressiveDamping, (t, v) => t with { LeftTrigger = t.LeftTrigger with { ProgressiveDamping = v } });

        // R2 / RT Throttle (6 cards)
        AddVibrationCard(RightTriggerCardsHost, EffectIds.R2TractionControl, "1. TC 牵引力控制介入", "ThrottleRaw - Throttle 电子限扭脉冲",
            t => t.RightTrigger.TractionControl, (t, v) => t with { RightTrigger = t.RightTrigger with { TractionControl = v } }, showPulseMs: false);
        AddVibrationCard(RightTriggerCardsHost, EffectIds.R2Wheelspin, "2. 驱动轮空转打滑", "后轮转速超前与抓地丧失警示",
            t => t.RightTrigger.Wheelspin, (t, v) => t with { RightTrigger = t.RightTrigger with { Wheelspin = v } }, showPulseMs: false);
        AddVibrationCard(RightTriggerCardsHost, EffectIds.R2PowerOversteer, "3. 出弯动力甩尾警示", "后轴偏航角速度发散 + 给油联动",
            t => t.RightTrigger.PowerOversteer, (t, v) => t with { RightTrigger = t.RightTrigger with { PowerOversteer = v } }, showPulseMs: false);
        AddVibrationCard(RightTriggerCardsHost, EffectIds.R2GearShiftKick, "4. 换挡瞬间机械顿挫脉冲", "Gear 切换瞬间清脆一脚机械反馈",
            t => t.RightTrigger.GearShiftKick, (t, v) => t with { RightTrigger = t.RightTrigger with { GearShiftKick = v } }, showPulseMs: true);
        AddVibrationCard(RightTriggerCardsHost, EffectIds.R2RedlineCue, "5. 接近红线 / 换挡提示灯高频提醒", "ShiftIndicatorPct 高频触觉换挡灯",
            t => t.RightTrigger.RedlineCue, (t, v) => t with { RightTrigger = t.RightTrigger with { RedlineCue = v } }, showPulseMs: false);
        AddDampingCard(RightTriggerCardsHost, EffectIds.R2ThrottleDamping, "6. 油门基础阻尼与抓地极限变重（仅DS5）", "弯中临近摩擦圆极限时油门变重提醒收油",
            t => t.RightTrigger.ThrottleDamping, (t, v) => t with { RightTrigger = t.RightTrigger with { ThrottleDamping = v } });
    }

    private void AddVibrationCard(
        Panel host,
        string nodeId,
        string title,
        string subtitle,
        Func<TriggerHapticsConfig, TriggerVibrationEffectConfig> getter,
        Func<TriggerHapticsConfig, TriggerVibrationEffectConfig, TriggerHapticsConfig> setter,
        bool showPulseMs)
    {
        var card = new Border { Style = (Style)FindResource("StudioCard"), Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(14, 11, 14, 11) };
        var stack = new StackPanel();

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var enableChk = new CheckBox { Content = title, FontWeight = FontWeights.SemiBold, FontSize = 13 };
        var testBtn = new Button { Content = "试震", Style = (Style)FindResource("SubtleButton"), Padding = new Thickness(10, 3, 10, 3), FontSize = 11.5 };
        DockPanel.SetDock(testBtn, Dock.Right);
        testBtn.Click += (_, _) => _engine?.TriggerNodeTest(nodeId);
        header.Children.Add(testBtn);
        header.Children.Add(enableChk);
        stack.Children.Add(header);

        stack.Children.Add(new TextBlock { Text = subtitle, FontSize = 11, Foreground = (Brush)FindResource("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 6) });

        var meter = new ProgressBar
        {
            Height = 6,
            Maximum = 100,
            Background = new SolidColorBrush(Color.FromRgb(13, 16, 23)),
            Foreground = (Brush)FindResource("AccentCyanBrush"),
            BorderThickness = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 8)
        };
        _meters[nodeId] = meter;
        stack.Children.Add(meter);

        var (gainRow, gainSlider, gainLabel) = MakeCompactSlider("强度", 0, 200, "100%");
        var (threshRow, threshSlider, threshLabel) = MakeCompactSlider("触发阈值", 0, 95, "8%");
        var (freqRow, freqSlider, freqLabel) = MakeCompactSlider("峰值频率", 8, 40, "34 Hz");
        stack.Children.Add(gainRow);
        stack.Children.Add(threshRow);
        stack.Children.Add(freqRow);

        Slider? pulseSlider = null;
        TextBlock? pulseLabel = null;
        if (showPulseMs)
        {
            var (pRow, pSl, pLb) = MakeCompactSlider("顿挫脉冲时长", 30, 220, "85 ms");
            pulseSlider = pSl;
            pulseLabel = pLb;
            stack.Children.Add(pRow);
        }

        void Commit()
        {
            if (_loading || _engine is null) return;
            gainLabel.Text = $"{gainSlider.Value:F0}%";
            threshLabel.Text = $"{threshSlider.Value:F0}%";
            freqLabel.Text = $"{freqSlider.Value:F0} Hz";
            if (pulseSlider is not null && pulseLabel is not null)
                pulseLabel.Text = $"{pulseSlider.Value:F0} ms";

            var p = _engine.CurrentProfile;
            var cur = getter(p.Triggers);
            float maxHz = (float)freqSlider.Value;
            float minHz = Math.Min(cur.MinFrequencyHz, maxHz);
            var updated = cur with
            {
                Enabled = enableChk.IsChecked == true,
                Gain = (float)(gainSlider.Value / 100.0),
                Threshold = (float)(threshSlider.Value / 100.0),
                MinFrequencyHz = minHz,
                MaxFrequencyHz = maxHz,
                PulseDurationMs = pulseSlider is not null ? (float)pulseSlider.Value : cur.PulseDurationMs
            };
            _engine.ApplyProfileHot(p with { Triggers = setter(p.Triggers, updated) });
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
        string title,
        string subtitle,
        Func<TriggerHapticsConfig, TriggerDampingConfig> getter,
        Func<TriggerHapticsConfig, TriggerDampingConfig, TriggerHapticsConfig> setter)
    {
        var card = new Border
        {
            Style = (Style)FindResource("StudioCard"),
            Margin = new Thickness(0, 0, 0, 10),
            Padding = new Thickness(14, 11, 14, 11),
            BorderBrush = new SolidColorBrush(Color.FromRgb(42, 82, 108))
        };
        _dampingCards.Add(card);
        var stack = new StackPanel();

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var enableChk = new CheckBox { Content = title, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = (Brush)FindResource("AccentCyanBrush") };
        var testBtn = new Button { Content = "试阻尼", Style = (Style)FindResource("SubtleButton"), Padding = new Thickness(10, 3, 10, 3), FontSize = 11.5 };
        DockPanel.SetDock(testBtn, Dock.Right);
        testBtn.Click += (_, _) => _engine?.TriggerNodeTest(nodeId);
        header.Children.Add(testBtn);
        header.Children.Add(enableChk);
        stack.Children.Add(header);

        stack.Children.Add(new TextBlock { Text = subtitle, FontSize = 11, Foreground = (Brush)FindResource("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 6) });

        var meter = new ProgressBar
        {
            Height = 6,
            Maximum = 100,
            Background = new SolidColorBrush(Color.FromRgb(13, 16, 23)),
            Foreground = (Brush)FindResource("AccentAmberBrush"),
            BorderThickness = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 8)
        };
        _meters[nodeId] = meter;
        stack.Children.Add(meter);

        var (baseRow, baseSlider, baseLabel) = MakeCompactSlider("基础阻尼大小", 0, 100, "25%");
        var (startRow, startSlider, startLabel) = MakeCompactSlider("起始行程位置", 0, 80, "10%");
        var (dynRow, dynSlider, dynLabel) = MakeCompactSlider("动态增硬比例", 0, 150, "55%");
        stack.Children.Add(baseRow);
        stack.Children.Add(startRow);
        stack.Children.Add(dynRow);

        void Commit()
        {
            if (_loading || _engine is null) return;
            baseLabel.Text = $"{baseSlider.Value:F0}%";
            startLabel.Text = $"{startSlider.Value:F0}%";
            dynLabel.Text = $"{dynSlider.Value:F0}%";

            var p = _engine.CurrentProfile;
            var updated = new TriggerDampingConfig
            {
                Enabled = enableChk.IsChecked == true,
                BaseStrength = (float)(baseSlider.Value / 100.0),
                StartPosition = (float)(startSlider.Value / 100.0),
                DynamicStiffening = (float)(dynSlider.Value / 100.0)
            };
            _engine.ApplyProfileHot(p with { Triggers = setter(p.Triggers, updated) });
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

    private (Grid Row, Slider Slider, TextBlock Label) MakeCompactSlider(string label, double min, double max, string initial)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });

        var lbl = new TextBlock { Text = label, FontSize = 11.5, Foreground = (Brush)FindResource("TextSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center };
        var sl = new Slider { Minimum = min, Maximum = max };
        var val = new TextBlock { Text = initial, FontSize = 11.5, TextAlignment = TextAlignment.Right, Foreground = (Brush)FindResource("AccentCyanBrush"), VerticalAlignment = VerticalAlignment.Center };

        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(sl, 1);
        Grid.SetColumn(val, 2);
        g.Children.Add(lbl);
        g.Children.Add(sl);
        g.Children.Add(val);
        return (g, sl, val);
    }

    private void Global_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _engine is null) return;
        ApplyDampingCapabilityState();
        var p = _engine.CurrentProfile;
        _engine.ApplyProfileHot(p with
        {
            Triggers = p.Triggers with
            {
                MasterEnabled = MasterEnabledCheck.IsChecked == true,
                PureVibrationMode = PureVibCheck.IsChecked == true
            }
        });
    }

    private void MasterGain_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _engine is null) return;
        MasterGainVal.Text = $"{MasterGainSlider.Value:F0}%";
        var p = _engine.CurrentProfile;
        _engine.ApplyProfileHot(p with { Triggers = p.Triggers with { MasterGain = (float)(MasterGainSlider.Value / 100.0) } });
    }
}
