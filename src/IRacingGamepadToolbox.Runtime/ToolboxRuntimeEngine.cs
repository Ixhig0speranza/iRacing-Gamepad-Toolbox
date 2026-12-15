using System.Diagnostics;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Dynamics;
using IRacingGamepadToolbox.Core.Effects;
using IRacingGamepadToolbox.Core.Input;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Core.Profiles;
using IRacingGamepadToolbox.Hardware;
using IRacingGamepadToolbox.Hardware.Native;
using IRacingGamepadToolbox.Hardware.Remapping;
using IRacingGamepadToolbox.Telemetry;

namespace IRacingGamepadToolbox.Runtime;

public enum HardwareQuickTestKind
{
    None = 0,
    LeftGrip = 1,
    RightGrip = 2,
    LeftTriggerDamping = 3,
    LeftTriggerVibration = 4,
    RightTriggerDamping = 5,
    RightTriggerVibration = 6
}

/// <summary>
/// Core 3-thread isolated real-time runtime:
///   Thread 1: >=250 Hz Physical Input -> PCHIP/Deadzone/SpeedSensitivity -> ViGEmBus X360
///   Thread 2: 100 Hz Telemetry (iRacing SHM / Offline Sim) -> Dynamics -> 20-Node EffectGraph -> IHapticBackend
///   Thread 3 (Caller/WPF): Lock-free Volatile.Read of immutable RuntimeSnapshot at 30-60 Hz.
/// </summary>
public sealed class ToolboxRuntimeEngine : IDisposable
{
    private readonly ProfileStore _profileStore;
    private readonly DiagnosticLog _log;
    private readonly IRacingSharedMemorySource _iracingSource = new();
    private readonly OfflineTrackSimulator _offlineSim = new();
    private readonly VehicleDynamicsEstimator _dynamics = new();
    private readonly EffectGraphEngine _effectGraph = new();
    private readonly AxisRemapperPipeline _remapper = new();

    private readonly object _backendLock = new();
    private readonly object _cloakLock = new();
    private IHapticBackend? _backend;
    private HidHideAutoCloakState? _autoCloakState;
    private volatile bool _reconnectRequested = true;
    private int _backendConnectInFlight;

    private volatile AppSettings _settings;
    private volatile AppProfile _activeProfile;
    private volatile RuntimeSnapshot _snapshot = RuntimeSnapshot.Empty;
    private int _activeParameterFamily = (int)ControllerFamily.DualSense;

    // Cross-thread lock-free telemetry/input telemetry exchange
    private float _latestSpeedKph;
    private RawGamepadState _latestRawInput;
    private RemappedGamepadState _latestRemappedInput = RemappedGamepadState.Neutral;
    private volatile bool _remapperActive;
    private volatile int _virtualXInputSlot = -1;
    private volatile string _activeInputReaderName = "未绑定";
    private volatile string _remapperStatusMessage = "未启用（仅力反馈模式）";
    private volatile bool _vigemInstalled;
    private volatile bool _hidHideDetected;
    private volatile bool _hidHideWhitelisted;
    private volatile bool _hidHidePhysicalCloaked;
    private volatile int _hidHideCloakedCount;
    private double _inputLoopHz;
    private double _hapticsLoopHz;

    // One-shot direct hardware quick-test & DSE Fn blind-shortcut feedback state
    private volatile int _quickTestKind;
    private long _quickTestUntilTimestamp;
    private long _shortcutPulseStartTimestamp;
    private long _shortcutPulseUntilTimestamp;
    private float _shortcutPulseAmplitude;
    private volatile bool _shortcutPulseDoubleTap;
    private GamepadButtons _prevFnDpadButtons;
    private long _lastFnShortcutTimestamp;
    private readonly object _profileMutationLock = new();

    private CancellationTokenSource? _cts;
    private Thread? _inputThread;
    private Thread? _hapticsThread;
    private bool _disposed;

    public DiagnosticLog Log => _log;
    public ProfileStore Store => _profileStore;
    public AppSettings CurrentSettings => _settings;
    public AppProfile CurrentProfile => _activeProfile;
    public ControllerFamily ActiveParameterFamily => (ControllerFamily)Volatile.Read(ref _activeParameterFamily);
    public RuntimeSnapshot LatestSnapshot => _snapshot;

    public TrackSimScenario OfflineScenario
    {
        get => _offlineSim.Scenario;
        set
        {
            _offlineSim.Scenario = value;
            _dynamics.Reset();
            _effectGraph.Reset();
            _log.Info("Simulator", value == TrackSimScenario.Idle ? "已停止离线模拟赛道，切回实时 iRacing 监听" : $"已启动离线模拟场景: {value}");
        }
    }

    public event Action<AppProfile>? ActiveProfileAutoSwitched;
    public event Action<ControllerFamily>? ActiveParameterFamilyChanged;
    public event Action<AppSettings>? SettingsUpdated;

