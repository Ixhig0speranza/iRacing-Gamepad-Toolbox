using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IRacingGamepadToolbox.Core.Effects;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Runtime;

namespace IRacingGamepadToolbox.App.Views;

public partial class BodyRumbleView : UserControl
{
    private ToolboxRuntimeEngine? _engine;
    private bool _loading;
    private int _channelCount;
    private readonly Dictionary<string, ProgressBar> _meters = new(StringComparer.Ordinal);
    private readonly List<Action<BodyRumbleConfig>> _syncActions = [];

    public BodyRumbleView()
    {
        InitializeComponent();
        BuildAllMixerChannels();
    }

    public void Attach(ToolboxRuntimeEngine engine)
    {
        _engine = engine;
        LoadFromProfile(engine.CurrentProfile);
    }

    public void LoadFromProfile(AppProfile profile)
    {
        _loading = true;
        var b = profile.Body;
        BodyMasterCheck.IsChecked = b.MasterEnabled;
        MasterGainSlider.Value = b.MasterGain * 100.0;
        LeftGainSlider.Value = b.LeftLowMotorGain * 100.0;
        RightGainSlider.Value = b.RightHighMotorGain * 100.0;
        GammaSlider.Value = b.ResponseGamma;
        SmoothMsSlider.Value = b.SmoothingTimeMs;
        LowSpeedSlider.Value = b.LowSpeedMuteKph;

        SpatialPanCheck.IsChecked = b.EnableLeftRightSpatialPan;
        KerbPanSlider.Value = b.KerbImpactPanStrength * 100.0;
        SlipPanSlider.Value = b.TireSlipPanStrength * 100.0;
        AsymCompSlider.Value = b.AsymmetricMotorCompensation * 100.0;

        UpdateGlobalLabels();
        foreach (var sync in _syncActions)
            sync(b);
        _loading = false;
    }

    public void UpdateSnapshot(RuntimeSnapshot snap)
    {
        float leftPct = snap.OutputFrame.BodyLowMotor * 100f;
        float rightPct = snap.OutputFrame.BodyHighMotor * 100f;
        LiveLeftMotorBar.Value = leftPct;
        LiveLeftMotorVal.Text = $"{leftPct:F0}%";
        LiveRightMotorBar.Value = rightPct;
        LiveRightMotorVal.Text = $"{rightPct:F0}%";
        foreach (var (nodeId, bar) in _meters)
        {
            if (snap.NodeMeters.TryGetValue(nodeId, out float val))
                bar.Value = val * 100.0;
        }
    }

    private void BuildAllMixerChannels()
    {
        AddChannel(EffectIds.BodyGripTension, "1. 轮胎抓地极限张力", "弯中渐进载荷与摩擦圆利用率", b => b.GripTension, (b, v) => b with { GripTension = v });
        AddChannel(EffectIds.BodyUndersteer, "2. 前轮转向不足 / 推头", "前轮打角超限与侧向抓地饱和", b => b.Understeer, (b, v) => b with { Understeer = v });
        AddChannel(EffectIds.BodyOversteer, "3. 后轮转向过度 / 甩尾", "横摆角速度发散与车尾滑移", b => b.Oversteer, (b, v) => b with { Oversteer = v });
        AddChannel(EffectIds.BodyBrakeLockupAbs, "4. 刹车抱死 / ABS 联动", "车身同步感受重刹锁死与 ABS 介入", b => b.BrakeLockupAbs, (b, v) => b with { BrakeLockupAbs = v });
        AddChannel(EffectIds.BodyWheelspin, "5. 驱动轮加速空转", "出弯给油过多导致驱动轮打滑", b => b.Wheelspin, (b, v) => b with { Wheelspin = v });
        AddChannel(EffectIds.BodyTireScrub, "6. 轮胎偏航拖拽 / 磨胎", "高速侧偏磨胎纹理", b => b.TireScrub, (b, v) => b with { TireScrub = v });
        AddChannel(EffectIds.BodyKerbAndOffTrack, "7. 路肩波纹与压草 / 砂石", "四轮避震精确左右独立定位", b => b.KerbAndOffTrack, (b, v) => b with { KerbAndOffTrack = v });
        AddChannel(EffectIds.BodySuspensionImpact, "8. 悬架垂向冲击与颠簸", "过坑、落地与起伏垂向冲击能量", b => b.SuspensionImpact, (b, v) => b with { SuspensionImpact = v });
        AddChannel(EffectIds.BodyEngineRpm, "9. 引擎转速质感", "随转速渐变的引擎脉动底感", b => b.EngineRpm, (b, v) => b with { EngineRpm = v });
        AddChannel(EffectIds.BodyBrakePitchLoad, "10. 重刹车身俯仰载荷", "大力减速重心前移厚重体感", b => b.BrakePitchLoad, (b, v) => b with { BrakePitchLoad = v });
    }

