using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using IRacingGamepadToolbox.App.Services;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Core.Profiles;
using IRacingGamepadToolbox.Runtime;

namespace IRacingGamepadToolbox.App;

public partial class MainWindow : Window, IDisposable
{
    private readonly ToolboxRuntimeEngine _engine;
    private readonly DispatcherTimer _uiTimer;
    private TrayIconHost? _trayHost;
    private IntPtr _currentNativeIcon = IntPtr.Zero;
    private bool _reallyExiting;

    public MainWindow()
    {
        InitializeComponent();

        string configPath = Path.Combine(AppContext.BaseDirectory, "iracing-gamepad-toolbox-config.json");
        var store = new ProfileStore(configPath);
        store.LoadOrCreate();

        _engine = new ToolboxRuntimeEngine(store);
        App.EmergencyReleaseRequested += () => _engine.SafeReleaseHardware();
        App.ShowMainWindowRequested += RestoreFromTray;

        // Load bundled static iRacing app.ico directly (zero runtime scraping!)
        var resolvedIcon = RefreshApplicationIcon();

        // Wire all 5 views
        DashboardPage.Attach(_engine);
        StickStudioPage.Attach(_engine);
        TriggerHapticsPage.Attach(_engine);
        BodyRumblePage.Attach(_engine);
        ProfilesPage.Attach(_engine, resolvedIcon.SourceDescription);

        SidebarPresetName.Text = _engine.CurrentProfile.Name;

        ProfilesPage.ProfileSelectionChanged += OnProfileChanged;
        ProfilesPage.IconSettingsUpdated += () =>
        {
            var icon = RefreshApplicationIcon();
            ProfilesPage.SetIconStatus(icon.SourceDescription);
        };

        _engine.ActiveProfileAutoSwitched += profile =>
            Dispatcher.BeginInvoke(() => OnProfileChanged(profile));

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

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var trayMenu = new ContextMenu();
        var showItem = new MenuItem { Header = "显示 iRacing 手柄工具箱 主界面" };
        showItem.Click += (_, _) => RestoreFromTray();
        var releaseItem = new MenuItem { Header = "紧急释放扳机与马达" };
        releaseItem.Click += (_, _) => _engine.SafeReleaseHardware();
        var exitItem = new MenuItem { Header = "彻底退出 iRacing 手柄工具箱" };
        exitItem.Click += (_, _) => ExitApplication();

        trayMenu.Items.Add(showItem);
        trayMenu.Items.Add(releaseItem);
        trayMenu.Items.Add(new Separator());
        trayMenu.Items.Add(exitItem);

        _trayHost = new TrayIconHost(this, _currentNativeIcon, trayMenu);
        _trayHost.RestoreRequested += RestoreFromTray;
        _trayHost.Initialize("iRacing 手柄工具箱 v0.1");
    }

    private ResolvedAppIcon RefreshApplicationIcon()
    {
        var prevHIcon = _currentNativeIcon;
        var resolved = AppIconService.Resolve(_engine.CurrentSettings.CustomIconPath);
        _currentNativeIcon = resolved.NativeHIcon;

        if (resolved.WindowIcon is not null)
        {
            Icon = resolved.WindowIcon;
            SidebarAppIcon.Source = resolved.WindowIcon;
        }

        _trayHost?.UpdateIcon(_currentNativeIcon, "iRacing 手柄工具箱 v0.1");

        if (prevHIcon != IntPtr.Zero && prevHIcon != _currentNativeIcon)
            AppIconService.ReleaseNativeIcon(prevHIcon);

        _engine.Log.Info("Icon", resolved.SourceDescription);
        return resolved;
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        RuntimeSnapshot snap = _engine.LatestSnapshot;

        // Update Sidebar DS5 vs Xbox Live Controller Icons
        bool isDs5 = snap.BackendConnected && snap.BackendCapabilities.Family == ControllerFamily.DualSense;
        bool isXbox = snap.BackendConnected && snap.BackendCapabilities.Family is ControllerFamily.XboxOne or ControllerFamily.GenericXInput;

        var activeCyan = (Brush)FindResource("AccentCyanBrush");
        var activeGreen = (Brush)FindResource("AccentGreenBrush");
        var muted = (Brush)FindResource("TextMutedBrush");

        SidebarDs5Icon.Fill = isDs5 ? activeCyan : muted;
        SidebarDs5Label.Foreground = isDs5 ? activeCyan : muted;
        SidebarXboxIcon.Fill = isXbox ? activeGreen : muted;
        SidebarXboxLabel.Foreground = isXbox ? activeGreen : muted;

        HeaderStatusTicker.Text = snap.BackendConnected
            ? $"{snap.ActiveBackendName}  ·  {(snap.RemapperActive ? "虚拟手柄重映射 ON" : "仅力反馈模式")}"
            : "等待连接 DS5 / Xbox One 手柄";

        // Only update the currently visible page for zero wasted UI work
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
        SidebarPresetName.Text = profile.Name;
        StickStudioPage.LoadFromProfile(profile);
        TriggerHapticsPage.LoadFromProfile(profile);
        BodyRumblePage.LoadFromProfile(profile);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;

        DashboardPage.Visibility = sender == NavDashboard ? Visibility.Visible : Visibility.Collapsed;
        StickStudioPage.Visibility = sender == NavStickStudio ? Visibility.Visible : Visibility.Collapsed;
        TriggerHapticsPage.Visibility = sender == NavTriggerHaptics ? Visibility.Visible : Visibility.Collapsed;
        BodyRumblePage.Visibility = sender == NavBodyRumble ? Visibility.Visible : Visibility.Collapsed;
        ProfilesPage.Visibility = sender == NavProfiles ? Visibility.Visible : Visibility.Collapsed;

        PageHeaderTitle.Text = sender == NavDashboard ? "总览与设备通道"
            : sender == NavStickStudio ? "摇杆与扳机输入调校"
            : sender == NavTriggerHaptics ? "扳机振动与阻尼调节"
            : sender == NavBodyRumble ? "手柄机身震动调节"
            : "配置预设与系统设置";
    }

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
