using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Core.Profiles;
using IRacingGamepadToolbox.Runtime;

namespace IRacingGamepadToolbox.App.Views;

public partial class ProfilesSettingsView : UserControl
{
    private const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "IRacingGamepadToolbox";

    private ToolboxRuntimeEngine? _engine;
    private bool _loading;
    private int _lastLogCount = -1;

    public event Action<AppProfile>? ProfileSelectionChanged;

    public ProfilesSettingsView()
    {
        InitializeComponent();
    }

    public void Attach(ToolboxRuntimeEngine engine)
    {
        _engine = engine;
        ReloadAll();
    }

    public void ReloadAll()
    {
        if (_engine is null) return;
        _loading = true;

        var profiles = _engine.Store.Profiles;
        ProfileListBox.Items.Clear();
        int activeIdx = 0;
        for (int i = 0; i < profiles.Count; i++)
        {
            ProfileListBox.Items.Add(profiles[i].Name);
            if (string.Equals(profiles[i].Id, _engine.CurrentProfile.Id, StringComparison.OrdinalIgnoreCase))
                activeIdx = i;
        }
        ProfileListBox.SelectedIndex = activeIdx;
        UpdateSelectedProfileInfo(_engine.CurrentProfile);

        var s = _engine.CurrentSettings;
        AutoSwitchCarCheck.IsChecked = s.AutoSwitchProfileByCar;
        MinimizeTrayCheck.IsChecked = s.MinimizeToTray;
        StartWithWinCheck.IsChecked = s.StartWithWindows;

        _loading = false;
        RefreshLog();
    }

    public void RefreshLog()
    {
        if (_engine is null) return;
        var entries = _engine.Log.Snapshot();
        if (entries.Count == _lastLogCount)
            return;
        _lastLogCount = entries.Count;
        LogTextBox.Text = _engine.Log.ExportText();
        LogTextBox.ScrollToEnd();
    }

    private void UpdateSelectedProfileInfo(AppProfile p)
    {
        ProfileDescriptionText.Text = string.IsNullOrWhiteSpace(p.Description) ? "自定义预设" : p.Description;
        ProfileKeywordsText.Text = p.CarMatchKeywords.Count > 0
            ? $"自动匹配车型关键字: {string.Join(", ", p.CarMatchKeywords)}"
            : "自动匹配车型关键字: 无";

        bool isBuiltIn = BuiltInProfiles.IsBuiltInId(p.Id);
        DeleteProfileBtn.IsEnabled = !isBuiltIn;
        DeleteProfileBtn.ToolTip = isBuiltIn ? "内置预设不可删除，仅支持删除新建或复制的自定义预设" : "删除当前选中的自定义预设";
    }

