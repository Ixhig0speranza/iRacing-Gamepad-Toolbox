using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Hardware.DualSense;

/// <summary>
/// Crash-safe recovery record persisted before raising a DualSense / DualSense Edge Windows audio endpoint
/// to 100%, ensuring original user volume (often 0% / muted) is always restored even after power loss or forced termination.
/// </summary>
public sealed record DualSenseAudioVolumeGuardRecord(
    string PnpId,
    string FriendlyName,
    float PreviousScalar,
    bool PreviousMuted,
    DateTimeOffset SavedAtUtc);

/// <summary>
/// Zero-dependency Win32 WASAPI Shared-Mode 4-channel 48 kHz HD Haptics streamer for wired Sony DualSense
/// and DualSense Edge controllers. Targets the controller's dedicated USB audio endpoint by VID/PID PnP ID,
/// keeps channels 1-2 (headphone/speaker) strictly silent, and drives channels 3-4 (left/right voice-coil
/// actuators) via <see cref="DualSenseHdSynthesizer"/> on a high-priority event-driven audio thread.
/// Never alters the user's Windows default audio playback device.
/// </summary>
public sealed class DualSenseAudioHapticsEngine : IDisposable
{
    private const int DataFlowRender = 0;
    private const uint DeviceStateActive = 0x00000001;
    private const int ShareModeShared = 0;
    private const uint StreamFlagEventCallback = 0x00040000;
    private const uint ClsCtxAll = 23;
    private const ushort WaveFormatIeeeFloat = 0x0003;
    private const ushort WaveFormatExtensible = 0xFFFE;

    private static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IidAudioRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
    private static readonly Guid IidSimpleAudioVolume = new("87CE5498-68D6-44E5-9215-6DA47EF883D8");
    private static readonly Guid IidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Guid SubFormatIeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");

    private static readonly Guid PkeyFriendlyNameFmtId = new("a45c254e-df1c-4efd-8020-67d146a850e0");
    private const uint PkeyFriendlyNamePid = 14;
    private static readonly Guid PkeyDeviceInstanceFmtId = new("b3f8fa53-0004-438e-9003-51a46e139bfc");
    private const uint PkeyDeviceInstancePid = 2;

