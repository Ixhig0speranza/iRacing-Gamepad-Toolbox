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
            "iracing-native" => "Default",
            "forward-rim-steer" => "Forward-Rim Steer",
            "lmu-style" => "LMU",
            "forza-motorsport" => "Forza Motorsport",
            "gt3-abs" => "GT3 / ABS",
            "formula-no-abs" => "Formula / No-ABS",
            "oval-nascar" => "Oval / NASCAR",
            "pure-vibration-light" => "Pure Vibration Light",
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
            "forza-motorsport" => "Responsive motorsport curve with crisp grip-limit and trigger impulse feedback inspired by Forza Motorsport.",
            "gt3-abs" => "Tuned for GT3 / GTE / LMP cars with native ABS brake pulses, TC cut alerts, and sharp left/right tire slip cues.",
            "formula-no-abs" => "Tuned for Formula and non-ABS open-wheelers with early lockup chatter, wheelspin alerts, and punchy suspension impacts.",
            "oval-nascar" => "Tuned for high-speed ovals with smooth steering stability, tire scrub, and right-side load feedback.",
            "pure-vibration-light" => "Disables DS5 mechanical trigger damping while preserving crisp ABS, TC, shift, and body rumble vibrations.",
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
        if (!IsEnglish)
            return string.IsNullOrWhiteSpace(caps.CapabilityNote)
                ? "连接 DS5 或 XBOX 手柄后将自动识别硬件能力，并自动切换对应的力反馈参数。"
                : caps.CapabilityNote;

        if (!connected)
            return "Connect a DS5 or Xbox controller to detect hardware capabilities and auto-select matching haptic parameters.";

        return caps.Family switch
        {
            ControllerFamily.DualSense =>
                "DS5 native HID direct link: dual voice-coil grips, adaptive trigger damping, and variable-frequency trigger vibration in fullscreen background.",
            ControllerFamily.XboxOne => caps.Transport == ControllerTransport.GameInput
                ? "Xbox One 4-motor via GameInput fallback. Use native HID 0x03 for guaranteed background trigger rumble while iRacing is fullscreen."
                : "Xbox One native HID 0x03 4-motor direct link (wired / 2.4G / Bluetooth) with background-safe LT/RT impulse trigger vibration.",
            ControllerFamily.GenericXInput =>
                "Generic XInput supports dual left/right grip motors without independent trigger rumble motors.",
            _ => "Connect a DS5 or Xbox controller to detect hardware capabilities and auto-select matching haptic parameters."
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