    private void ProfileListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _engine is null || ProfileListBox.SelectedIndex < 0)
            return;

        // Preserve user's explicit virtual remapper toggle when switching presets
        bool keepRemapperState = _engine.CurrentProfile.Input.EnableVirtualRemapper;
        var chosen = _engine.Store.Profiles[ProfileListBox.SelectedIndex];
        if (chosen.Input.EnableVirtualRemapper != keepRemapperState)
            chosen = chosen with { Input = chosen.Input with { EnableVirtualRemapper = keepRemapperState } };

        _engine.ApplyProfileHot(chosen, persist: true);
        UpdateSelectedProfileInfo(chosen);
        ProfileSelectionChanged?.Invoke(chosen);
    }

    private void NewProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;

        int nextIndex = 1;
        while (_engine.Store.Profiles.Any(p => string.Equals(p.Name, $"自定义预设 {nextIndex}", StringComparison.OrdinalIgnoreCase)))
            nextIndex++;

        if (!ShowNewPresetDialog($"自定义预设 {nextIndex}", _engine.CurrentProfile.Name, out string presetName, out bool useCurrentAsBase))
            return;

        bool keepRemapperState = _engine.CurrentProfile.Input.EnableVirtualRemapper;
        AppProfile template = useCurrentAsBase ? _engine.CurrentProfile : BuiltInProfiles.CreateIRacingNative();
        string id = $"custom-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}";
        var created = template with
        {
            Id = id,
            Name = presetName,
            Description = useCurrentAsBase ? $"基于「{_engine.CurrentProfile.Name}」新建的自定义预设。" : "基于「默认」模板新建的自定义预设。",
            CarMatchKeywords = [],
            Input = template.Input with { EnableVirtualRemapper = keepRemapperState }
        };

        _engine.ApplyProfileHot(created, persist: true);
        _engine.Log.Info("Profile", $"新建预设: {created.Name}");
        ReloadAll();
        ProfileSelectionChanged?.Invoke(created);
    }

    private void DuplicateProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        var cur = _engine.CurrentProfile;
        string id = $"custom-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}";
        var copy = cur with
        {
            Id = id,
            Name = $"{cur.Name} · 副本",
            Description = $"基于「{cur.Name}」复制创建的自定义预设。",
            CarMatchKeywords = []
        };
        _engine.ApplyProfileHot(copy, persist: true);
        _engine.Log.Info("Profile", $"复制预设: {copy.Name}");
        ReloadAll();
        ProfileSelectionChanged?.Invoke(copy);
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        var cur = _engine.CurrentProfile;
        if (BuiltInProfiles.IsBuiltInId(cur.Id))
        {
            MessageBox.Show("内置预设不可删除，仅支持删除用户新建或复制的自定义预设。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"确定删除自定义预设「{cur.Name}」吗？此操作无法撤销。",
            "删除预设",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        bool keepRemapperState = cur.Input.EnableVirtualRemapper;
        if (!_engine.Store.DeleteProfile(cur.Id))
            return;

        var fallback = _engine.Store.GetActiveProfile();
        if (fallback.Input.EnableVirtualRemapper != keepRemapperState)
            fallback = fallback with { Input = fallback.Input with { EnableVirtualRemapper = keepRemapperState } };

        _engine.ApplyProfileHot(fallback, persist: true);
        _engine.Log.Info("Profile", $"已删除预设: {cur.Name}，当前切换为: {fallback.Name}");
        ReloadAll();
        ProfileSelectionChanged?.Invoke(fallback);
    }

    private bool ShowNewPresetDialog(string defaultName, string currentProfileName, out string chosenName, out bool useCurrentAsBase)
    {
        chosenName = defaultName;
        useCurrentAsBase = false;

        var owner = Window.GetWindow(this);
        var dlg = new Window
        {
            Title = "新建预设",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = owner is not null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            Background = new SolidColorBrush(Color.FromRgb(12, 12, 16)),
            Foreground = (Brush)FindResource("TextPrimaryBrush")
        };

        var rootBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(12, 12, 16)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(42, 42, 52)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(20)
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "新建预设",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 14)
        });

        stack.Children.Add(new TextBlock
        {
            Text = "预设名称",
            FontSize = 12,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(0, 0, 0, 6)
        });

        var nameBox = new TextBox { Text = defaultName, Margin = new Thickness(0, 0, 0, 14) };
        stack.Children.Add(nameBox);

        stack.Children.Add(new TextBlock
        {
            Text = "初始模板",
            FontSize = 12,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(0, 0, 0, 6)
        });

        var templateCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 18) };
        templateCombo.Items.Add("从「默认」模板新建");
        templateCombo.Items.Add($"基于当前「{currentProfileName}」新建");
        templateCombo.SelectedIndex = 0;
        stack.Children.Add(templateCombo);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button
        {
            Content = "取消",
            Style = (Style)FindResource("SubtleButton"),
            IsCancel = true,
            Padding = new Thickness(16, 7, 16, 7),
            Margin = new Thickness(0, 0, 10, 0)
        };
        var okBtn = new Button
        {
            Content = "创建",
            Style = (Style)FindResource("AccentButton"),
            IsDefault = true,
            Padding = new Thickness(18, 7, 18, 7)
        };

        okBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text))
            {
                MessageBox.Show(dlg, "请输入有效的预设名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dlg.DialogResult = true;
        };

        btnRow.Children.Add(cancelBtn);
        btnRow.Children.Add(okBtn);
        stack.Children.Add(btnRow);
        rootBorder.Child = stack;
        dlg.Content = rootBorder;
        dlg.Loaded += (_, _) =>
        {
            nameBox.Focus();
            nameBox.SelectAll();
        };

        if (dlg.ShowDialog() == true)
        {
            chosenName = nameBox.Text.Trim();
            useCurrentAsBase = templateCombo.SelectedIndex == 1;
            return true;
        }

        return false;
    }

    private void ImportJson_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        var dlg = new OpenFileDialog { Filter = "JSON 配置文件 (*.json)|*.json", Title = "导入 iRacing 手柄工具箱 预设" };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var imported = ProfileStore.ImportProfileJson(File.ReadAllText(dlg.FileName));
            if (imported is null)
            {
                MessageBox.Show("JSON 文件格式无效。", "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _engine.ApplyProfileHot(imported, persist: true);
            ReloadAll();
            ProfileSelectionChanged?.Invoke(imported);
            _engine.Log.Info("Profile", $"成功导入预设: {imported.Name}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导入失败: {ex.Message}", "导入失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        var cur = _engine.CurrentProfile;
        var dlg = new SaveFileDialog
        {
            Filter = "JSON 配置文件 (*.json)|*.json",
            FileName = $"{cur.Id}.json",
            Title = "导出当前预设 JSON"
        };
        if (dlg.ShowDialog() != true) return;

        File.WriteAllText(dlg.FileName, ProfileStore.ExportProfileJson(cur));
        _engine.Log.Info("Profile", $"已导出预设到: {dlg.FileName}");
    }

    private void ResetBuiltIn_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        var cur = _engine.CurrentProfile;
        var builtIn = BuiltInProfiles.CreateAll().FirstOrDefault(p => string.Equals(p.Id, cur.Id, StringComparison.OrdinalIgnoreCase));
        if (builtIn is null)
        {
            MessageBox.Show("当前选中的是用户自定义预设，内置预设才支持恢复出厂参数。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _engine.ApplyProfileHot(builtIn, persist: true);
        ReloadAll();
        ProfileSelectionChanged?.Invoke(builtIn);
    }

    private void Settings_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _engine is null) return;
        _engine.UpdateSettingsHot(_engine.CurrentSettings with
        {
            AutoSwitchProfileByCar = AutoSwitchCarCheck.IsChecked == true,
            MinimizeToTray = MinimizeTrayCheck.IsChecked == true
        });
    }

    private void Autostart_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _engine is null) return;
        bool enable = StartWithWinCheck.IsChecked == true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegKey, writable: true);
            if (key is not null)
            {
                if (enable && !string.IsNullOrWhiteSpace(Environment.ProcessPath))
                    key.SetValue(RunValueName, $"\"{Environment.ProcessPath}\"");
                else
                    key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            _engine.Log.Warn("Autostart", $"写入开机自启注册表失败: {ex.Message}");
        }

        _engine.UpdateSettingsHot(_engine.CurrentSettings with { StartWithWindows = enable });
    }

    private void ExportLog_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        var dlg = new SaveFileDialog
        {
            Filter = "日志文件 (*.log;*.txt)|*.log;*.txt",
            FileName = $"IRacingGamepadToolbox_{DateTime.Now:yyyyMMdd_HHmmss}.log",
            Title = "导出诊断日志"
        };
        if (dlg.ShowDialog() != true) return;
        _engine.Log.ExportToFile(dlg.FileName);
        _engine.Log.Info("Diagnostics", $"诊断日志已导出到: {dlg.FileName}");
    }
}