    public ToolboxRuntimeEngine(ProfileStore profileStore, DiagnosticLog? log = null)
    {
        _profileStore = profileStore;
        _log = log ?? new DiagnosticLog();
        _settings = profileStore.Settings;
        _activeProfile = profileStore.GetActiveProfile();
        _activeParameterFamily = (int)InferParameterFamilyFromRoute(_settings.TriggerRoute);

        if (Hardware.DualSense.DualSenseAudioHapticsEngine.RestoreOrphanedEndpointVolumeIfNeeded(out string restoredMsg))
            _log.Info("AudioGuard", restoredMsg);

        ApplyProfileHot(_activeProfile, persist: false);
        RefreshDriverDiagnostics();

        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    public void Start()
    {
        if (_cts is not null)
            return;

        _cts = new CancellationTokenSource();
        Win32Hid.BeginHighResTimer(1);

        _inputThread = new Thread(() => RunInputLoop(_cts.Token))
        {
            Name = "Toolbox-InputRemapper-250Hz",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        _hapticsThread = new Thread(() => RunHapticsLoop(_cts.Token))
        {
            Name = "Toolbox-TelemetryHaptics-60Hz",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };

        _inputThread.Start();
        _hapticsThread.Start();
        _log.Info("Runtime", "三线程实时调度引擎已启动（输入 >=250 Hz / 遥测触觉 60 Hz 同步）");
    }

    public void Stop()
    {
        var cts = Interlocked.Exchange(ref _cts, null);
        if (cts is null)
            return;

        cts.Cancel();
        _inputThread?.Join(800);
        _hapticsThread?.Join(800);
        _inputThread = null;
        _hapticsThread = null;
        cts.Dispose();

        SafeReleaseHardware();
        Win32Hid.EndHighResTimer(1);
        _log.Info("Runtime", "实时引擎已停止，所有马达与自适应扳机已安全归零释放");
    }

    public void ApplyProfileHot(AppProfile profile, bool persist = true)
    {
        lock (_profileMutationLock)
        {
            _activeProfile = profile;
            _remapper.UpdateConfig(profile.Input);
            var effectiveTriggers = profile.GetEffectiveTriggers(ActiveParameterFamily);
            _effectGraph.UpdateConfig(effectiveTriggers, profile.Body);

            if (persist)
            {
                _profileStore.UpsertProfile(profile);
                if (!string.Equals(_settings.ActiveProfileId, profile.Id, StringComparison.OrdinalIgnoreCase))
                {
                    _settings = _settings with { ActiveProfileId = profile.Id };
                    _profileStore.UpdateSettings(_settings);
                }
            }
        }
    }

    public void UpdateSettingsHot(AppSettings settings, bool reconnectBackend = false)
    {
        bool routeChanged;
        bool usbHdChanged;
        lock (_profileMutationLock)
        {
            routeChanged = settings.TriggerRoute != _settings.TriggerRoute;
            usbHdChanged = settings.EnableUsbHdHaptics != _settings.EnableUsbHdHaptics;

            _settings = settings;
            _profileStore.UpdateSettings(settings);
        }

        if (usbHdChanged && !reconnectBackend && !routeChanged)
        {
            lock (_backendLock)
            {
                if (_backend is Hardware.DualSense.DualSenseHidBackend dsHid)
                {
                    dsHid.SetEnableUsbAudioHaptics(settings.EnableUsbHdHaptics);
                    _log.Info("Backend", settings.EnableUsbHdHaptics
                        ? "已启用 DualSense USB 48kHz HD 音圈直驱（将在有线连接下自动接管音圈）"
                        : "已关闭 DualSense USB 48kHz HD 音圈直驱，无缝切回原生 HID Vib v2 震动");
                }
            }
        }

        if (routeChanged)
        {
            var routeFamily = InferParameterFamilyFromRoute(settings.TriggerRoute);
            SwitchParameterFamilyIfNeeded(routeFamily, $"通道切换至 {settings.TriggerRoute}");
        }

        if (reconnectBackend || routeChanged)
        {
            _reconnectRequested = true;
            _log.Info("Backend", $"通道配置变更为 {settings.TriggerRoute}，正在切换硬件后端...");
        }

        SettingsUpdated?.Invoke(settings);
    }

    public void RequestReconnectBackend() => _reconnectRequested = true;

    public void TriggerNodeTest(string nodeId, float durationSeconds = 0.7f, float amplitude = 0.8f)
    {
        _effectGraph.TriggerNodeTest(nodeId, durationSeconds, amplitude);
        _log.Info("SelfTest", $"触发单项效果试震: {nodeId}");
    }

    public void TriggerHardwareQuickTest(HardwareQuickTestKind kind, float durationSeconds = 1.2f)
    {
        _quickTestKind = (int)kind;
        _quickTestUntilTimestamp = Stopwatch.GetTimestamp() + (long)(durationSeconds * Stopwatch.Frequency);
        _log.Info("SelfTest", $"一键硬件自检: {kind} ({durationSeconds:F1}s)");
    }

    public void RefreshDriverDiagnostics()
    {
        _vigemInstalled = ViGEmX360Sink.IsDriverInstalled();
        var hh = HidHideManager.QueryStatus();
        _hidHideDetected = hh.IsInstalled;
        _hidHideWhitelisted = hh.SelfWhitelisted;
        _hidHidePhysicalCloaked = hh.IsInstalled && hh.IsActive && hh.SelfWhitelisted && hh.HiddenDeviceInstances.Count > 0;
        _hidHideCloakedCount = hh.HiddenDeviceInstances.Count;
    }

    public bool ForceRestoreHidHideVisibility(out string message)
    {
        lock (_cloakLock)
        {
            _autoCloakState = null;
        }
        bool ok = HidHideManager.TryForceUnhideAll(out message);
        RefreshDriverDiagnostics();
        _log.Info("HidHide", message);
        return ok;
    }

    private void EnsureHidHideAutoCloak()
    {
        lock (_cloakLock)
        {
            int prevCount = _autoCloakState?.AddedInstances.Count ?? 0;
            bool wasAlreadyCloaked = _hidHidePhysicalCloaked;
            if (HidHideManager.TryEnsureAutoCloak(ref _autoCloakState, out int count, out string msg))
            {
                _hidHideDetected = true;
                _hidHideWhitelisted = true;
                _hidHidePhysicalCloaked = count > 0;
                _hidHideCloakedCount = count;
                if (!wasAlreadyCloaked || (_autoCloakState?.AddedInstances.Count ?? 0) != prevCount)
                    _log.Info("HidHide", msg);
            }
            else
            {
                var hh = HidHideManager.QueryStatus();
                _hidHideDetected = hh.IsInstalled;
                _hidHideWhitelisted = hh.SelfWhitelisted;
                _hidHidePhysicalCloaked = hh.IsInstalled && hh.IsActive && hh.SelfWhitelisted && hh.HiddenDeviceInstances.Count > 0;
                _hidHideCloakedCount = hh.HiddenDeviceInstances.Count;
            }
        }
    }

    private void RestoreHidHideAutoCloak()
    {
        lock (_cloakLock)
        {
            if (_autoCloakState is null)
                return;

            if (HidHideManager.TryRestoreAutoCloak(ref _autoCloakState, out string msg) && !string.IsNullOrWhiteSpace(msg))
                _log.Info("HidHide", msg);

            var hh = HidHideManager.QueryStatus();
            _hidHideDetected = hh.IsInstalled;
            _hidHideWhitelisted = hh.SelfWhitelisted;
            _hidHidePhysicalCloaked = hh.IsInstalled && hh.IsActive && hh.SelfWhitelisted && hh.HiddenDeviceInstances.Count > 0;
            _hidHideCloakedCount = hh.HiddenDeviceInstances.Count;
        }
    }

    public void SafeReleaseHardware()
    {
        lock (_backendLock)
        {
            try
            {
                _backend?.ReleaseAll();
            }
            catch
            {
            }
        }
    }

    public void EmergencyShutdownCleanup()
    {
        RestoreHidHideAutoCloak();
        DisposeBackendSafely();
    }

    private void DisposeBackendSafely()
    {
        lock (_backendLock)
        {
            try
            {
                _backend?.ReleaseAll();
                _backend?.Dispose();
                _backend = null;
            }
            catch
            {
            }
        }
    }

    private void RunInputLoop(CancellationToken ct)
    {
        IPhysicalInputReader? reader = null;
        ViGEmX360Sink? vigem = null;
        bool vigemFailedThisToggle = false;
        bool prevRemapperRequested = false;
        ControllerFamily prevBackendFamily = ControllerFamily.Unknown;

        long prevTick = Stopwatch.GetTimestamp();
        long hzWindowStart = prevTick;
        int hzFrames = 0;
        long lastDeviceProbe = 0;
        long lastCloakCheck = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                long loopStart = Stopwatch.GetTimestamp();
                var profile = _activeProfile;
                int targetHz = Math.Clamp(profile.Input.TargetPollRateHz, 120, 500);
                double targetPeriodSec = 1.0 / targetHz;

                bool remapperWanted = profile.Input.EnableVirtualRemapper;
                ControllerFamily activeFamily = ActiveParameterFamily;
                bool remapperToggled = remapperWanted != prevRemapperRequested;
                bool familyChanged = activeFamily != prevBackendFamily;
                if (remapperToggled)
                {
                    prevRemapperRequested = remapperWanted;
                    vigemFailedThisToggle = false;
                    lastDeviceProbe = 0; // Immediate physical reader re-probe on toggle
                }
                if (familyChanged)
                {
                    prevBackendFamily = activeFamily;
                    lastDeviceProbe = 0; // Immediate reader switch when DS5 <-> Xbox changes!
                }

                // Manage HidHide auto-cloaking BEFORE plugging virtual X360 or opening DS5 so we always
                // whitelist ourselves first and hide all physical DS5/Xbox HID interfaces cleanly.
                if (remapperWanted)
                {
                    if (vigem is null && !vigemFailedThisToggle)
                    {
                        EnsureHidHideAutoCloak();
                        lastCloakCheck = loopStart;

                        var candidate = new ViGEmX360Sink();
                        if (candidate.TryStart())
                        {
                            vigem = candidate;
                            _virtualXInputSlot = vigem.VirtualXInputSlot;
                            _remapperStatusMessage = vigem.StatusMessage;
                            _log.Info("Remapper", vigem.StatusMessage);

                            // Re-verify cloak list now that virtual X360 (PID 028E, excluded) is online
                            EnsureHidHideAutoCloak();
                            lastCloakCheck = loopStart;
                            lastDeviceProbe = 0;

                            // If XInput fallback backend was active before virtual X360 mounted, force immediate
                            // physical slot re-verification so virtual slot is never targeted for grip rumble.
                            lock (_backendLock)
                            {
                                if (_backend is XInputFallbackBackend)
                                    _reconnectRequested = true;
                            }
                        }
                        else
                        {
                            _virtualXInputSlot = -1;
                            _remapperStatusMessage = candidate.StatusMessage;
                            _log.Warn("Remapper", candidate.StatusMessage);
                            candidate.Dispose();
                            RestoreHidHideAutoCloak();
                            vigemFailedThisToggle = true;
                        }
                    }
                    else if (vigem is not null && !vigem.IsActive)
                    {
                        _virtualXInputSlot = -1;
                        _remapperStatusMessage = vigem.StatusMessage;
                        _log.Warn("Remapper", vigem.StatusMessage);
                        vigem.Dispose();
                        vigem = null;
                        RestoreHidHideAutoCloak();
                        vigemFailedThisToggle = true;
                    }
                    else if (vigem is { IsActive: true } &&
                             ((loopStart - lastCloakCheck) / (double)Stopwatch.Frequency) >= 3.5)
                    {
                        EnsureHidHideAutoCloak();
                        lastCloakCheck = loopStart;
                    }
                }
                else
                {
                    if (vigem is not null)
                    {
                        vigem.Dispose();
                        vigem = null;
                        _log.Info("Remapper", "已切换至仅力反馈模式，虚拟 Xbox 360 已安全卸载");
                    }
                    RestoreHidHideAutoCloak();
                    _virtualXInputSlot = -1;
                    _remapperStatusMessage = "未启用（仅力反馈模式）";
                }

                // Ensure physical reader matches the active controller family (DS5 -> DualSenseInputReader even if
                // an idle 2.4G Xbox dongle sits on XInput #0!) and NEVER collides with our own ViGEm virtual slot!
                int excludedSlot = vigem is { IsActive: true } ? vigem.VirtualXInputSlot : -1;
                double probeCooldownSec = remapperWanted ? 1.5 : 2.5;
                bool readerCollidesWithVirtual = reader is XInputPhysicalReader xpr
                    && excludedSlot >= 0
                    && xpr.ConnectedSlot == excludedSlot;
                bool dsxWirelessRoute = _settings.TriggerRoute == PreferredTriggerRoute.DsxUdp;
                bool readerFamilyMismatch = !dsxWirelessRoute &&
                    ((activeFamily == ControllerFamily.DualSense && reader is XInputPhysicalReader)
                     || (activeFamily is ControllerFamily.XboxOne or ControllerFamily.GenericXInput && reader is Hardware.DualSense.DualSenseInputReader));

                if (readerCollidesWithVirtual ||
                    ((reader is null || !reader.IsConnected || readerFamilyMismatch) &&
                     (lastDeviceProbe == 0 || ((loopStart - lastDeviceProbe) / (double)Stopwatch.Frequency) >= probeCooldownSec)))
                {
                    // Keep shared raw HID enabled even in DS5 Wireless (DSX) mode so DSX Native (Emulation Off)
                    // works seamlessly with our Toolbox Virtual Remapping without duplicate Xbox 360 controllers!
                    var nextReader = BackendRouter.OpenBestPhysicalReader(
                        allowRawHid: true,
                        excludedXInputSlot: excludedSlot,
                        preferredFamily: activeFamily);

                    if (nextReader is not null)
                    {
                        if (reader is null || reader.ReaderId != nextReader.ReaderId || !reader.IsConnected || readerCollidesWithVirtual)
                        {
                            reader?.Dispose();
                            reader = nextReader;
                            _activeInputReaderName = reader.DeviceName;
                            _log.Info("Remapper", $"物理输入源已绑定: {reader.DeviceName}");
                        }
                        else
                        {
                            nextReader.Dispose();
                        }
                    }
                    else if (readerCollidesWithVirtual || (reader is not null && !reader.IsConnected))
                    {
                        reader?.Dispose();
                        reader = null;
                        _activeInputReaderName = "未绑定";
                    }
                    lastDeviceProbe = loopStart;
                }

                double dt = (loopStart - prevTick) / (double)Stopwatch.Frequency;
                prevTick = loopStart;

                if (reader is not null && reader.TryPoll(out var raw))
                {
                    bool suppressDpadForFnChord = ProcessDseFnBlindShortcuts(in raw, loopStart);

                    float speedKph = Volatile.Read(ref _latestSpeedKph);
                    var remapped = _remapper.Process(in raw, speedKph, dt);
                    if (suppressDpadForFnChord)
                    {
                        const GamepadButtons dpadMask = GamepadButtons.DPadUp | GamepadButtons.DPadDown | GamepadButtons.DPadLeft | GamepadButtons.DPadRight;
                        remapped = remapped with { Buttons = remapped.Buttons & ~dpadMask };
                    }

                    _latestRawInput = raw;
                    _latestRemappedInput = remapped;

                    if (vigem is { IsActive: true })
                        vigem.SubmitState(in remapped);
                }

                _remapperActive = vigem is { IsActive: true };

                hzFrames++;
                double hzWindowSec = (loopStart - hzWindowStart) / (double)Stopwatch.Frequency;
                if (hzWindowSec >= 1.0)
                {
                    Volatile.Write(ref _inputLoopHz, hzFrames / hzWindowSec);
                    hzFrames = 0;
                    hzWindowStart = loopStart;
                }

                PreciseWait(loopStart, targetPeriodSec, ct);
            }
        }
        finally
        {
            RestoreHidHideAutoCloak();
            vigem?.Dispose();
            reader?.Dispose();
            _remapperActive = false;
        }
    }

