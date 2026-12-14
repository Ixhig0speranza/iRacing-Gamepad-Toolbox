using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Hardware.DualSense;
using IRacingGamepadToolbox.Hardware.Native;
using IRacingGamepadToolbox.Hardware.XboxOne;

namespace IRacingGamepadToolbox.Hardware;

/// <summary>
/// Discovers and routes to the best available controller backend across the 3 unified native routes:
///   - DS5 (DualSense USB/Bluetooth native HID)
///   - Xbox One (Unified wired/2.4G/Bluetooth HID 0x03 4-motor -> GameInput -> XInput fallback)
///   - 通用Xinput (2-motor body rumble fallback)
/// </summary>
public static class BackendRouter
{
    public static IHapticBackend? ConnectBest(AppSettings settings, Func<int>? excludedXInputSlotProvider = null)
    {
        var candidates = BuildCandidates(settings, excludedXInputSlotProvider);
        foreach (var factory in candidates)
        {
            IHapticBackend backend = factory();
            if (backend.TryConnect())
                return backend;
            backend.Dispose();
        }

        return null;
    }

    public static IPhysicalInputReader? OpenBestPhysicalReader(
        bool allowRawHid,
        int excludedXInputSlot = -1,
        ControllerFamily preferredFamily = ControllerFamily.Unknown)
    {
        bool preferDs5 = allowRawHid && preferredFamily != ControllerFamily.XboxOne && preferredFamily != ControllerFamily.GenericXInput;
        if (preferDs5)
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

        // Fallback to DualSense HID if Xbox/XInput wasn't present even when preferredFamily was Xbox
        if (allowRawHid && !preferDs5)
        {
            var ds5Fallback = new DualSenseInputReader();
            if (ds5Fallback.TryOpen())
                return ds5Fallback;
            ds5Fallback.Dispose();
        }

        return null;
    }

    private static List<Func<IHapticBackend>> BuildCandidates(AppSettings settings, Func<int>? excludedXInputSlotProvider)
    {
        return settings.TriggerRoute switch
        {
            PreferredTriggerRoute.DualSenseNativeHid =>
            [
                () => new DualSenseHidBackend(usbOnly: false, enableUsbAudioHaptics: settings.EnableUsbHdHaptics),
                () => new XInputFallbackBackend(excludedXInputSlotProvider)
            ],
            PreferredTriggerRoute.DsxUdp =>
            [
                () => new DsxUdpBackend(settings.DsxHost, settings.DsxPort, settings.DsxControllerIndex, excludedXInputSlotProvider, requireServerResponse: false)
            ],
            // Unified Xbox One 4-Motor Route: wired / 2.4G / Bluetooth HID 0x03 -> GameInput -> XInput fallback
            PreferredTriggerRoute.XboxOneNative =>
            [
                () => new XboxOneHidBackend(),
                () => new GameInputBackend(),
                () => new XInputFallbackBackend(excludedXInputSlotProvider)
            ],
            PreferredTriggerRoute.XInputFallback =>
            [
                () => new XInputFallbackBackend(excludedXInputSlotProvider)
            ],
            _ => // Auto: DS5 USB Wired -> DS5 Wireless (DSX UDP if active) -> DS5 BT HID -> Xbox One HID 0x03 -> GameInput -> Generic XInput
            [
                () => new DualSenseHidBackend(usbOnly: true, enableUsbAudioHaptics: settings.EnableUsbHdHaptics),
                () => new DsxUdpBackend(settings.DsxHost, settings.DsxPort, settings.DsxControllerIndex, excludedXInputSlotProvider, requireServerResponse: true),
                () => new DualSenseHidBackend(usbOnly: false, enableUsbAudioHaptics: settings.EnableUsbHdHaptics),
                () => new XboxOneHidBackend(),
                () => new GameInputBackend(),
                () => new XInputFallbackBackend(excludedXInputSlotProvider)
            ]
        };
    }
}
