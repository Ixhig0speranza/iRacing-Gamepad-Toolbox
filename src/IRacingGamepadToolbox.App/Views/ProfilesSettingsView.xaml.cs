using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using IRacingGamepadToolbox.App.Services;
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
        ApplyLanguage();
    }

    public void Attach(ToolboxRuntimeEngine engine)
    {
        _engine = engine;
        ReloadAll();
        ApplyLanguage();
    }

    public void ApplyLanguage()
    {
        ProfileMgmtTitle.Text = Loc.T("预设管理", "Profile Management");
        AutoSwitchCarCheck.Content = Loc.T("按 iRacing 车型自动切换预设", "Auto-switch profile by iRacing car");
        NewProfileBtn.Content = Loc.T("新建预设", "New Profile");
        DuplicateProfileBtn.Content = Loc.T("复制预设", "Duplicate");
        DeleteProfileBtn.Content = Loc.T("删除预设", "Delete");
        ImportJsonBtn.Content = Loc.T("导入 JSON", "Import JSON");
        ExportJsonBtn.Content = Loc.T("导出 JSON", "Export JSON");
        ResetBuiltInBtn.Content = Loc.T("恢复默认", "Reset Default");

        SystemSettingsTitle.Text = Loc.T("系统设置", "System Settings");
        RuntimeSettingsTitle.Text = Loc.T("运行设置", "Runtime");
        MinimizeTrayCheck.Content = Loc.T("关闭窗口时最小化到系统托盘", "Minimize to system tray on close");
        StartWithWinCheck.Content = Loc.T("Windows 开机自动启动", "Start with Windows");

        RouteNotesTitle.Text = Loc.T("通道说明", "Route Notes");
        RouteNoteDs5.Text = Loc.T(
            "• DS5：原生 USB / 蓝牙直连，支持机身双音圈、自适应物理阻尼与变频扳机振动，无需第三方映射软件。",
            "• DS5: Native USB / Bluetooth direct link with dual voice-coil grips, adaptive trigger damping, and variable-frequency trigger rumble.");
        RouteNoteXbox.Text = Loc.T(
            "• Xbox One：有线 / 2.4G / 蓝牙统一原生四马达直驱，全屏后台稳定输出 LT / RT 扳机脉冲。",
            "• Xbox One: Unified wired / 2.4G / Bluetooth native HID 0x03 4-motor output with background-safe LT / RT impulse trigger pulses.");
        RouteNoteXInput.Text = Loc.T(
            "• 通用Xinput：兼容 Xbox 360 及普通两马达手柄，输出左右独立机身震动。",
            "• Generic XInput: Compatible with Xbox 360 and standard 2-motor controllers for independent left/right grip rumble.");

        LogViewerTitle.Text = Loc.T("日志查看", "Diagnostics Log");
        ExportLogBtn.Content = Loc.T("导出日志", "Export Log");

        if (_engine is not null)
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
            ProfileListBox.Items.Add(Loc.PresetName(profiles[i]));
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
        ProfileDescriptionText.Text = Loc.PresetDescription(p);
        ProfileKeywordsText.Text = p.CarMatchKeywords.Count > 0
            ? Loc.T($"自动匹配车型关键字: {string.Join(", ", p.CarMatchKeywords)}", $"Auto-match car keywords: {string.Join(", ", p.CarMatchKeywords)}")
            : Loc.T("自动匹配车型关键字: 无", "Auto-match car keywords: None");

        bool isBuiltIn = BuiltInProfiles.IsBuiltInId(p.Id);
        DeleteProfileBtn.IsEnabled = !isBuiltIn;
        DeleteProfileBtn.ToolTip = isBuiltIn
            ? Loc.T("内置预设不可删除，仅支持删除新建或复制的自定义预设", "Built-in presets cannot be deleted; only custom presets can be removed")
            : Loc.T("删除当前选中的自定义预设", "Delete the currently selected custom preset");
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

        string basePrefix = Loc.T("自定义预设", "Custom Profile");
        int nextIndex = 1;
        while (_engine.Store.Profiles.Any(p => string.Equals(p.Name, $"{basePrefix} {nextIndex}", StringComparison.OrdinalIgnoreCase)))
            nextIndex++;

        string currentDisplay = Loc.PresetName(_engine.CurrentProfile);
        if (!ShowNewPresetDialog($"{basePrefix} {nextIndex}", currentDisplay, out string presetName, out bool useCurrentAsBase))
            return;

        bool keepRemapperState = _engine.CurrentProfile.Input.EnableVirtualRemapper;
        AppProfile template = useCurrentAsBase ? _engine.CurrentProfile : BuiltInProfiles.CreateIRacingNative();
        string id = $"custom-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}";
        var created = template with
        {
            Id = id,
            Name = presetName,
            Description = useCurrentAsBase
                ? Loc.T($"基于「{currentDisplay}」新建的自定义预设。", $"Custom profile created from \"{currentDisplay}\".")
                : Loc.T("基于「默认」模板新建的自定义预设。", "Custom profile created from the Default template."),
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
        string curDisplay = Loc.PresetName(cur);
        string id = $"custom-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}";
        var copy = cur with
        {
            Id = id,
            Name = Loc.T($"{curDisplay} · 副本", $"{curDisplay} Copy"),
            Description = Loc.T($"基于「{curDisplay}」复制创建的自定义预设。", $"Custom profile duplicated from \"{curDisplay}\"."),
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
            MessageBox.Show(
                Loc.T("内置预设不可删除，仅支持删除用户新建或复制的自定义预设。", "Built-in profiles cannot be deleted. Only custom profiles can be removed."),
                Loc.T("提示", "Notice"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            Loc.T($"确定删除自定义预设「{cur.Name}」吗？此操作无法撤销。", $"Delete custom profile \"{cur.Name}\"? This cannot be undone."),
            Loc.T("删除预设", "Delete Profile"),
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
            Title = Loc.T("新建预设", "New Profile"),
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
            Text = Loc.T("新建预设", "New Profile"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 14)
        });

        stack.Children.Add(new TextBlock
        {
            Text = Loc.T("预设名称", "Profile Name"),
            FontSize = 12,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(0, 0, 0, 6)
        });

        var nameBox = new TextBox { Text = defaultName, Margin = new Thickness(0, 0, 0, 14) };
        stack.Children.Add(nameBox);

        stack.Children.Add(new TextBlock
        {
            Text = Loc.T("初始模板", "Base Template"),
            FontSize = 12,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(0, 0, 0, 6)
        });

        var templateCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 18) };
        templateCombo.Items.Add(Loc.T("从「默认」模板新建", "Start from Default template"));
        templateCombo.Items.Add(Loc.T($"基于当前「{currentProfileName}」新建", $"Copy from current \"{currentProfileName}\""));
        templateCombo.SelectedIndex = 0;
        stack.Children.Add(templateCombo);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button
        {
            Content = Loc.T("取消", "Cancel"),
            Style = (Style)FindResource("SubtleButton"),
            IsCancel = true,
            Padding = new Thickness(16, 7, 16, 7),
            Margin = new Thickness(0, 0, 10, 0)
        };
        var okBtn = new Button
        {
            Content = Loc.T("创建", "Create"),
            Style = (Style)FindResource("AccentButton"),
            IsDefault = true,
            Padding = new Thickness(18, 7, 18, 7)
        };

        okBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text))
            {
                MessageBox.Show(dlg, Loc.T("请输入有效的预设名称。", "Please enter a valid profile name."), Loc.T("提示", "Notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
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
        var dlg = new OpenFileDialog
        {
            Filter = Loc.T("JSON 配置文件 (*.json)|*.json", "JSON Profile (*.json)|*.json"),
            Title = Loc.T("导入 iRacing 手柄工具箱 预设", "Import iRacing Gamepad Toolbox Profile")
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var imported = ProfileStore.ImportProfileJson(File.ReadAllText(dlg.FileName));
            if (imported is null)
            {
                MessageBox.Show(
                    Loc.T("JSON 文件格式无效。", "Invalid JSON profile format."),
                    Loc.T("导入失败", "Import Failed"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }
            _engine.ApplyProfileHot(imported, persist: true);
            ReloadAll();
            ProfileSelectionChanged?.Invoke(imported);
            _engine.Log.Info("Profile", $"成功导入预设: {imported.Name}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Loc.T($"导入失败: {ex.Message}", $"Import failed: {ex.Message}"),
                Loc.T("导入失败", "Import Failed"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        var cur = _engine.CurrentProfile;
        var dlg = new SaveFileDialog
        {
            Filter = Loc.T("JSON 配置文件 (*.json)|*.json", "JSON Profile (*.json)|*.json"),
            FileName = $"{cur.Id}.json",
            Title = Loc.T("导出当前预设 JSON", "Export Current Profile JSON")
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
            MessageBox.Show(
                Loc.T("当前选中的是用户自定义预设，内置预设才支持恢复出厂参数。", "Only built-in profiles can be reset to factory defaults."),
                Loc.T("提示", "Notice"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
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
            Filter = Loc.T("日志文件 (*.log;*.txt)|*.log;*.txt", "Log Files (*.log;*.txt)|*.log;*.txt"),
            FileName = $"IRacingGamepadToolbox_{DateTime.Now:yyyyMMdd_HHmmss}.log",
            Title = Loc.T("导出诊断日志", "Export Diagnostics Log")
        };
        if (dlg.ShowDialog() != true) return;
        _engine.Log.ExportToFile(dlg.FileName);
        _engine.Log.Info("Diagnostics", $"诊断日志已导出到: {dlg.FileName}");
    }
}
