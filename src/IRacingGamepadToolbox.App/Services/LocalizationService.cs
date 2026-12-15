using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.App.Services;

/// <summary>
/// Lightweight zero-dependency bilingual (zh-CN / en-US) localization service supporting instant live UI switching.
/// </summary>
public static class Loc
{
    public const string ZhCn = "zh-CN";
    public const string EnUs = "en-US";

    public static bool IsEnglish { get; private set; }
    public static string CurrentCode => IsEnglish ? EnUs : ZhCn;

    public static event Action? LanguageChanged;

    public static void SetLanguage(string? languageCode, bool notify = true)
    {
        bool nextEn = !string.IsNullOrWhiteSpace(languageCode)
            && languageCode.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase);

        bool changed = nextEn != IsEnglish;
        IsEnglish = nextEn;

        if (changed && notify)
            LanguageChanged?.Invoke();
    }

    public static string T(string zh, string en) => IsEnglish ? en : zh;

    public static string PresetName(AppProfile profile)
    {
        if (!IsEnglish)
            return profile.Name;

        return profile.Id switch
        {
            "iracing-native" => "Default Preset",
            "dse-soft-linear" => "Soft Linear Preset",
            "forward-rim-steer" => "Forward-Rim Preset",
            "lmu-style" => "LMU Preset",
            "forza8-style" => "Forza 8 Preset",
            "gt3-abs" => "GT3 Preset",
            "formula-noabs" => "Formula Preset",
            "oval-nascar" => "NASCAR Preset",
            _ => profile.Name
        };
    }

    public static string PresetDescription(AppProfile profile)
    {
        if (!IsEnglish)
            return string.IsNullOrWhiteSpace(profile.Description) ? "自定义预设" : profile.Description;

        return profile.Id switch
        {
            "iracing-native" => "1:1 linear steering, zero speed attenuation, and balanced 100% native FFB for calibration or custom tuning.",
            "dse-soft-linear" => "Gentle endurance-friendly haptics with ultra-light trigger damping so linear trail-braking and partial-throttle modulation stay completely effortless.",
            "forward-rim-steer" => "7-point PCHIP curve with axial deadzone designed for pushing the stick forward and sweeping along the upper rim.",
            "lmu-style" => "Progressive steering response with high-speed attenuation and strong tire-limit cues inspired by Le Mans Ultimate.",
            "forza8-style" => "Responsive motorsport curve with crisp grip-limit and trigger impulse feedback inspired by Forza Motorsport.",
            "gt3-abs" => "Tuned for GT3 / GT4 / MX-5 cars with native ABS brake pulses, TC cut alerts, and sharp left/right tire slip cues.",
            "formula-noabs" => "Tuned for Formula and non-ABS open-wheelers with early lockup chatter, wheelspin alerts, and punchy suspension impacts.",
            "oval-nascar" => "Tuned for high-speed ovals with smooth steering stability, tire scrub, and right-side load feedback.",
            _ => string.IsNullOrWhiteSpace(profile.Description) ? "Custom profile" : profile.Description
        };
    }

    public static string FormatBackendName(string rawName, HapticCapabilities caps, bool connected)
    {
        if (!connected)
            return T("未检测到手柄", "No Controller Detected");

        return caps.Family switch
        {
            ControllerFamily.DualSense when caps.Transport == ControllerTransport.DsxUdp =>
                T("检测到 DS5/DSE 无线连接", "DS5/DSE Wireless Connected"),
            ControllerFamily.DualSense =>
                T("检测到 DS5/DSE 有线连接", "DS5/DSE Wired Connected"),
            ControllerFamily.XboxOne =>
                T("检测到 XBOX 连接", "XBOX Connected"),
            ControllerFamily.GenericXInput =>
                T("检测到手柄连接", "Controller Connected"),
            _ => T("检测到手柄连接", "Controller Connected")
        };
    }

    public static (string ConnectionMode, string HapticsSupport) FormatConnectionDetails(HapticCapabilities caps, bool connected)
    {
        if (!connected)
        {
            return (
                T("等待接入 USB / 蓝牙 / 2.4G 或 DSX", "Waiting for USB / Bluetooth / 2.4G or DSX"),
                T("连接后自动识别握把、扳机与阻尼能力", "Auto-detects grips, triggers & damping on connect")
            );
        }

        return caps.Family switch
        {
            ControllerFamily.DualSense when caps.Transport == ControllerTransport.DsxUdp => (
                T("DSX 无线协同（UDP 协议）", "DSX Wireless (UDP)"),
                T("左右独立握把震动 + L2/R2 变频扳机振动与物理阻尼", "L/R independent grips + L2/R2 trigger rumble & damping")
            ),
            ControllerFamily.DualSense when caps.Transport == ControllerTransport.BluetoothHid => (
                T("DS5/DSE 蓝牙直连（原生 HID）", "DS5/DSE Bluetooth Direct (Native HID)"),
                T("左右独立双音圈震动 + L2/R2 变频扳机振动与物理阻尼", "L/R voice-coil grips + L2/R2 trigger rumble & damping")
            ),
            ControllerFamily.DualSense when caps.CapabilityNote.Contains("48kHz", StringComparison.OrdinalIgnoreCase) => (
                T("DS5/DSE USB 有线直连（48kHz HD 音频触觉 + HID）", "DS5/DSE USB Wired (48kHz HD Audio Haptics + HID)"),
                T("48kHz 双音圈高清纹理直驱 + L2/R2 变频扳机与物理阻尼", "48kHz HD voice-coil textures + L2/R2 trigger rumble & damping")
            ),
            ControllerFamily.DualSense => (
                T("DS5/DSE USB 有线直连（原生 HID 兜底）", "DS5/DSE USB Wired Direct (HID Fallback)"),
                T("左右独立双音圈震动 + L2/R2 变频扳机振动与物理阻尼", "L/R voice-coil grips + L2/R2 trigger rumble & damping")
            ),
            ControllerFamily.XboxOne => (
                T("Xbox 有线 / 2.4G / 蓝牙直连（原生四马达）", "Xbox Wired / 2.4G / Bluetooth (Native 4-Motor)"),
                T("左右独立握把震动 + LT/RT 独立扳机振动", "L/R independent grips + LT/RT impulse trigger rumble")
            ),
            ControllerFamily.GenericXInput => (
                T("通用 XInput 协议连接", "Generic XInput Connection"),
                T("左右独立握把双马达震动（无独立扳机马达）", "L/R independent dual grips (no trigger motors)")
            ),
            _ => (
                T("标准手柄连接", "Standard Controller"),
                T("机身左右握把震动", "Dual grip rumble")
            )
        };
    }

    public static string FormatInputReaderName(string rawName)
    {
        if (!IsEnglish)
            return string.IsNullOrWhiteSpace(rawName) ? "未绑定" : rawName;

        if (string.IsNullOrWhiteSpace(rawName) || rawName == "未绑定" || rawName == "未连接")
            return "Unbound";

        if (rawName.Contains("DualSense", StringComparison.OrdinalIgnoreCase))
        {
            if (rawName.Contains("蓝牙", StringComparison.OrdinalIgnoreCase))
                return "PS5 DualSense (Bluetooth HID)";
            if (rawName.Contains("USB", StringComparison.OrdinalIgnoreCase))
                return "PS5 DualSense (USB HID)";
            return "PS5 DualSense";
        }

        return rawName;
    }

    public static string FormatRemapperStatus(RuntimeSnapshot snap)
    {
        if (!IsEnglish)
        {
            if (snap.RemapperActive)
            {
                string slotInfo = snap.VirtualXInputSlot >= 0 ? $" · XInput #{snap.VirtualXInputSlot}" : string.Empty;
                string cloakInfo = snap.HidHidePhysicalCloaked ? $" · 已隐藏 {snap.HidHideCloakedCount} 个物理接口" : string.Empty;
                return $"运行中 · 虚拟 Xbox 360{slotInfo}{cloakInfo}";
            }
            return snap.RemapperStatusMessage;
        }

        if (snap.RemapperActive)
        {
            string slotInfo = snap.VirtualXInputSlot >= 0 ? $" · XInput #{snap.VirtualXInputSlot}" : string.Empty;
            string cloakInfo = snap.HidHidePhysicalCloaked ? $" · {snap.HidHideCloakedCount} hidden" : string.Empty;
            return $"Active · Virtual Xbox 360{slotInfo}{cloakInfo}";
        }

        if (!snap.ViGEmAvailable && snap.RemapperStatusMessage.Contains("ViGEmBus", StringComparison.OrdinalIgnoreCase))
            return "ViGEmBus driver not detected";

        return "Disabled · FFB Only";
    }
}
