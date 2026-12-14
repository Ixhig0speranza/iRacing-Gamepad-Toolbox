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
        if (!IsEnglish)
            return rawName;

        if (!connected)
            return "No compatible controller detected";

        if (caps.Family == ControllerFamily.DualSense)
        {
            if (caps.Transport == ControllerTransport.DsxUdp)
            {
                int lp = rawName.IndexOf('(');
                int rp = rawName.IndexOf(')');
                string ep = (lp >= 0 && rp > lp) ? rawName.Substring(lp + 1, rp - lp - 1) : "127.0.0.1:6969";
                return rawName.Contains("已连通", StringComparison.Ordinal)
                    ? $"DS5 Wireless · DSX ({ep}) · Connected"
                    : $"DS5 Wireless · DSX ({ep}) · Waiting for DSX";
            }

            string transport = caps.Transport == ControllerTransport.BluetoothHid ? "Bluetooth HID" : "USB HID";
            return rawName.Contains("Edge", StringComparison.OrdinalIgnoreCase)
                ? $"DualSense Edge · {transport}"
                : $"DualSense · {transport}";
        }

        if (caps.Family == ControllerFamily.XboxOne)
        {
            if (caps.Transport == ControllerTransport.GameInput)
                return "Xbox One 4-Motor · GameInput";
            return caps.Transport == ControllerTransport.BluetoothHid
                ? "Xbox One 4-Motor · Bluetooth HID 0x03"
                : "Xbox One 4-Motor · Native HID 0x03";
        }

        if (caps.Family == ControllerFamily.GenericXInput)
        {
            int idx = rawName.IndexOf('#');
            return idx >= 0
                ? $"Generic XInput · Slot {rawName[idx..]}"
                : "Generic XInput Controller";
        }

        return rawName;
    }

    public static string FormatCapabilityNote(HapticCapabilities caps, bool connected)
    {
        if (!connected)
        {
            return T(
                "连接方式：未检测到手柄 · 支持振动：连接后自动识别机身震动、扳机振动与物理阻尼",
                "Connection: Not detected · Haptics: Auto-detects grip rumble, trigger vibration & damping upon connection");
        }

        return caps.Family switch
        {
            ControllerFamily.DualSense when caps.Transport == ControllerTransport.DsxUdp => T(
                "连接方式：DSX 无线协同（UDP 6969） · 支持振动：机身双马达左右独立震动 + L2/R2 变频扳机振动与物理阻尼",
                "Connection: DSX Wireless (UDP 6969) · Haptics: Independent L/R grip rumble + L2/R2 variable trigger vibration & damping"),
            ControllerFamily.DualSense when caps.Transport == ControllerTransport.BluetoothHid => T(
                "连接方式：蓝牙 HID 直连 · 支持振动：机身双音圈左右独立震动 + L2/R2 变频扳机振动与物理阻尼",
                "Connection: Bluetooth HID Direct · Haptics: Independent L/R voice-coil grips + L2/R2 variable trigger vibration & damping"),
            ControllerFamily.DualSense => T(
                "连接方式：USB 有线直连 · 支持振动：机身双音圈左右独立震动 + L2/R2 变频扳机振动与物理阻尼",
                "Connection: USB Wired Direct · Haptics: Independent L/R voice-coil grips + L2/R2 variable trigger vibration & damping"),
            ControllerFamily.XboxOne => T(
                "连接方式：有线 / 2.4G / 蓝牙直连 · 支持振动：机身双马达左右独立震动 + LT/RT 独立扳机振动",
                "Connection: Wired / 2.4G / Bluetooth · Haptics: Independent L/R grip rumble + LT/RT impulse trigger vibration"),
            ControllerFamily.GenericXInput => T(
                "连接方式：通用 XInput 协议 · 支持振动：机身双马达左右独立震动（无独立扳机马达）",
                "Connection: Generic XInput · Haptics: Independent L/R grip rumble (no independent trigger motors)"),
            _ => T(
                "连接方式：未检测到手柄 · 支持振动：连接后自动识别机身震动、扳机振动与物理阻尼",
                "Connection: Not detected · Haptics: Auto-detects grip rumble, trigger vibration & damping upon connection")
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
