using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using IRacingGamepadToolbox.App.Services;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Core.Profiles;
using IRacingGamepadToolbox.Runtime;

namespace IRacingGamepadToolbox.App;

public partial class MainWindow : Window, IDisposable
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly ToolboxRuntimeEngine _engine;
    private readonly DispatcherTimer _uiTimer;
    private TrayIconHost? _trayHost;
    private MenuItem? _trayShowItem;
    private MenuItem? _trayReleaseItem;
    private MenuItem? _trayExitItem;
    private IntPtr _currentNativeIcon = IntPtr.Zero;
    private bool _reallyExiting;

    public MainWindow()
    {
        InitializeComponent();

        string configPath = Path.Combine(AppContext.BaseDirectory, "iracing-gamepad-toolbox-config.json");
        var store = new ProfileStore(configPath);
        store.LoadOrCreate();

        Loc.SetLanguage(store.Settings.Language, notify: false);

        _engine = new ToolboxRuntimeEngine(store);
        App.EmergencyReleaseRequested += () => _engine.EmergencyShutdownCleanup();
        App.ShowMainWindowRequested += RestoreFromTray;

        // Load bundled monochrome white-on-black iRacing icon directly
        RefreshApplicationIcon();

        // Wire all 5 views
        DashboardPage.Attach(_engine);
        StickStudioPage.Attach(_engine);
        TriggerHapticsPage.Attach(_engine);
        BodyRumblePage.Attach(_engine);
        ProfilesPage.Attach(_engine);

        ApplyLanguage();

        ProfilesPage.ProfileSelectionChanged += OnProfileChanged;

        _engine.ActiveProfileAutoSwitched += profile =>
            Dispatcher.BeginInvoke(() =>
            {
                OnProfileChanged(profile);
                ProfilesPage.ReloadAll();
            });
        _engine.ActiveParameterFamilyChanged += family =>
            Dispatcher.BeginInvoke(() => TriggerHapticsPage.SetActiveParameterFamily(family));
        _engine.SettingsUpdated += settings =>
            Dispatcher.BeginInvoke(() =>
            {
                BodyRumblePage.SyncSettings(settings);
                ProfilesPage.ReloadAll();
            });

        SourceInitialized += MainWindow_SourceInitialized;
        StateChanged += MainWindow_StateChanged;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;

        // 60 Hz UI refresh reading lock-free RuntimeSnapshot
        _uiTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _uiTimer.Tick += UiTimer_Tick;

        _engine.Start();
        _uiTimer.Start();
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        ApplyDarkWindowFrame();
    }

    private void ApplyDarkWindowFrame()
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero)
                return;

            int darkMode = 1;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));

            int roundCorners = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref roundCorners, sizeof(int));

            // COLORREF is 0x00BBGGRR: pure black caption, subtle charcoal border
            int blackCaption = 0x00000000;
            _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref blackCaption, sizeof(int));

            int darkBorder = 0x00262626;
            _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref darkBorder, sizeof(int));
        }
        catch
        {
            // Gracefully ignore on older Windows 10 builds lacking newer DWM attributes
        }
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        bool maximized = WindowState == WindowState.Maximized;
        RootChromeBorder.Padding = maximized ? new Thickness(7) : new Thickness(0);
        RootChromeBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        MaximizeBtn.Content = maximized ? "\uE923" : "\uE922";
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var trayMenu = new ContextMenu();
        _trayShowItem = new MenuItem { Header = Loc.T("显示 iRacing 手柄工具箱 主界面", "Show iRacing Gamepad Toolbox") };
        _trayShowItem.Click += (_, _) => RestoreFromTray();
        _trayReleaseItem = new MenuItem { Header = Loc.T("紧急释放扳机与马达", "Release Triggers & Motors") };
        _trayReleaseItem.Click += (_, _) => _engine.SafeReleaseHardware();
        _trayExitItem = new MenuItem { Header = Loc.T("彻底退出 iRacing 手柄工具箱", "Exit iRacing Gamepad Toolbox") };
        _trayExitItem.Click += (_, _) => ExitApplication();

        trayMenu.Items.Add(_trayShowItem);
        trayMenu.Items.Add(_trayReleaseItem);
        trayMenu.Items.Add(new Separator());
        trayMenu.Items.Add(_trayExitItem);

        _trayHost = new TrayIconHost(this, _currentNativeIcon, trayMenu);
        _trayHost.RestoreRequested += RestoreFromTray;
        _trayHost.Initialize(Loc.T("iRacing 手柄工具箱", "iRacing Gamepad Toolbox"));
    }

    private void RefreshApplicationIcon()
    {
        var prevHIcon = _currentNativeIcon;
        var resolved = AppIconService.Resolve();
        _currentNativeIcon = resolved.NativeHIcon;

        if (resolved.WindowIcon is not null)
        {
            Icon = resolved.WindowIcon;
            TitleBarAppIcon.Source = resolved.WindowIcon;
        }

        _trayHost?.UpdateIcon(_currentNativeIcon, "iRacing 手柄工具箱");

        if (prevHIcon != IntPtr.Zero && prevHIcon != _currentNativeIcon)
            AppIconService.ReleaseNativeIcon(prevHIcon);

        _engine.Log.Info("Icon", resolved.SourceDescription);
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        RuntimeSnapshot snap = _engine.LatestSnapshot;

        bool isDs5 = snap.BackendConnected && snap.BackendCapabilities.Family == ControllerFamily.DualSense;
        bool isXbox = snap.BackendConnected && snap.BackendCapabilities.Family is ControllerFamily.XboxOne or ControllerFamily.GenericXInput;

        var activeCyan = (Brush)FindResource("AccentCyanBrush");
        var activeGreen = (Brush)FindResource("AccentGreenBrush");
        var muted = (Brush)FindResource("TextMutedBrush");

        SidebarDs5Icon.Fill = isDs5 ? activeCyan : muted;
        SidebarDs5Label.Foreground = isDs5 ? activeCyan : muted;
        SidebarXboxIcon.Fill = isXbox ? activeGreen : muted;
        SidebarXboxLabel.Foreground = isXbox ? activeGreen : muted;

        if (snap.BackendConnected)
        {
            string backendLabel = Loc.FormatBackendName(snap.ActiveBackendName, snap.BackendCapabilities, snap.BackendConnected);
            string modeTag = snap.ActiveParameterFamily == ControllerFamily.XboxOne
                ? Loc.T("XBOX 参数", "XBOX Mode")
                : Loc.T("DS5 参数", "DS5 Mode");
            string remapTag = snap.RemapperActive
                ? Loc.T("重映射已启用", "Remapper On")
                : Loc.T("仅力反馈", "FFB Only");
            TitleStatusDot.Fill = isXbox ? activeGreen : activeCyan;
            HeaderStatusTicker.Text = $"{backendLabel}  ·  {modeTag}  ·  {remapTag}";
        }
        else
        {
            TitleStatusDot.Fill = muted;
            HeaderStatusTicker.Text = Loc.T("等待连接 DS5 或 XBOX 手柄", "Waiting for DS5 or Xbox controller");
        }

        if (DashboardPage.Visibility == Visibility.Visible)
            DashboardPage.UpdateSnapshot(snap);
        else if (StickStudioPage.Visibility == Visibility.Visible)
            StickStudioPage.UpdateSnapshot(snap);
        else if (TriggerHapticsPage.Visibility == Visibility.Visible)
            TriggerHapticsPage.UpdateSnapshot(snap);
        else if (BodyRumblePage.Visibility == Visibility.Visible)
            BodyRumblePage.UpdateSnapshot(snap);
        else if (ProfilesPage.Visibility == Visibility.Visible)
            ProfilesPage.RefreshLog();
    }

    private void OnProfileChanged(AppProfile profile)
    {
        SidebarPresetName.Text = Loc.PresetName(profile);
        StickStudioPage.LoadFromProfile(profile);
        TriggerHapticsPage.LoadFromProfile(profile);
        BodyRumblePage.LoadFromProfile(profile);
    }

    private void LangZhBtn_Click(object sender, RoutedEventArgs e) => SwitchLanguage(Loc.ZhCn);
    private void LangEnBtn_Click(object sender, RoutedEventArgs e) => SwitchLanguage(Loc.EnUs);

    private void SwitchLanguage(string langCode)
    {
        Loc.SetLanguage(langCode, notify: true);
        _engine.UpdateSettingsHot(_engine.CurrentSettings with { Language = Loc.CurrentCode }, reconnectBackend: false);
        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        bool en = Loc.IsEnglish;
        string appTitle = Loc.T("iRacing 手柄工具箱", "iRacing Gamepad Toolbox");
        Title = appTitle;
        TitleBarBrandText.Text = appTitle;
        MinimizeBtn.ToolTip = Loc.T("最小化", "Minimize");
        MaximizeBtn.ToolTip = Loc.T("最大化 / 还原", "Maximize / Restore");
        CloseBtn.ToolTip = Loc.T("关闭", "Close");

        NavDashboardText.Text = Loc.T("设备总览", "Dashboard");
        NavStickStudioText.Text = Loc.T("摇杆调校", "Stick Tuning");
        NavTriggerHapticsText.Text = Loc.T("扳机调节", "Trigger Haptics");
        NavBodyRumbleText.Text = Loc.T("机身震动", "Body Rumble");
        NavProfilesText.Text = Loc.T("预设设置", "Profiles & Settings");

        SidebarPresetTitle.Text = Loc.T("当前预设", "Active Profile");
        SidebarPresetName.Text = Loc.PresetName(_engine.CurrentProfile);
        EmergencyReleaseBtn.Content = Loc.T("⏹ 释放马达", "⏹ Release Motors");

        // Highlight active language pill in bottom-left switcher
        var activeBg = new SolidColorBrush(Color.FromRgb(13, 38, 46));
        var activeBorder = new SolidColorBrush(Color.FromRgb(28, 90, 107));
        var activeFg = (Brush)FindResource("AccentCyanBrush");
        var idleBg = new SolidColorBrush(Color.FromRgb(16, 16, 20));
        var idleBorder = new SolidColorBrush(Color.FromRgb(34, 34, 43));
        var idleFg = (Brush)FindResource("TextSecondaryBrush");

        LangZhBtn.Background = !en ? activeBg : idleBg;
        LangZhBtn.BorderBrush = !en ? activeBorder : idleBorder;
        LangZhBtn.Foreground = !en ? activeFg : idleFg;
        LangEnBtn.Background = en ? activeBg : idleBg;
        LangEnBtn.BorderBrush = en ? activeBorder : idleBorder;
        LangEnBtn.Foreground = en ? activeFg : idleFg;

        UpdateCurrentPageHeader();

        if (_trayShowItem is not null)
            _trayShowItem.Header = Loc.T("显示 iRacing 手柄工具箱 主界面", "Show iRacing Gamepad Toolbox");
        if (_trayReleaseItem is not null)
            _trayReleaseItem.Header = Loc.T("紧急释放扳机与马达", "Release Triggers & Motors");
        if (_trayExitItem is not null)
            _trayExitItem.Header = Loc.T("彻底退出 iRacing 手柄工具箱", "Exit iRacing Gamepad Toolbox");
        _trayHost?.UpdateIcon(_currentNativeIcon, appTitle);

        DashboardPage.ApplyLanguage();
        StickStudioPage.ApplyLanguage();
        TriggerHapticsPage.ApplyLanguage();
        BodyRumblePage.ApplyLanguage();
        ProfilesPage.ApplyLanguage();
    }

    private void UpdateCurrentPageHeader()
    {
        PageHeaderTitle.Text = NavDashboard.IsChecked == true ? Loc.T("设备总览", "Dashboard")
            : NavStickStudio.IsChecked == true ? Loc.T("摇杆调校", "Stick Tuning")
            : NavTriggerHaptics.IsChecked == true ? Loc.T("扳机调节", "Trigger Haptics")
            : NavBodyRumble.IsChecked == true ? Loc.T("机身震动", "Body Rumble")
            : Loc.T("预设设置", "Profiles & Settings");
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;

        DashboardPage.Visibility = sender == NavDashboard ? Visibility.Visible : Visibility.Collapsed;
        StickStudioPage.Visibility = sender == NavStickStudio ? Visibility.Visible : Visibility.Collapsed;
        TriggerHapticsPage.Visibility = sender == NavTriggerHaptics ? Visibility.Visible : Visibility.Collapsed;
        BodyRumblePage.Visibility = sender == NavBodyRumble ? Visibility.Visible : Visibility.Collapsed;
        ProfilesPage.Visibility = sender == NavProfiles ? Visibility.Visible : Visibility.Collapsed;

        UpdateCurrentPageHeader();
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeWindow_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    private void EmergencyRelease_Click(object sender, RoutedEventArgs e)
    {
        _engine.OfflineScenario = Telemetry.TrackSimScenario.Idle;
        _engine.SafeReleaseHardware();
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void ExitApplication()
    {
        _reallyExiting = true;
        Close();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_reallyExiting && _engine.CurrentSettings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        Dispose();
    }

    public void Dispose()
    {
        _uiTimer.Stop();
        _trayHost?.Dispose();
        _trayHost = null;
        _engine.Dispose();
        if (_currentNativeIcon != IntPtr.Zero)
        {
            AppIconService.ReleaseNativeIcon(_currentNativeIcon);
            _currentNativeIcon = IntPtr.Zero;
        }
        GC.SuppressFinalize(this);
    }
}