    private void AddChannel(
        string nodeId,
        string title,
        string desc,
        Func<BodyRumbleConfig, BodyEffectConfig> getter,
        Func<BodyRumbleConfig, BodyEffectConfig, BodyRumbleConfig> setter)
    {
        var host = (_channelCount++ % 2 == 0) ? LeftMixerColumn : RightMixerColumn;
        var card = new Border { Style = (Style)FindResource("StudioCard"), Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(18, 14, 18, 14) };
        var stack = new StackPanel();

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var enableChk = new CheckBox { Content = title, FontWeight = FontWeights.SemiBold, FontSize = 13.5 };
        var testBtn = new Button { Content = "试震", Style = (Style)FindResource("SubtleButton"), Padding = new Thickness(12, 4, 12, 4), FontSize = 11.5 };
        DockPanel.SetDock(testBtn, Dock.Right);
        testBtn.Click += (_, _) => _engine?.TriggerNodeTest(nodeId);
        top.Children.Add(testBtn);
        top.Children.Add(enableChk);
        stack.Children.Add(top);

        stack.Children.Add(new TextBlock { Text = desc, FontSize = 12, Foreground = (Brush)FindResource("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 10) });

        var meter = new ProgressBar
        {
            Height = 6,
            Maximum = 100,
            Foreground = (Brush)FindResource("AccentGreenBrush"),
            Margin = new Thickness(0, 0, 0, 12)
        };
        _meters[nodeId] = meter;
        stack.Children.Add(meter);

        var gainGrid = new Grid { Margin = new Thickness(0, 3, 0, 4) };
        gainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        gainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        gainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        var gainTitle = new TextBlock { Text = "强度增益", FontSize = 12, Foreground = (Brush)FindResource("TextSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center };
        var gainSlider = new Slider { Minimum = 0, Maximum = 200 };
        var gainLabel = new TextBlock { Text = "100%", FontSize = 12, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Right, Foreground = (Brush)FindResource("AccentCyanBrush"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(gainTitle, 0); Grid.SetColumn(gainSlider, 1); Grid.SetColumn(gainLabel, 2);
        gainGrid.Children.Add(gainTitle); gainGrid.Children.Add(gainSlider); gainGrid.Children.Add(gainLabel);
        stack.Children.Add(gainGrid);

        var balGrid = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        balGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        balGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        balGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        var balTitle = new TextBlock { Text = "低频 ↔ 高频", FontSize = 12, Foreground = (Brush)FindResource("TextSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center };
        var balSlider = new Slider { Minimum = 0, Maximum = 100 };
        var balLabel = new TextBlock { Text = "50%", FontSize = 12, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Right, Foreground = (Brush)FindResource("AccentAmberBrush"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(balTitle, 0); Grid.SetColumn(balSlider, 1); Grid.SetColumn(balLabel, 2);
        balGrid.Children.Add(balTitle); balGrid.Children.Add(balSlider); balGrid.Children.Add(balLabel);
        stack.Children.Add(balGrid);

        void Commit()
        {
            if (_loading || _engine is null) return;
            gainLabel.Text = $"{gainSlider.Value:F0}%";
            balLabel.Text = $"{balSlider.Value:F0}%";
            var p = _engine.CurrentProfile;
            var updated = new BodyEffectConfig
            {
                Enabled = enableChk.IsChecked == true,
                Gain = (float)(gainSlider.Value / 100.0),
                HighLowBalance = (float)(balSlider.Value / 100.0)
            };
            _engine.ApplyProfileHot(p with { Body = setter(p.Body, updated) });
        }

        enableChk.Checked += (_, _) => Commit();
        enableChk.Unchecked += (_, _) => Commit();
        gainSlider.ValueChanged += (_, _) => Commit();
        balSlider.ValueChanged += (_, _) => Commit();

        _syncActions.Add(root =>
        {
            var c = getter(root);
            enableChk.IsChecked = c.Enabled;
            gainSlider.Value = c.Gain * 100.0;
            balSlider.Value = c.HighLowBalance * 100.0;
            gainLabel.Text = $"{c.Gain * 100f:F0}%";
            balLabel.Text = $"{c.HighLowBalance * 100f:F0}%";
        });

        card.Child = stack;
        host.Children.Add(card);
    }

    private void Global_Changed(object sender, RoutedEventArgs e) => CommitGlobal();
    private void GlobalSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => CommitGlobal();

    private void CommitGlobal()
    {
        if (_loading || _engine is null) return;
        UpdateGlobalLabels();
        var p = _engine.CurrentProfile;
        _engine.ApplyProfileHot(p with
        {
            Body = p.Body with
            {
                MasterEnabled = BodyMasterCheck.IsChecked == true,
                MasterGain = (float)(MasterGainSlider.Value / 100.0),
                LeftLowMotorGain = (float)(LeftGainSlider.Value / 100.0),
                RightHighMotorGain = (float)(RightGainSlider.Value / 100.0),
                ResponseGamma = (float)GammaSlider.Value,
                SmoothingTimeMs = (float)SmoothMsSlider.Value,
                LowSpeedMuteKph = (float)LowSpeedSlider.Value,
                EnableLeftRightSpatialPan = SpatialPanCheck.IsChecked == true,
                KerbImpactPanStrength = (float)(KerbPanSlider.Value / 100.0),
                TireSlipPanStrength = (float)(SlipPanSlider.Value / 100.0),
                AsymmetricMotorCompensation = (float)(AsymCompSlider.Value / 100.0)
            }
        });
    }

    private void UpdateGlobalLabels()
    {
        MasterGainVal.Text = $"{MasterGainSlider.Value:F0}%";
        LeftGainVal.Text = $"{LeftGainSlider.Value:F0}%";
        RightGainVal.Text = $"{RightGainSlider.Value:F0}%";
        GammaVal.Text = $"{GammaSlider.Value:F2}";
        SmoothMsVal.Text = $"{SmoothMsSlider.Value:F0} ms";
        LowSpeedVal.Text = $"{LowSpeedSlider.Value:F0} km/h";
        KerbPanVal.Text = $"{KerbPanSlider.Value:F0}%";
        SlipPanVal.Text = $"{SlipPanSlider.Value:F0}%";
        AsymCompVal.Text = $"{AsymCompSlider.Value:F0}%";
    }
}
