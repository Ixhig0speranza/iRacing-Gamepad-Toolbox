using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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
    public event Action? IconSettingsUpdated;

    public ProfilesSettingsView()
    {
        InitializeComponent();
    }

    public void Attach(ToolboxRuntimeEngine engine, string iconDescription)
    {
        _engine = engine;
        IconStatusText.Text = iconDescription;
        ReloadAll();
    }

    public void SetIconStatus(string description) => IconStatusText.Text = description;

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
        DsxHostBox.Text = s.DsxHost;
        DsxPortBox.Text = s.DsxPort.ToString(CultureInfo.InvariantCulture);
        DsxIndexBox.Text = s.DsxControllerIndex.ToString(CultureInfo.InvariantCulture);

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
            : "自动匹配车型关键字: 无（需手动选中或作为母版）";
    }

    private void ProfileListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _engine is null || ProfileListBox.SelectedIndex < 0)
            return;

        // Preserve user's explicit virtual remapper toggle when switching presets
        // so switching presets NEVER silently mounts/unmounts a virtual Xbox 360 controller!
        bool keepRemapperState = _engine.CurrentProfile.Input.EnableVirtualRemapper;
        var chosen = _engine.Store.Profiles[ProfileListBox.SelectedIndex];
        if (chosen.Input.EnableVirtualRemapper != keepRemapperState)
            chosen = chosen with { Input = chosen.Input with { EnableVirtualRemapper = keepRemapperState } };

        _engine.ApplyProfileHot(chosen, persist: true);
        UpdateSelectedProfileInfo(chosen);
        ProfileSelectionChanged?.Invoke(chosen);
    }

    private void DuplicateProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        var cur = _engine.CurrentProfile;
        string id = $"custom-{DateTime.Now:yyyyMMdd-HHmmss}";
        var copy = cur with
        {
            Id = id,
            Name = $"{cur.Name} (自定义副本)",
            Description = $"基于「{cur.Name}」复制创建的个人自定义预设。",
            CarMatchKeywords = []
        };
        _engine.ApplyProfileHot(copy, persist: true);
        ReloadAll();
        ProfileSelectionChanged?.Invoke(copy);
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

    private void BrowseIcon_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        var dlg = new OpenFileDialog
        {
            Filter = "Windows 图标文件 (*.ico)|*.ico",
            Title = "选择自定义 .ico 图标文件"
        };
        if (dlg.ShowDialog() != true) return;

        _engine.UpdateSettingsHot(_engine.CurrentSettings with { CustomIconPath = dlg.FileName });
        IconSettingsUpdated?.Invoke();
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

    private void ApplyDsx_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        int port = int.TryParse(DsxPortBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) ? p : 6969;
        int idx = int.TryParse(DsxIndexBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) ? i : 0;
        _engine.UpdateSettingsHot(_engine.CurrentSettings with
        {
            DsxHost = string.IsNullOrWhiteSpace(DsxHostBox.Text) ? "127.0.0.1" : DsxHostBox.Text.Trim(),
            DsxPort = Math.Clamp(port, 1, 65535),
            DsxControllerIndex = Math.Clamp(idx, 0, 3)
        }, reconnectBackend: true);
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
