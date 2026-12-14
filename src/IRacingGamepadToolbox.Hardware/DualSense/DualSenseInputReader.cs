using System.Diagnostics;
using System.IO;
using Microsoft.Win32.SafeHandles;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.Native;

namespace IRacingGamepadToolbox.Hardware.DualSense;

/// <summary>
/// Non-blocking high-frequency physical DualSense / DualSense Edge HID input reader.
/// Uses an overlapped async FileStream drain thread so 250-1000 Hz USB and Bluetooth HID reports
/// never queue up stale lag and never block the 250 Hz virtual-remapper loop.
/// </summary>
public sealed class DualSenseInputReader : IPhysicalInputReader
{
    private const ushort HidUsagePageGenericDesktop = 0x01;
    private const ushort HidUsageJoystick = 0x04;
    private const ushort HidUsageGamepad = 0x05;

    private static readonly ushort[] SupportedPids =
    [
        HardwareModuleInfo.DualSenseProductId,
        HardwareModuleInfo.DualSenseEdgeProductId
    ];

    private readonly object _stateLock = new();
    private SafeFileHandle? _handle;
    private FileStream? _stream;
    private HidDeviceInfo? _deviceInfo;
    private CancellationTokenSource? _readCts;
    private Task? _readTask;
    private RawGamepadState _latestState;
    private volatile bool _hasSample;
    private volatile bool _streamHealthy;

    public string ReaderId => "dualsense-hid-reader";
    public string DeviceName => _deviceInfo is null
        ? "未连接"
        : $"{(DualSenseProtocol.IsDualSenseEdge(_deviceInfo.ProductId) ? "PS5 DualSense Edge" : "PS5 DualSense")} ({(_deviceInfo.IsBluetooth ? "BT" : "USB")})";
    public bool IsConnected => _streamHealthy && _handle is { IsInvalid: false, IsClosed: false };
    public int? LastBatteryPercent { get; private set; }

    public bool TryOpen()
    {
        Close();
        var devices = Win32Hid.EnumerateHidDevices(HardwareModuleInfo.SonyVendorId, SupportedPids);
        if (devices.Count == 0)
            return false;

        // Strictly prioritize the Generic Desktop Gamepad/Joystick HID collection over audio/vendor collections!
        var ordered = devices
            .OrderByDescending(d => d.UsagePage == HidUsagePageGenericDesktop && d.Usage is HidUsageGamepad or HidUsageJoystick ? 2 : 0)
            .ThenByDescending(d => d.InputReportByteLength >= 54 ? 1 : 0)
            .ToList();

        foreach (var dev in ordered)
        {
            if (dev.InputReportByteLength < 10)
                continue;

            if (dev.IsBluetooth)
            {
                // Use a brief synchronous handle for HidD_GetFeature (0x05) handshake before opening the overlapped stream
                using var featHandle = Win32Hid.OpenDevice(dev.DevicePath, read: true, write: false);
                if (!featHandle.IsInvalid)
                {
                    byte[] feat = new byte[Math.Max(41, dev.FeatureReportByteLength)];
                    feat[0] = 0x05;
                    Win32Hid.GetFeatureReport(featHandle, feat);
                }
            }

            // Open with FILE_FLAG_OVERLAPPED so async ReadAsync can be cancelled cleanly without ever hanging!
            var handle = Win32Hid.OpenDeviceOverlapped(dev.DevicePath, read: true, write: false);
            if (handle.IsInvalid)
                continue;

            try
            {
                int reportLen = dev.InputReportByteLength > 0 ? dev.InputReportByteLength : (dev.IsBluetooth ? 78 : 64);
                var stream = new FileStream(handle, FileAccess.Read, reportLen, isAsync: true);
                var cts = new CancellationTokenSource();

                _handle = handle;
                _stream = stream;
                _deviceInfo = dev;
                _readCts = cts;
                _hasSample = false;
                _streamHealthy = true;
                _readTask = Task.Run(() => ReadLoopAsync(stream, dev.IsBluetooth, reportLen, cts.Token));
                return true;
            }
            catch
            {
                handle.Dispose();
            }
        }

        return false;
    }

    public bool TryPoll(out RawGamepadState state)
    {
        if (!IsConnected)
        {
            state = default;
            return false;
        }

        lock (_stateLock)
        {
            state = _latestState;
            return _hasSample;
        }
    }

    private async Task ReadLoopAsync(FileStream stream, bool isBluetooth, int reportLen, CancellationToken ct)
    {
        byte[] buf = new byte[reportLen];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int bytesRead = await stream.ReadAsync(buf.AsMemory(0, reportLen), ct).ConfigureAwait(false);
                if (bytesRead <= 0)
                    break;

                if (DualSenseProtocol.TryParseInputReport(
                    buf.AsSpan(0, bytesRead),
                    isBluetooth,
                    Stopwatch.GetTimestamp(),
                    out var parsed,
                    out int? battery))
                {
                    lock (_stateLock)
                    {
                        _latestState = parsed;
                    }
                    _hasSample = true;

                    if (battery.HasValue)
                        LastBatteryPercent = battery;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on clean close
        }
        catch
        {
            // Device unplugged or I/O error
        }
        finally
        {
            _streamHealthy = false;
        }
    }

    private void Close()
    {
        _streamHealthy = false;
        var cts = Interlocked.Exchange(ref _readCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        try { _stream?.Dispose(); } catch { }
        _stream = null;

        try { _handle?.Dispose(); } catch { }
        _handle = null;

        var task = Interlocked.Exchange(ref _readTask, null);
        if (task is not null)
        {
            try { task.Wait(150); } catch { }
        }

        _deviceInfo = null;
        _hasSample = false;
    }

    public void Dispose() => Close();
}
