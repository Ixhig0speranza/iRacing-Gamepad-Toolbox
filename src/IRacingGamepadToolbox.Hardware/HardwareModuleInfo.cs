namespace IRacingGamepadToolbox.Hardware;

/// <summary>
/// Hardware layer constants for public USB/Bluetooth VID/PID discovery and protocol endpoints.
/// Stage 3 implements DualSense USB/BT HID, DSX v3 UDP, Xbox One HID/GameInput, XInput, ViGEmBus, and HidHide.
/// </summary>
public static class HardwareModuleInfo
{
    public const ushort SonyVendorId = 0x054C;
    public const ushort DualSenseProductId = 0x0CE6;
    public const ushort DualSenseEdgeProductId = 0x0DF2;

    public const ushort MicrosoftVendorId = 0x045E;
    public const int DefaultDsxUdpPort = 6969;
}
