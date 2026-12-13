using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.DualSense;
using IRacingGamepadToolbox.Hardware.Native;
using IRacingGamepadToolbox.Hardware.XboxOne;

namespace IRacingGamepadToolbox.Hardware;

/// <summary>
/// Discovers and routes to the best available controller backend according to user preference.
/// Auto mode strictly uses 100% crash-proof Win32 HID / XInput paths (GameInput is opt-in only).
/// </summary>
public static class BackendRouter
{
    public static IHapticBackend? ConnectBest(AppSettings settings)
    {
        var candidates = BuildCandidates(settings);
        foreach (var factory in candidates)
        {
            IHapticBackend backend = factory();
            if (backend.TryConnect())
                return backend;
            backend.Dispose();
        }

        return null;
    }

    public static IPhysicalInputReader? OpenBestPhysicalReader(bool allowRawHid, int excludedXInputSlot = -1)
    {
        if (allowRawHid)
        {
            var ds5 = new DualSenseInputReader();
            if (ds5.TryOpen())
                return ds5;
            ds5.Dispose();
        }

        var xinput = new XInputPhysicalReader();
        if (xinput.TryOpen(excludedXInputSlot))
            return xinput;
        xinput.Dispose();

        return null;
    }

    private static List<Func<IHapticBackend>> BuildCandidates(AppSettings settings)
    {
        return settings.TriggerRoute switch
        {
            PreferredTriggerRoute.DualSenseNativeHid =>
            [
                () => new DualSenseHidBackend(),
                () => new XInputFallbackBackend()
            ],
            PreferredTriggerRoute.DsxUdp =>
            [
                () => new DsxUdpBackend(settings.DsxHost, settings.DsxPort, settings.DsxControllerIndex)
            ],
            // Independent Xbox One 4-Motor Route: Bluetooth HID 0x03 (background-safe) -> USB/2.4G GIP GameInput -> XInput fallback
            PreferredTriggerRoute.XboxOneAuto =>
            [
                () => new XboxOneHidBackend(),
                () => new GameInputBackend(),
                () => new XInputFallbackBackend()
            ],
            PreferredTriggerRoute.XboxOneBluetoothHid =>
            [
                () => new XboxOneHidBackend(),
                () => new XInputFallbackBackend()
            ],
            PreferredTriggerRoute.XboxOneGameInput =>
            [
                () => new GameInputBackend(),
                () => new XboxOneHidBackend(),
                () => new XInputFallbackBackend()
            ],
            PreferredTriggerRoute.XInputFallback =>
            [
                () => new XInputFallbackBackend()
            ],
            _ => // Auto: DS5 HID -> Xbox BT HID 0x03 -> Xbox USB/2.4G GIP GameInput -> XInput fallback
            [
                () => new DualSenseHidBackend(),
                () => new XboxOneHidBackend(),
                () => new GameInputBackend(),
                () => new XInputFallbackBackend()
            ]
        };
    }
}