    private void RunHapticsLoop(CancellationToken ct)
    {
        const double targetPeriodSec = 1.0 / 60.0; // 60 Hz 1:1 lock with iRacing shared-memory telemetry ticks (zero road micro-chatter)
        long prevTick = Stopwatch.GetTimestamp();
        long hzWindowStart = prevTick;
        int hzFrames = 0;
        long lastBackendProbe = 0;
        long lastAutoTransportCheck = 0;
        string lastMatchedCarPath = string.Empty;
        bool wasPreviouslyActive = false;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                long loopStart = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((loopStart - prevTick) / (double)Stopwatch.Frequency, 0.004, 0.05);
                prevTick = loopStart;

                EnsureBackendConnected(loopStart, ref lastBackendProbe);

                // Auto-route hot-switch watcher (every 2.5s): automatically switches between
                // DS5 Wired (USB) <-> DS5 Wireless (DSX) when cable is plugged/unplugged even while idle!
                if (_settings.TriggerRoute == PreferredTriggerRoute.Auto &&
                    !_reconnectRequested &&
                    ((loopStart - lastAutoTransportCheck) / (double)Stopwatch.Frequency) >= 2.5)
                {
                    lastAutoTransportCheck = loopStart;
                    CheckAutoDs5HotSwitch();
                }

                // Select telemetry source: Offline simulator takes precedence when active
                ITelemetrySource source = _offlineSim.IsConnected ? _offlineSim : _iracingSource;
                bool hasFrame = source.TryReadFrame(out var tel);
                SessionMetadata session = source.CurrentSession;

                // Auto-switch profile by iRacing CarPath when enabled and driving live iRacing
                if (hasFrame && !_offlineSim.IsConnected && _settings.AutoSwitchProfileByCar &&
                    !string.IsNullOrWhiteSpace(session.CarPath) &&
                    !string.Equals(session.CarPath, lastMatchedCarPath, StringComparison.OrdinalIgnoreCase))
                {
                    lastMatchedCarPath = session.CarPath;
                    var matched = _profileStore.MatchProfileForCar(session);
                    if (matched is not null && !string.Equals(matched.Id, _activeProfile.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        // CRITICAL: Never let car auto-switch silently turn off an active virtual remapper
                        // or overwrite the user's active stick/deadzone/curve tuning mid-session!
                        var preserved = matched with { Input = _activeProfile.Input };
                        ApplyProfileHot(preserved, persist: true);
                        _log.Info("Profile", $"识别到车型 [{session.CarScreenName}]，自动切换力反馈预设 -> {preserved.Name}（已保留当前摇杆与重映射状态）");
                        ActiveProfileAutoSwitched?.Invoke(preserved);
                    }
                }

                var activeTriggers = _activeProfile.GetEffectiveTriggers(ActiveParameterFamily);
                float shiftDurMs = activeTriggers.RightTrigger.GearShiftKick.PulseDurationMs;
                DynamicsState dyn = hasFrame ? _dynamics.Update(in tel, session, dt, shiftDurMs) : default;
                Volatile.Write(ref _latestSpeedKph, dyn.IsActive ? dyn.SpeedKph : 0f);

                EffectEvaluationResult eval = _effectGraph.Evaluate(in dyn, dt);
                HapticFrame outFrame = eval.Frame;

                // Apply direct hardware quick-test override or DSE Fn shortcut tactile confirmation pulse
                bool shortcutPulseActive = false;
                if (_quickTestKind != (int)HardwareQuickTestKind.None)
                {
                    if (loopStart <= _quickTestUntilTimestamp)
                    {
                        outFrame = BuildQuickTestFrame((HardwareQuickTestKind)_quickTestKind, activeTriggers);
                    }
                    else
                    {
                        _quickTestKind = (int)HardwareQuickTestKind.None;
                        outFrame = HapticFrame.Zero;
                    }
                }
                else if (loopStart <= Volatile.Read(ref _shortcutPulseUntilTimestamp))
                {
                    shortcutPulseActive = true;
                    float amp = Volatile.Read(ref _shortcutPulseAmplitude);
                    if (_shortcutPulseDoubleTap)
                    {
                        double elapsedMs = (loopStart - Volatile.Read(ref _shortcutPulseStartTimestamp)) * 1000.0 / Stopwatch.Frequency;
                        // Two crisp 55 ms taps separated by a 45 ms gap for preset switch confirmation
                        bool onBeat = elapsedMs < 55.0 || elapsedMs >= 100.0;
                        amp = onBeat ? amp : 0f;
                    }
                    outFrame = new HapticFrame(amp, amp, outFrame.LeftTrigger, outFrame.RightTrigger, outFrame.LeftTriggerImpulse, outFrame.RightTriggerImpulse);
                }

                // Track exit fail-safe release
                bool activeNow = dyn.IsActive || shortcutPulseActive || _quickTestKind != (int)HardwareQuickTestKind.None || eval.NodeMeters.Values.Any(v => v > 0.01f);
                lock (_backendLock)
                {
                    if (_backend is { IsConnected: true })
                    {
                        if (_backend is Hardware.DualSense.DualSenseHidBackend dsHid && dsHid.PollMaintenance())
                        {
                            _log.Info("Backend", $"检测到 USB 4声道音频端点就绪，已自动热升级至 48kHz HD 音圈直驱: {dsHid.DisplayName}");
                        }

                        if (activeNow)
                        {
                            _backend.Submit(in outFrame);
                        }
                        else if (wasPreviouslyActive)
                        {
                            _backend.ReleaseAll();
                            outFrame = HapticFrame.Zero;
                        }

                        if (_backend is Hardware.DualSense.DsxUdpBackend dsx)
                            dsx.PollMaintenance(activeNow);
                    }
                }
                wasPreviouslyActive = activeNow;

                // Publish immutable lock-free RuntimeSnapshot for the 30-60 Hz WPF UI thread
                string backendName;
                bool backendConn;
                HapticCapabilities caps;
                lock (_backendLock)
                {
                    backendName = _backend?.DisplayName ?? "未检测到兼容手柄";
                    backendConn = _backend?.IsConnected ?? false;
                    caps = _backend?.Capabilities ?? HapticCapabilities.None;
                }

                _snapshot = new RuntimeSnapshot
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    TelemetryConnected = source.IsConnected,
                    TelemetrySourceName = source.SourceName,
                    Session = session,
                    Telemetry = tel,
                    Dynamics = dyn,
                    OutputFrame = outFrame,
                    ActiveBackendName = backendName,
                    BackendConnected = backendConn,
                    BackendCapabilities = caps,
                    ActiveParameterFamily = ActiveParameterFamily,
                    RemapperActive = _remapperActive,
                    VirtualXInputSlot = _virtualXInputSlot,
                    ActiveInputReaderName = _activeInputReaderName,
                    RemapperStatusMessage = _remapperStatusMessage,
                    ViGEmAvailable = _vigemInstalled,
                    HidHideDetected = _hidHideDetected,
                    HidHideSelfWhitelisted = _hidHideWhitelisted,
                    HidHidePhysicalCloaked = _hidHidePhysicalCloaked,
                    HidHideCloakedCount = _hidHideCloakedCount,
                    RawInput = _latestRawInput,
                    RemappedInput = _latestRemappedInput,
                    NodeMeters = eval.NodeMeters,
                    ActiveProfileId = _activeProfile.Id,
                    InputLoopHz = Volatile.Read(ref _inputLoopHz),
                    HapticsLoopHz = Volatile.Read(ref _hapticsLoopHz)
                };

                hzFrames++;
                double hzWindowSec = (loopStart - hzWindowStart) / (double)Stopwatch.Frequency;
                if (hzWindowSec >= 1.0)
                {
                    Volatile.Write(ref _hapticsLoopHz, hzFrames / hzWindowSec);
                    hzFrames = 0;
                    hzWindowStart = loopStart;
                }

                PreciseWait(loopStart, targetPeriodSec, ct);
            }
        }
        finally
        {
            SafeReleaseHardware();
            lock (_backendLock)
            {
                _backend?.Dispose();
                _backend = null;
            }
        }
    }

    private void CheckAutoDs5HotSwitch()
    {
        ControllerTransport? curTransport = null;
        ControllerFamily curFamily = ControllerFamily.Unknown;
        lock (_backendLock)
        {
            if (_backend is { IsConnected: true })
            {
                curFamily = _backend.Capabilities.Family;
                curTransport = _backend.Capabilities.Transport;
            }
        }

        if (curFamily != ControllerFamily.DualSense)
            return;

        if (curTransport == ControllerTransport.UsbHid && !Hardware.DualSense.DualSenseHidBackend.HasConnectedDevice(usbOnly: true))
        {
            _log.Info("Backend", "检测到 DS5 有线已断开，自动重新侦测无线 DSX 或其他通道...");
            _reconnectRequested = true;
        }
        else if (curTransport == ControllerTransport.DsxUdp && Hardware.DualSense.DualSenseHidBackend.HasConnectedDevice(usbOnly: true))
        {
            _log.Info("Backend", "检测到 DS5 已插入 USB 数据线，自动切换为 DS5 有线连接...");
            _reconnectRequested = true;
        }
        else if (curTransport == ControllerTransport.BluetoothHid &&
                 (!Hardware.DualSense.DualSenseHidBackend.HasConnectedDevice(usbOnly: false) ||
                  Hardware.DualSense.DualSenseHidBackend.HasConnectedDevice(usbOnly: true)))
        {
            _reconnectRequested = true;
        }
    }

    private void EnsureBackendConnected(long now, ref long lastProbe)
    {
        bool needConnect;
        lock (_backendLock)
        {
            needConnect = _reconnectRequested || _backend is null || !_backend.IsConnected;
        }

        if (!needConnect)
            return;

        if (!_reconnectRequested && ((now - lastProbe) / (double)Stopwatch.Frequency) < 2.0)
            return;

        // Run slow HID / GameInput enumeration asynchronously so the 60 Hz telemetry & UI snapshot loop NEVER stalls!
        if (Interlocked.CompareExchange(ref _backendConnectInFlight, 1, 0) != 0)
            return;

        lastProbe = now;
        _reconnectRequested = false;
        AppSettings settingsSnapshot = _settings;

        _ = Task.Run(() =>
        {
            IHapticBackend? next = null;
            try
            {
                if (_disposed || _cts is null || _cts.IsCancellationRequested)
                    return;

                next = BackendRouter.ConnectBest(settingsSnapshot, () => _virtualXInputSlot);

                lock (_backendLock)
                {
                    if (_disposed || _cts is null || _cts.IsCancellationRequested)
                    {
                        next?.Dispose();
                        return;
                    }

                    _backend?.Dispose();
                    _backend = next;
                    next = null;
                }

                IHapticBackend? active;
                lock (_backendLock)
                    active = _backend;

                if (active is not null)
                {
                    _log.Info("Backend", $"已连接输出后端: {active.DisplayName}");
                    var detectedFamily = NormalizeParameterFamily(active.Capabilities.Family);
                    SwitchParameterFamilyIfNeeded(detectedFamily, $"检测到 {active.DisplayName}");
                }
            }
            catch (Exception ex)
            {
                _log.Warn("Backend", $"探测输出后端异常: {ex.Message}");
                next?.Dispose();
            }
            finally
            {
                Interlocked.Exchange(ref _backendConnectInFlight, 0);
            }
        });
    }

    private static HapticFrame BuildQuickTestFrame(HardwareQuickTestKind kind, TriggerHapticsConfig activeTriggers)
    {
        double tSec = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        bool absOn = ((tSec * 7.5) % 1.0) < 0.56;
        bool tcOn = ((tSec * 9.5) % 1.0) < 0.56;
        float master = Math.Clamp(activeTriggers.MasterGain, 0f, 2f);

        static TriggerCommand BuildDampCmd(TriggerDampingConfig cfg, float masterGain)
        {
            float baseStr = Math.Clamp(cfg.BaseStrength * masterGain, 0f, 1f);
            float endStr = Math.Clamp((cfg.BaseStrength + (Math.Clamp(cfg.DynamicStiffening, 0f, 1.5f) * 0.45f)) * masterGain, baseStr, 1f);
            if (!cfg.Enabled || endStr <= 0.02f)
                return TriggerCommand.Released;
            return new TriggerCommand(
                new TriggerResistanceCommand(TriggerResistanceMode.Progressive, Math.Clamp(cfg.StartPosition, 0f, 0.80f), baseStr, endStr),
                default);
        }

        return kind switch
        {
            HardwareQuickTestKind.LeftGrip => new HapticFrame(0.85f, 0f, TriggerCommand.Released, TriggerCommand.Released, 0f, 0f),
            HardwareQuickTestKind.RightGrip => new HapticFrame(0f, 0.85f, TriggerCommand.Released, TriggerCommand.Released, 0f, 0f),
            HardwareQuickTestKind.LeftTriggerDamping => new HapticFrame(0f, 0f,
                BuildDampCmd(activeTriggers.LeftTrigger.ProgressiveDamping, master),
                TriggerCommand.Released, 0f, 0f),
            HardwareQuickTestKind.LeftTriggerVibration => new HapticFrame(0f, 0f,
                new TriggerCommand(new TriggerResistanceCommand(TriggerResistanceMode.Off, 0f, 0f, 0f), new TriggerVibrationCommand(1.0f, 18f, 0.0f, 0.55f)),
                TriggerCommand.Released, LeftTriggerImpulse: absOn ? 1.0f : 0f, RightTriggerImpulse: 0f),
            HardwareQuickTestKind.RightTriggerDamping => new HapticFrame(0f, 0f,
                TriggerCommand.Released,
                BuildDampCmd(activeTriggers.RightTrigger.ThrottleDamping, master), 0f, 0f),
            HardwareQuickTestKind.RightTriggerVibration => new HapticFrame(0f, 0f,
                TriggerCommand.Released,
                new TriggerCommand(new TriggerResistanceCommand(TriggerResistanceMode.Off, 0f, 0f, 0f), new TriggerVibrationCommand(1.0f, 24f, 0.0f, 0.55f)),
                LeftTriggerImpulse: 0f, RightTriggerImpulse: tcOn ? 1.0f : 0f),
            _ => HapticFrame.Zero
        };
    }

    private static void PreciseWait(long loopStartTicks, double periodSec, CancellationToken ct)
    {
        long targetTicks = loopStartTicks + (long)(periodSec * Stopwatch.Frequency);
        while (!ct.IsCancellationRequested)
        {
            long remaining = targetTicks - Stopwatch.GetTimestamp();
            if (remaining <= 0)
                break;

            double remMs = remaining * 1000.0 / Stopwatch.Frequency;
            if (remMs > 2.0)
                Thread.Sleep(1);
            else
                Thread.SpinWait(64);
        }
    }

    private void SwitchParameterFamilyIfNeeded(ControllerFamily nextFamily, string reason)
    {
        var normalized = NormalizeParameterFamily(nextFamily);
        int prev = Interlocked.Exchange(ref _activeParameterFamily, (int)normalized);
        if (prev == (int)normalized)
            return;

        var profile = _activeProfile;
        _effectGraph.UpdateConfig(profile.GetEffectiveTriggers(normalized), profile.Body);
        string modeLabel = normalized == ControllerFamily.XboxOne ? "XBOX" : "DS5";
        _log.Info("Profile", $"{reason}，已自动切换为 {modeLabel} 扳机参数");
        ActiveParameterFamilyChanged?.Invoke(normalized);
    }

    private static ControllerFamily NormalizeParameterFamily(ControllerFamily family) =>
        family is ControllerFamily.XboxOne or ControllerFamily.GenericXInput
            ? ControllerFamily.XboxOne
            : ControllerFamily.DualSense;

    private static ControllerFamily InferParameterFamilyFromRoute(PreferredTriggerRoute route) =>
        route is PreferredTriggerRoute.XboxOneNative
            or PreferredTriggerRoute.XInputFallback
            ? ControllerFamily.XboxOne
            : ControllerFamily.DualSense;

    private bool ProcessDseFnBlindShortcuts(in RawGamepadState raw, long nowTicks)
    {
        const GamepadButtons fnMask = GamepadButtons.DualSenseFnLeft | GamepadButtons.DualSenseFnRight;
        const GamepadButtons dpadMask = GamepadButtons.DPadUp | GamepadButtons.DPadDown | GamepadButtons.DPadLeft | GamepadButtons.DPadRight;

        bool fnHeld = (raw.Buttons & fnMask) != 0;
        if (!fnHeld || !_settings.EnableDseFnShortcuts)
        {
            _prevFnDpadButtons = GamepadButtons.None;
            return false;
        }

        GamepadButtons curDpad = raw.Buttons & dpadMask;
        GamepadButtons newlyPressed = curDpad & ~_prevFnDpadButtons;
        _prevFnDpadButtons = curDpad;

        if (newlyPressed == GamepadButtons.None)
            return true;

        if (_lastFnShortcutTimestamp > 0 && ((nowTicks - _lastFnShortcutTimestamp) / (double)Stopwatch.Frequency) < 0.14)
            return true;

        _lastFnShortcutTimestamp = nowTicks;

        if (newlyPressed.HasFlag(GamepadButtons.DPadUp) || newlyPressed.HasFlag(GamepadButtons.DPadDown))
        {
            float delta = newlyPressed.HasFlag(GamepadButtons.DPadUp) ? 0.10f : -0.10f;
            AppProfile updated;
            float nextGain;
            lock (_profileMutationLock)
            {
                var cur = _activeProfile;
                nextGain = Math.Clamp(MathF.Round((cur.Body.MasterGain + delta) * 100f) / 100f, 0f, 2.0f);
                updated = cur with
                {
                    Body = cur.Body with
                    {
                        MasterEnabled = nextGain > 0.001f || cur.Body.MasterEnabled,
                        MasterGain = nextGain
                    }
                };
                ApplyProfileHot(updated, persist: true);
            }

            TriggerShortcutConfirmationPulse(
                nowTicks,
                amplitude: nextGain > 0.01f ? Math.Clamp(nextGain * 0.72f, 0.16f, 1.0f) : 0f,
                durationSec: 0.105,
                doubleTap: false);
            _log.Info("Shortcut", $"DSE Fn + {(delta > 0f ? "↑" : "↓")} 赛中盲调机身总增益 -> {nextGain * 100f:F0}%");
            ActiveProfileAutoSwitched?.Invoke(updated);
            return true;
        }

        if (newlyPressed.HasFlag(GamepadButtons.DPadLeft) || newlyPressed.HasFlag(GamepadButtons.DPadRight))
        {
            int step = newlyPressed.HasFlag(GamepadButtons.DPadRight) ? 1 : -1;
            AppProfile? switched = null;
            lock (_profileMutationLock)
            {
                var list = _profileStore.Profiles;
                if (list.Count > 1)
                {
                    int curIdx = list.FindIndex(p => string.Equals(p.Id, _activeProfile.Id, StringComparison.OrdinalIgnoreCase));
                    if (curIdx < 0) curIdx = 0;
                    int nextIdx = (curIdx + step + list.Count) % list.Count;
                    // Preserve active input remapping & stick calibration when cycling presets mid-race
                    switched = list[nextIdx] with { Input = _activeProfile.Input };
                    ApplyProfileHot(switched, persist: true);
                }
            }

            if (switched is not null)
            {
                TriggerShortcutConfirmationPulse(
                    nowTicks,
                    amplitude: Math.Clamp(switched.Body.MasterGain * 0.75f, 0.28f, 0.95f),
                    durationSec: 0.160,
                    doubleTap: true);
                _log.Info("Shortcut", $"DSE Fn + {(step > 0 ? "→" : "←")} 赛中盲切预设 -> {switched.Name}");
                ActiveProfileAutoSwitched?.Invoke(switched);
            }
        }

        return true;
    }

    private void TriggerShortcutConfirmationPulse(long nowTicks, float amplitude, double durationSec, bool doubleTap)
    {
        if (amplitude <= 0.005f)
            return;

        _shortcutPulseDoubleTap = doubleTap;
        Volatile.Write(ref _shortcutPulseAmplitude, Math.Clamp(amplitude, 0f, 1f));
        Volatile.Write(ref _shortcutPulseStartTimestamp, nowTicks);
        Volatile.Write(ref _shortcutPulseUntilTimestamp, nowTicks + (long)(durationSec * Stopwatch.Frequency));
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        RestoreHidHideAutoCloak();
        DisposeBackendSafely();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        Stop();
        _iracingSource.Dispose();
        _offlineSim.Dispose();
    }
}
