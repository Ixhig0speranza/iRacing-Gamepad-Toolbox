using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace IRacingGamepadToolbox.App;

[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "WPF Application disposes single-instance handles deterministically in OnExit.")]
public partial class App : Application
{
    private const string MutexName = @"Local\IRacingGamepadToolbox_SingleInstance_Mutex";
    private const string WakeEventName = @"Local\IRacingGamepadToolbox_ShowWindow_Event";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _wakeEvent;
    private Thread? _wakeListenerThread;
    private volatile bool _shuttingDown;

    public static event Action? EmergencyReleaseRequested;
    public static event Action? ShowMainWindowRequested;

    protected override void OnStartup(StartupEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        // Single-instance check: if already running (even hidden in tray), wake & bring existing window to front!
        _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                using var evt = EventWaitHandle.OpenExisting(WakeEventName);
                evt.Set();
            }
            catch
            {
            }

            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        _wakeListenerThread = new Thread(ListenForWakeSignal)
        {
            Name = "Toolbox-SingleInstanceWake",
            IsBackground = true
        };
        _wakeListenerThread.Start();

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shuttingDown = true;
        try { _wakeEvent?.Set(); } catch { }
        _wakeEvent?.Dispose();
        _wakeEvent = null;
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        base.OnExit(e);
    }

    private void ListenForWakeSignal()
    {
        while (!_shuttingDown && _wakeEvent is not null)
        {
            try
            {
                if (_wakeEvent.WaitOne() && !_shuttingDown)
                {
                    Dispatcher.BeginInvoke(() => ShowMainWindowRequested?.Invoke());
                }
            }
            catch
            {
                break;
            }
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        SafeTriggerReleaseAndLog("DispatcherUnhandledException", e.Exception);
        MessageBox.Show(
            $"iRacing 手柄工具箱 遇到异常（已安全释放手柄马达与扳机，详情已写入 IRacingGamepadToolbox_crash.log）：\n\n{e.Exception.Message}",
            "iRacing 手柄工具箱 安全保护",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            SafeTriggerReleaseAndLog("DomainUnhandledException", ex);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        SafeTriggerReleaseAndLog("UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    private static void SafeTriggerReleaseAndLog(string source, Exception ex)
    {
        try { EmergencyReleaseRequested?.Invoke(); } catch { }
        try
        {
            string logPath = Path.Combine(AppContext.BaseDirectory, "IRacingGamepadToolbox_crash.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{source}] {ex}\r\n\r\n");
        }
        catch
        {
        }
    }
}