    private static readonly object GuardFileLock = new();
    private static readonly JsonSerializerOptions GuardJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static string DefaultVolumeGuardPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IRacingGamepadToolbox",
            "dse_audio_volume_guard.json");

    private readonly object _frameLock = new();
    private HapticFrame _targetFrame = HapticFrame.Zero;
    private long _lastSubmitTimestamp;

    private Thread? _audioThread;
    private CancellationTokenSource? _cts;
    private volatile bool _isActive;
    private volatile int _sampleRate = 48000;
    private volatile int _channels = 4;
    private volatile string _endpointName = string.Empty;
    private volatile string _lastStatus = "未启动";

    public bool IsActive => _isActive;
    public int SampleRate => _sampleRate;
    public int Channels => _channels;
    public string EndpointName => _endpointName;
    public string LastStatus => _lastStatus;

    /// <summary>
    /// Attempts to open and start a 4-channel 48 kHz WASAPI shared stream on the wired DualSense / Edge endpoint.
    /// </summary>
    public bool TryStart(ushort targetProductId)
    {
        Stop();

        var cts = new CancellationTokenSource();
        using var readyEvent = new ManualResetEventSlim(false);
        bool startedOk = false;

        var thread = new Thread(() =>
        {
            RunAudioThread(targetProductId, ok =>
            {
                startedOk = ok;
                readyEvent.Set();
            }, cts.Token);
        })
        {
            Name = "DualSense-HD-Haptics-WASAPI",
            IsBackground = true,
            Priority = ThreadPriority.Highest
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();

        // Wait up to 800ms for WASAPI device discovery & stream startup
        readyEvent.Wait(800);
        if (!startedOk)
        {
            cts.Cancel();
            thread.Join(400);
            cts.Dispose();
            _isActive = false;
            return false;
        }

        _cts = cts;
        _audioThread = thread;
        return true;
    }

    public void Submit(in HapticFrame frame)
    {
        lock (_frameLock)
        {
            _targetFrame = frame;
            _lastSubmitTimestamp = Stopwatch.GetTimestamp();
        }
    }

    public void ReleaseAll()
    {
        lock (_frameLock)
        {
            _targetFrame = HapticFrame.Zero;
            _lastSubmitTimestamp = 0;
        }
    }

    public void Stop()
    {
        _isActive = false;
        var cts = Interlocked.Exchange(ref _cts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }

        var thread = Interlocked.Exchange(ref _audioThread, null);
        if (thread is not null && thread != Thread.CurrentThread)
        {
            try { thread.Join(500); } catch { }
        }

        cts?.Dispose();
    }

    public void Dispose() => Stop();

    public static string SerializeVolumeGuard(DualSenseAudioVolumeGuardRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var sanitized = record with { PreviousScalar = Math.Clamp(record.PreviousScalar, 0f, 1f) };
        return JsonSerializer.Serialize(sanitized, GuardJsonOptions);
    }

    public static bool TryDeserializeVolumeGuard(string? json, out DualSenseAudioVolumeGuardRecord? record)
    {
        record = null;
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            var parsed = JsonSerializer.Deserialize<DualSenseAudioVolumeGuardRecord>(json, GuardJsonOptions);
            if (parsed is null || float.IsNaN(parsed.PreviousScalar) || float.IsInfinity(parsed.PreviousScalar))
                return false;

            record = parsed with { PreviousScalar = Math.Clamp(parsed.PreviousScalar, 0f, 1f) };
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Checks on startup whether a previous process crashed while holding a DualSense / DualSense Edge
    /// USB audio endpoint at 100%, and restores the user's original volume &amp; mute state immediately.
    /// </summary>
    public static bool RestoreOrphanedEndpointVolumeIfNeeded(out string restoredSummary)
    {
        restoredSummary = string.Empty;
        if (!TryReadVolumeGuardFile(out var guard) || guard is null)
            return false;

        bool comInit = false;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? epVol = null;
        try
        {
            int hrInit = CoInitializeEx(IntPtr.Zero, 0);
            comInit = hrInit is 0 or 1;
            enumerator = (IMMDeviceEnumerator)(object)new MMDeviceEnumeratorCom();
            if (!TryFindDualSenseAudioDevice(enumerator, HardwareModuleInfo.DualSenseEdgeProductId, out device, out string friendlyName, out _) ||
                device is null)
            {
                return false;
            }

            Guid iidEpVol = IidAudioEndpointVolume;
            if (device.Activate(ref iidEpVol, ClsCtxAll, IntPtr.Zero, out object epVolObj) != 0 ||
                epVolObj is not IAudioEndpointVolume activated)
            {
                return false;
            }

            epVol = activated;
            Guid ctx = Guid.Empty;
            int hr1 = epVol.SetMasterVolumeLevelScalar(Math.Clamp(guard.PreviousScalar, 0f, 1f), ref ctx);
            int hr2 = epVol.SetMute(guard.PreviousMuted, ref ctx);
            if (hr1 == 0 && hr2 == 0)
            {
                DeleteVolumeGuardFile();
                restoredSummary = $"检测到上次异常退出残留音量保护，已将 [{friendlyName}] 恢复为 {guard.PreviousScalar * 100f:F0}% (静音={guard.PreviousMuted})";
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseCom(epVol);
            ReleaseCom(device);
            ReleaseCom(enumerator);
            if (comInit)
                CoUninitialize();
        }
    }

    private void RunAudioThread(ushort targetProductId, Action<bool> signalReady, CancellationToken ct)
    {
        bool comInit = false;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? audioClient = null;
        IAudioRenderClient? renderClient = null;
        ISimpleAudioVolume? sessionVolume = null;
        IAudioEndpointVolume? endpointVolume = null;
        bool savedEndpointVolume = false;
        float prevEndpointScalar = 1.0f;
        bool prevEndpointMuted = false;
        IntPtr pMixFormat = IntPtr.Zero;
        EventWaitHandle? bufferEvent = null;
        bool signaled = false;

        try
        {
            int hrInit = CoInitializeEx(IntPtr.Zero, 0); // COINIT_MULTITHREADED
            comInit = hrInit is 0 or 1; // S_OK or S_FALSE

            enumerator = (IMMDeviceEnumerator)(object)new MMDeviceEnumeratorCom();
            if (!TryFindDualSenseAudioDevice(enumerator, targetProductId, out device, out string friendlyName, out string pnpId) || device is null)
            {
                _lastStatus = "未检测到已启用的 DualSense 4声道 USB 音频端点";
                signalReady(false);
                signaled = true;
                return;
            }

            Guid iidAc = IidAudioClient;
            int hr = device.Activate(ref iidAc, ClsCtxAll, IntPtr.Zero, out object acObj);
            if (hr != 0 || acObj is not IAudioClient ac)
            {
                _lastStatus = $"激活 WASAPI AudioClient 失败 (0x{hr:X8})";
                signalReady(false);
                signaled = true;
                return;
            }
            audioClient = ac;

            hr = audioClient.GetMixFormat(out pMixFormat);
            if (hr != 0 || pMixFormat == IntPtr.Zero)
            {
                _lastStatus = $"读取音频混合格式失败 (0x{hr:X8})";
                signalReady(false);
                signaled = true;
                return;
            }

            var wf = Marshal.PtrToStructure<WaveFormatEx>(pMixFormat);
            if (wf.nChannels < 4 || wf.wBitsPerSample != 32 || !IsIeeeFloatFormat(pMixFormat, wf))
            {
                _lastStatus = $"音频格式不兼容 HD 触觉 (ch={wf.nChannels}, bits={wf.wBitsPerSample}, tag=0x{wf.wFormatTag:X4})";
                signalReady(false);
                signaled = true;
                return;
            }

            // 16 ms shared buffer (~768 frames @ 48 kHz) — low latency with zero xruns
            long bufferDuration100Ns = 160_000;
            hr = audioClient.Initialize(
                ShareModeShared,
                StreamFlagEventCallback,
                bufferDuration100Ns,
                0,
                pMixFormat,
                IntPtr.Zero);
            if (hr != 0)
            {
                // Fallback to default device period if 16 ms is rejected
                hr = audioClient.Initialize(ShareModeShared, StreamFlagEventCallback, 0, 0, pMixFormat, IntPtr.Zero);
                if (hr != 0)
                {
                    _lastStatus = $"初始化 WASAPI 共享流失败 (0x{hr:X8})";
                    signalReady(false);
                    signaled = true;
                    return;
                }
            }

            bufferEvent = new EventWaitHandle(false, EventResetMode.AutoReset);
            hr = audioClient.SetEventHandle(bufferEvent.SafeWaitHandle.DangerousGetHandle());
            if (hr != 0)
            {
                _lastStatus = $"绑定 WASAPI 回调事件失败 (0x{hr:X8})";
                signalReady(false);
                signaled = true;
                return;
            }

            hr = audioClient.GetBufferSize(out uint bufferFrameCount);
            if (hr != 0 || bufferFrameCount == 0)
            {
                _lastStatus = $"查询 WASAPI 缓冲大小失败 (0x{hr:X8})";
                signalReady(false);
                signaled = true;
                return;
            }

            Guid iidRc = IidAudioRenderClient;
            hr = audioClient.GetService(ref iidRc, out object rcObj);
            if (hr != 0 || rcObj is not IAudioRenderClient rc)
            {
                _lastStatus = $"获取 WASAPI RenderClient 失败 (0x{hr:X8})";
                signalReady(false);
                signaled = true;
                return;
            }
            renderClient = rc;

            // Ensure our own app session volume is 100% and unmuted on the DualSense endpoint
            Guid iidVol = IidSimpleAudioVolume;
            if (audioClient.GetService(ref iidVol, out object volObj) == 0 && volObj is ISimpleAudioVolume vol)
            {
                sessionVolume = vol;
                vol.SetMute(false, IntPtr.Zero);
                vol.SetMasterVolume(1.0f, IntPtr.Zero);
            }

            // CRITICAL: Windows endpoint master volume scales DualSense USB Audio channels 3 & 4 (voice coils)!
            // Many users set DualSense speaker volume to 0% or Mute in Windows so game audio doesn't leak out.
            // Because channels 1 & 2 (speaker/headphone) are strictly zeroed by our engine, temporarily raising
            // the DualSense endpoint volume to 100% activates full HD voice-coil haptics silently, and we restore
            // the user's previous endpoint volume/mute cleanly on Stop().
            Guid iidEpVol = IidAudioEndpointVolume;
            if (device.Activate(ref iidEpVol, ClsCtxAll, IntPtr.Zero, out object epVolObj) == 0 &&
                epVolObj is IAudioEndpointVolume epVol)
            {
                endpointVolume = epVol;
                if (TryReadVolumeGuardFile(out var orphanedGuard) && orphanedGuard is not null)
                {
                    // Adopt true pre-crash user volume so 100% left over from an abnormal termination is never mistaken for original!
                    prevEndpointScalar = Math.Clamp(orphanedGuard.PreviousScalar, 0f, 1f);
                    prevEndpointMuted = orphanedGuard.PreviousMuted;
                    savedEndpointVolume = true;
                    Guid ctx = Guid.Empty;
                    epVol.SetMute(false, ref ctx);
                    epVol.SetMasterVolumeLevelScalar(1.0f, ref ctx);
                }
                else if (epVol.GetMasterVolumeLevelScalar(out prevEndpointScalar) == 0 &&
                         epVol.GetMute(out prevEndpointMuted) == 0)
                {
                    savedEndpointVolume = true;
                    if (prevEndpointMuted || prevEndpointScalar < 0.99f)
                    {
                        WriteVolumeGuardFile(new DualSenseAudioVolumeGuardRecord(
                            pnpId,
                            friendlyName,
                            Math.Clamp(prevEndpointScalar, 0f, 1f),
                            prevEndpointMuted,
                            DateTimeOffset.UtcNow));
                    }

                    Guid ctx = Guid.Empty;
                    if (prevEndpointMuted)
                        epVol.SetMute(false, ref ctx);
                    if (prevEndpointScalar < 0.99f)
                        epVol.SetMasterVolumeLevelScalar(1.0f, ref ctx);
                }
            }

            int channels = wf.nChannels;
            int sampleRate = (int)wf.nSamplesPerSec;
            var synth = new DualSenseHdSynthesizer(sampleRate);

            // Prime initial buffer with exact silence before Start()
            if (renderClient.GetBuffer(bufferFrameCount, out IntPtr initBuf) == 0 && initBuf != IntPtr.Zero)
            {
                unsafe
                {
                    new Span<float>((void*)initBuf, checked((int)bufferFrameCount * channels)).Clear();
                }
                renderClient.ReleaseBuffer(bufferFrameCount, 0);
            }

            hr = audioClient.Start();
            if (hr != 0)
            {
                _lastStatus = $"启动 WASAPI 流失败 (0x{hr:X8})";
                signalReady(false);
                signaled = true;
                return;
            }

            _sampleRate = sampleRate;
            _channels = channels;
            _endpointName = friendlyName;
            _lastStatus = $"已启动 ({sampleRate} Hz, {channels}ch, {friendlyName})";
            _isActive = true;
            signalReady(true);
            signaled = true;

            WaitHandle[] waitHandles = [bufferEvent, ct.WaitHandle];
            long staleThresholdTicks = (long)(0.28 * Stopwatch.Frequency);

            while (!ct.IsCancellationRequested)
            {
                int signaledIdx = WaitHandle.WaitAny(waitHandles, 50);
                if (signaledIdx == 1 || ct.IsCancellationRequested)
                    break;

                hr = audioClient.GetCurrentPadding(out uint padding);
                if (hr != 0)
                {
                    // Device unplugged or invalidated (AUDCLNT_E_DEVICE_INVALIDATED)
                    _lastStatus = $"WASAPI 音频流断开 (0x{hr:X8})";
                    break;
                }

                if (padding >= bufferFrameCount)
                    continue;

                uint framesToWrite = bufferFrameCount - padding;
                hr = renderClient.GetBuffer(framesToWrite, out IntPtr pData);
                if (hr != 0 || pData == IntPtr.Zero)
                {
                    _lastStatus = $"WASAPI 获取写缓冲失败 (0x{hr:X8})";
                    break;
                }

                HapticFrame frame;
                long lastTs;
                lock (_frameLock)
                {
                    frame = _targetFrame;
                    lastTs = _lastSubmitTimestamp;
                }

                // Fail-safe: ramp cleanly to zero if telemetry stops arriving for >280ms
                if (lastTs == 0 || (Stopwatch.GetTimestamp() - lastTs) > staleThresholdTicks)
                    frame = HapticFrame.Zero;

                unsafe
                {
                    var span = new Span<float>((void*)pData, checked((int)framesToWrite * channels));
                    synth.RenderInterleaved(span, channels, (int)framesToWrite, in frame);
                }

                hr = renderClient.ReleaseBuffer(framesToWrite, 0);
                if (hr != 0)
                {
                    _lastStatus = $"WASAPI 提交缓冲失败 (0x{hr:X8})";
                    break;
                }
            }

            try { audioClient.Stop(); } catch { }
        }
        catch (Exception ex)
        {
            _lastStatus = $"WASAPI 异常: {ex.Message}";
        }
        finally
        {
            _isActive = false;
            if (!signaled)
                signalReady(false);

            if (savedEndpointVolume && endpointVolume is not null)
            {
                try
                {
                    Guid ctx = Guid.Empty;
                    int hr1 = endpointVolume.SetMasterVolumeLevelScalar(prevEndpointScalar, ref ctx);
                    int hr2 = endpointVolume.SetMute(prevEndpointMuted, ref ctx);
                    if (hr1 == 0 && hr2 == 0)
                        DeleteVolumeGuardFile();
                }
                catch
                {
                }
            }

            bufferEvent?.Dispose();
            if (pMixFormat != IntPtr.Zero)
                Marshal.FreeCoTaskMem(pMixFormat);
            ReleaseCom(endpointVolume);
            ReleaseCom(sessionVolume);
            ReleaseCom(renderClient);
            ReleaseCom(audioClient);
            ReleaseCom(device);
            ReleaseCom(enumerator);
            if (comInit)
                CoUninitialize();
        }
    }

    private static void WriteVolumeGuardFile(DualSenseAudioVolumeGuardRecord record)
    {
        lock (GuardFileLock)
        {
            try
            {
                string path = DefaultVolumeGuardPath;
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(path, SerializeVolumeGuard(record));
            }
            catch
            {
            }
        }
    }

    private static bool TryReadVolumeGuardFile(out DualSenseAudioVolumeGuardRecord? record)
    {
        record = null;
        lock (GuardFileLock)
        {
            try
            {
                string path = DefaultVolumeGuardPath;
                if (!File.Exists(path))
                    return false;
                return TryDeserializeVolumeGuard(File.ReadAllText(path), out record);
            }
            catch
            {
                return false;
            }
        }
    }

    private static void DeleteVolumeGuardFile()
    {
        lock (GuardFileLock)
        {
            try
            {
                string path = DefaultVolumeGuardPath;
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }
    }

    private static bool TryFindDualSenseAudioDevice(
        IMMDeviceEnumerator enumerator,
        ushort targetProductId,
        out IMMDevice? matchedDevice,
        out string matchedName,
        out string matchedPnpId)
    {
        matchedDevice = null;
        matchedName = string.Empty;
        matchedPnpId = string.Empty;

        if (enumerator.EnumAudioEndpoints(DataFlowRender, DeviceStateActive, out IMMDeviceCollection? collection) != 0 ||
            collection is null)
        {
            return false;
        }

        try
        {
            if (collection.GetCount(out uint count) != 0)
                return false;

            string exactPidToken = $"VID_054C&PID_{targetProductId:X4}";
            IMMDevice? fallbackMatch = null;
            string fallbackName = string.Empty;
            string fallbackPnp = string.Empty;

            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out IMMDevice? dev) != 0 || dev is null)
                    continue;

                string friendly = string.Empty;
                string pnpId = string.Empty;
                if (dev.OpenPropertyStore(0, out IPropertyStore? store) == 0 && store is not null)
                {
                    try
                    {
                        friendly = ReadStringProperty(store, PkeyFriendlyNameFmtId, PkeyFriendlyNamePid);
                        pnpId = ReadStringProperty(store, PkeyDeviceInstanceFmtId, PkeyDeviceInstancePid);
                    }
                    finally
                    {
                        ReleaseCom(store);
                    }
                }

                bool isExactPid = pnpId.Contains(exactPidToken, StringComparison.OrdinalIgnoreCase);
                bool isAnyDualSense = isExactPid
                    || pnpId.Contains("VID_054C&PID_0DF2", StringComparison.OrdinalIgnoreCase)
                    || pnpId.Contains("VID_054C&PID_0CE6", StringComparison.OrdinalIgnoreCase)
                    || friendly.Contains("DualSense", StringComparison.OrdinalIgnoreCase);

                if (isExactPid)
                {
                    ReleaseCom(fallbackMatch);
                    matchedDevice = dev;
                    matchedName = friendly;
                    matchedPnpId = pnpId;
                    return true;
                }

                if (isAnyDualSense && fallbackMatch is null)
                {
                    fallbackMatch = dev;
                    fallbackName = friendly;
                    fallbackPnp = pnpId;
                }
                else
                {
                    ReleaseCom(dev);
                }
            }

            if (fallbackMatch is not null)
            {
                matchedDevice = fallbackMatch;
                matchedName = fallbackName;
                matchedPnpId = fallbackPnp;
                return true;
            }

            return false;
        }
        finally
        {
            ReleaseCom(collection);
        }
    }

    private static bool IsIeeeFloatFormat(IntPtr pMixFormat, WaveFormatEx wf)
    {
        if (wf.wFormatTag == WaveFormatIeeeFloat)
            return true;

        if (wf.wFormatTag == WaveFormatExtensible && wf.cbSize >= 22)
        {
            var ext = Marshal.PtrToStructure<WaveFormatExtensibleStruct>(pMixFormat);
            return ext.SubFormat == SubFormatIeeeFloat;
        }

        return false;
    }

    private static string ReadStringProperty(IPropertyStore store, Guid fmtId, uint pid)
    {
        var key = new PropertyKey { FmtId = fmtId, Pid = pid };
        if (store.GetValue(ref key, out PropVariant pv) != 0)
            return string.Empty;

        try
        {
            // VT_LPWSTR == 31
            if (pv.Vt == 31 && pv.Ptr1 != IntPtr.Zero)
                return Marshal.PtrToStringUni(pv.Ptr1) ?? string.Empty;
            return string.Empty;
        }
        finally
        {
            _ = PropVariantClear(ref pv);
        }
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
            Marshal.ReleaseComObject(obj);
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection? ppDevices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out uint pcDevices);

        [PreserveSig]
        int Item(uint nDevice, out IMMDevice? ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

        [PreserveSig]
        int OpenPropertyStore(int stgmAccess, out IPropertyStore? ppProperties);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint cProps);

        [PreserveSig]
        int GetAt(uint iProp, out PropertyKey pkey);

        [PreserveSig]
        int GetValue(ref PropertyKey key, out PropVariant pv);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig]
        int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);

        [PreserveSig]
        int GetBufferSize(out uint pNumBufferFrames);

        [PreserveSig]
        int GetStreamLatency(out long phnsLatency);

        [PreserveSig]
        int GetCurrentPadding(out uint pNumPaddingFrames);

        [PreserveSig]
        int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);

        [PreserveSig]
        int GetMixFormat(out IntPtr ppDeviceFormat);

        [PreserveSig]
        int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int SetEventHandle(IntPtr eventHandle);

        [PreserveSig]
        int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioRenderClient
    {
        [PreserveSig]
        int GetBuffer(uint numFramesRequested, out IntPtr ppData);

        [PreserveSig]
        int ReleaseBuffer(uint numFramesWritten, uint dwFlags);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig]
        int SetMasterVolume(float fLevel, IntPtr eventContext);

        [PreserveSig]
        int GetMasterVolume(out float pfLevel);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, IntPtr eventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(IntPtr pNotify);

        [PreserveSig]
        int UnregisterControlChangeNotify(IntPtr pNotify);

        [PreserveSig]
        int GetChannelCount(out uint pnChannelCount);

        [PreserveSig]
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);

        [PreserveSig]
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);

        [PreserveSig]
        int GetMasterVolumeLevel(out float pfLevelDB);

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float pfLevel);

        [PreserveSig]
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);

        [PreserveSig]
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);

        [PreserveSig]
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);

        [PreserveSig]
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid FmtId;
        public uint Pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Vt;
        public ushort W1;
        public ushort W2;
        public ushort W3;
        public IntPtr Ptr1;
        public IntPtr Ptr2;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormatExtensibleStruct
    {
        public WaveFormatEx Format;
        public ushort Samples;
        public uint dwChannelMask;
        public Guid SubFormat;
    }
}
