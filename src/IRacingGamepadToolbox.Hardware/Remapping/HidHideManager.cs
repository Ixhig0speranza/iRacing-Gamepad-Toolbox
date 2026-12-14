using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using IRacingGamepadToolbox.Hardware.Native;
using IRacingGamepadToolbox.Hardware.XboxOne;

namespace IRacingGamepadToolbox.Hardware.Remapping;

public sealed record HidHideStatus(
    bool IsInstalled,
    bool IsActive,
    bool SelfWhitelisted,
    IReadOnlyList<string> WhitelistedApps,
    IReadOnlyList<string> HiddenDeviceInstances,
    string Summary);

/// <summary>
/// Tracks device instances temporarily hidden by this app session so they are ALWAYS cleanly
/// restored when virtual remapping is turned off or the application exits.
/// </summary>
public sealed class HidHideAutoCloakState
{
    public bool WasPreviouslyActive { get; init; }
    public HashSet<string> AddedInstances { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Clean-room native Win32 DeviceIoControl client for the MIT-licensed HidHide filter driver (\\.\HidHide).
/// Supports automatic physical-controller cloaking when virtual remapping is active (so games like iRacing
/// can ONLY see our ViGEmBus virtual Xbox 360 controller) and guaranteed automatic restore on exit/disable.
/// </summary>
public static class HidHideManager
{
    private const string ControlDevicePath = @"\\.\HidHide";
    private const uint IoctlGetWhitelist = 0x80016000;
    private const uint IoctlSetWhitelist = 0x80016004;
    private const uint IoctlGetBlacklist = 0x80016008;
    private const uint IoctlSetBlacklist = 0x8001600C;
    private const uint IoctlGetActive = 0x80016010;
    private const uint IoctlSetActive = 0x80016014;
    private const uint IoctlGetWhitelistInverse = 0x80016018;
    private const uint IoctlSetWhitelistInverse = 0x8001601C;

    private static readonly Guid XboxGipInterfaceGuid = new("020BC73C-0DCA-4EE3-96D5-AB006ADA5938");
    private const ushort VirtualXbox360ProductId = 0x028E;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string lpDeviceName, char[] lpTargetPath, uint ucchMax);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint pdnParent, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_IDW(uint dnDevInst, char[] buffer, int bufferLen, uint ulFlags);

    public static HidHideStatus QueryStatus()
    {
        using var handle = Win32Hid.OpenDevice(ControlDevicePath, read: true, write: false);
        if (handle.IsInvalid)
        {
            return new HidHideStatus(
                IsInstalled: false,
                IsActive: false,
                SelfWhitelisted: false,
                WhitelistedApps: [],
                HiddenDeviceInstances: [],
                Summary: "未检测到 HidHide 驱动 · 仅力反馈模式无需安装，启用虚拟重映射建议安装以隐藏物理手柄防双重输入");
        }

        bool active = ReadBoolIoctl(handle, IoctlGetActive);
        var whitelist = ReadMultiSzIoctl(handle, IoctlGetWhitelist);
        var blacklist = ReadMultiSzIoctl(handle, IoctlGetBlacklist);

        string selfNtPath = GetCurrentProcessNtPath();
        bool selfWhitelisted = !string.IsNullOrEmpty(selfNtPath) &&
            whitelist.Any(p => string.Equals(p, selfNtPath, StringComparison.OrdinalIgnoreCase));

        string summary = !active
            ? "HidHide 已安装 · 当前未开启隐藏规则，开启虚拟重映射时会自动隐藏物理手柄"
            : selfWhitelisted
                ? $"HidHide 运行中 · 已隐藏 {blacklist.Length} 个物理设备接口，本程序已在白名单"
                : $"HidHide 运行中 · 已隐藏 {blacklist.Length} 个设备，但本程序尚未加入白名单";

        return new HidHideStatus(true, active, selfWhitelisted, whitelist, blacklist, summary);
    }

    /// <summary>
    /// Converts a Win32 SetupDi symbolic device path (e.g. \\?\hid#vid_045e&amp;pid_02ff&amp;ig_00#7&amp;...#{guid})
    /// into the canonical PnP Device Instance ID expected by HidHide (HID\VID_045E&amp;PID_02FF&amp;IG_00\7&amp;...).
    /// </summary>
    public static string DevicePathToInstanceId(string devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
            return string.Empty;

        string s = devicePath.Trim();
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
            s = s[4..];
        // CRITICAL: Use LastIndexOf("#{") — Bluetooth HID paths start with "hid#{00001124-...}_vid&..."
        // so IndexOf("#{") would truncate the entire Bluetooth DS5/Xbox Instance ID down to "HID"!
        int guidIdx = s.LastIndexOf("#{", StringComparison.Ordinal);
        if (guidIdx > 0)
            s = s[..guidIdx];

        return s.Replace('#', '\\').ToUpperInvariant();
    }

    /// <summary>
    /// Discovers currently connected physical controller PnP Device Instance IDs (Xbox One/GIP 02FF + parent USB GIP,
    /// Xbox Bluetooth HID, DualSense/Edge HID) while strictly excluding ViGEmBus virtual Xbox 360 (PID 0x028E).
    /// </summary>
    public static List<string> DiscoverPhysicalControllerInstanceIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dev in Win32Hid.EnumerateHidDevices())
        {
            // NEVER hide our own ViGEmBus virtual Xbox 360 controller!
            if (dev.VendorId == HardwareModuleInfo.MicrosoftVendorId && dev.ProductId == VirtualXbox360ProductId)
                continue;

            bool isPhysicalDualSense = (dev.VendorId == HardwareModuleInfo.SonyVendorId
                && dev.ProductId is HardwareModuleInfo.DualSenseProductId or HardwareModuleInfo.DualSenseEdgeProductId)
                || dev.DevicePath.Contains("VID_054C&PID_0CE6", StringComparison.OrdinalIgnoreCase)
                || dev.DevicePath.Contains("VID_054C&PID_0DF2", StringComparison.OrdinalIgnoreCase)
                || dev.DevicePath.Contains("VID&0002054C_PID&0CE6", StringComparison.OrdinalIgnoreCase)
                || dev.DevicePath.Contains("VID&0002054C_PID&0DF2", StringComparison.OrdinalIgnoreCase);

            bool isXboxGipChildHid = dev.VendorId == HardwareModuleInfo.MicrosoftVendorId
                && dev.ProductId == XboxOneProtocol.MicrosoftXboxGipHidProductId;

            bool isXboxNativeHid = dev.VendorId == HardwareModuleInfo.MicrosoftVendorId
                && XboxOneProtocol.KnownProductIds.Contains(dev.ProductId);

            bool isThirdPartyXboxGamepad = dev.UsagePage == XboxOneProtocol.HidUsagePageGenericDesktop
                && dev.Usage is XboxOneProtocol.HidUsageGamepad or XboxOneProtocol.HidUsageJoystick
                && XboxOneProtocol.KnownThirdPartyXboxVendorIds.Contains(dev.VendorId);

            if (isPhysicalDualSense || isXboxGipChildHid || isXboxNativeHid || isThirdPartyXboxGamepad)
            {
                string id = DevicePathToInstanceId(dev.DevicePath);
                if (!string.IsNullOrWhiteSpace(id))
                {
                    ids.Add(id);

                    // Match official Nefarius HidHideClient behavior: ALSO hide the parent HIDClass base container
                    // (e.g. USB\VID_054C&PID_0CE6&MI_03\... or BTHENUM\{00001124-...}_VID&0002054C_PID&0CE6\...)
                    // so DirectInput / RawInput / legacy HID callers cannot see the physical DualSense through its parent node!
                    string parentId = TryGetParentInstanceId(id);
                    if (IsSafeControllerParentContainerId(parentId))
                        ids.Add(parentId);
                }
            }
        }

        // Also include parent USB XboxGIP device instances (dc1-controller / xboxgip) so games & XInput cannot
        // bypass the HID child cloak through the Xbox Peripherals class!
        foreach (string gipPath in Win32Hid.EnumerateDeviceInterfacePaths(XboxGipInterfaceGuid))
        {
            string id = DevicePathToInstanceId(gipPath);
            if (!string.IsNullOrWhiteSpace(id) &&
                !id.Contains("PID_028E", StringComparison.OrdinalIgnoreCase))
            {
                ids.Add(id);
            }
        }

        return ids.ToList();
    }

    /// <summary>
    /// Ensures this executable is whitelisted in HidHide (with non-inverse whitelist mode), adds all currently
    /// connected physical controller instances to HidHide's blacklist, and activates global device hiding.
    /// Safe to call repeatedly (e.g. on controller hotplug).
    /// </summary>
    public static bool TryEnsureAutoCloak(ref HidHideAutoCloakState? state, out int cloakedCount, out string message)
    {
        cloakedCount = 0;
        string selfNtPath = GetCurrentProcessNtPath();
        if (string.IsNullOrEmpty(selfNtPath))
        {
            message = "无法解析当前程序的 NT 路径，跳过自动隐藏";
            return false;
        }

        using var handle = Win32Hid.OpenDevice(ControlDevicePath, read: true, write: true);
        if (handle.IsInvalid)
        {
            message = "未检测到 HidHide 或无访问权限，无法自动隐藏物理手柄";
            return false;
        }

        // Step 1: ALWAYS add self to whitelist & ensure standard (non-inverse) whitelist mode FIRST!
        // Never hide any device unless self-whitelisting succeeds, so we never blind ourselves.
        var whitelist = ReadMultiSzIoctl(handle, IoctlGetWhitelist).ToList();
        if (!whitelist.Any(p => string.Equals(p, selfNtPath, StringComparison.OrdinalIgnoreCase)))
        {
            whitelist.Add(selfNtPath);
            if (!WriteMultiSzIoctl(handle, IoctlSetWhitelist, whitelist))
            {
                message = $"写入 HidHide 白名单失败 (Win32={Marshal.GetLastWin32Error()})";
                return false;
            }
        }

        bool isInverse = ReadBoolIoctl(handle, IoctlGetWhitelistInverse);
        if (isInverse)
            WriteBoolIoctl(handle, IoctlSetWhitelistInverse, false);

        // Step 2: Discover physical controller instances (strictly excluding virtual X360 PID 0x028E)
        var physicalIds = DiscoverPhysicalControllerInstanceIds();
        if (physicalIds.Count == 0)
        {
            message = "当前未发现可隐藏的物理手柄接口";
            return false;
        }

        bool wasActive = ReadBoolIoctl(handle, IoctlGetActive);
        state ??= new HidHideAutoCloakState { WasPreviouslyActive = wasActive };

        var blacklist = ReadMultiSzIoctl(handle, IoctlGetBlacklist).ToList();
        bool blacklistChanged = false;
        foreach (string id in physicalIds)
        {
            if (!blacklist.Any(existing => string.Equals(existing, id, StringComparison.OrdinalIgnoreCase)))
            {
                blacklist.Add(id);
                state.AddedInstances.Add(id);
                blacklistChanged = true;
            }
        }

        if (blacklistChanged && !WriteMultiSzIoctl(handle, IoctlSetBlacklist, blacklist))
        {
            message = $"写入 HidHide 物理手柄隐藏列表失败 (Win32={Marshal.GetLastWin32Error()})";
            return false;
        }

        if (!wasActive && !WriteBoolIoctl(handle, IoctlSetActive, true))
        {
            message = $"启用 HidHide 隐藏开关失败 (Win32={Marshal.GetLastWin32Error()})";
            return false;
        }

        cloakedCount = physicalIds.Count;
        message = $"已通过 HidHide 自动隐藏 {cloakedCount} 个物理手柄接口，游戏仅可见虚拟 Xbox 360";
        return true;
    }

    /// <summary>
    /// Cleanly removes all device instances temporarily hidden during this session and restores HidHide's
    /// previous active state so physical controllers are immediately visible again in Windows &amp; other games.
    /// </summary>
    public static bool TryRestoreAutoCloak(ref HidHideAutoCloakState? state, out string message)
    {
        var current = state;
        state = null;
        if (current is null)
        {
            message = string.Empty;
            return true;
        }

        using var handle = Win32Hid.OpenDevice(ControlDevicePath, read: true, write: true);
        if (handle.IsInvalid)
        {
            message = "无法打开 HidHide 控制设备以恢复状态";
            return false;
        }

        var blacklist = ReadMultiSzIoctl(handle, IoctlGetBlacklist).ToList();
        int removed = blacklist.RemoveAll(id => current.AddedInstances.Contains(id));
        if (removed > 0)
            WriteMultiSzIoctl(handle, IoctlSetBlacklist, blacklist);

        if (blacklist.Count == 0 && (!current.WasPreviouslyActive || removed > 0))
            WriteBoolIoctl(handle, IoctlSetActive, false);

        message = $"已自动解除 HidHide 物理手柄隐藏（恢复 {removed} 个接口）";
        return true;
    }

    public static bool IsSafeControllerParentContainerId(string? parentId)
    {
        if (string.IsNullOrWhiteSpace(parentId))
            return false;

        // Never hide our virtual Xbox 360 (PID 0x028E), generic hubs, or DualSense USB audio interfaces (MI_00)
        if (parentId.Contains("PID_028E", StringComparison.OrdinalIgnoreCase) ||
            parentId.Contains("ROOT_HUB", StringComparison.OrdinalIgnoreCase) ||
            parentId.Contains("&MI_00", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // DualSense / DualSense Edge USB HID interface parent (USB\VID_054C&PID_0CE6&MI_03\...)
        if (parentId.StartsWith(@"USB\VID_054C&PID_0CE6&MI_", StringComparison.OrdinalIgnoreCase) ||
            parentId.StartsWith(@"USB\VID_054C&PID_0DF2&MI_", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Bluetooth HID parent device for DualSense or Xbox controllers (BTHENUM\{00001124-...}_VID&...)
        if (parentId.StartsWith(@"BTHENUM\{00001124-", StringComparison.OrdinalIgnoreCase) &&
            (parentId.Contains("054C", StringComparison.OrdinalIgnoreCase) ||
             parentId.Contains("045E", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static string TryGetParentInstanceId(string childInstanceId)
    {
        try
        {
            if (CM_Locate_DevNodeW(out uint devInst, childInstanceId, 0) != 0)
                return string.Empty;
            if (CM_Get_Parent(out uint parentInst, devInst, 0) != 0)
                return string.Empty;

            char[] buf = new char[512];
            if (CM_Get_Device_IDW(parentInst, buf, buf.Length, 0) != 0)
                return string.Empty;

            int nul = Array.IndexOf(buf, '\0');
            string text = nul >= 0 ? new string(buf, 0, nul) : new string(buf);
            return text.Trim().ToUpperInvariant();
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Emergency one-click manual unhide for users whose controller was left hidden in HidHide.
    /// Clears blacklisted physical controller entries and turns off HidHide global hiding.
    /// </summary>
    public static bool TryForceUnhideAll(out string message)
    {
        using var handle = Win32Hid.OpenDevice(ControlDevicePath, read: true, write: true);
        if (handle.IsInvalid)
        {
            message = "未检测到 HidHide 驱动或无法打开控制设备。";
            return false;
        }

        bool okList = WriteMultiSzIoctl(handle, IoctlSetBlacklist, []);
        bool okActive = WriteBoolIoctl(handle, IoctlSetActive, false);
        message = okList && okActive
            ? "已清空 HidHide 隐藏列表并关闭隐藏开关，物理手柄已恢复全局可见。"
            : $"恢复 HidHide 失败 (Win32={Marshal.GetLastWin32Error()})";
        return okList && okActive;
    }

    public static bool TryAddSelfToWhitelist(out string message)
    {
        string selfNtPath = GetCurrentProcessNtPath();
        if (string.IsNullOrEmpty(selfNtPath))
        {
            message = "无法解析当前程序的 NT 设备路径。";
            return false;
        }

        using var handle = Win32Hid.OpenDevice(ControlDevicePath, read: true, write: true);
        if (handle.IsInvalid)
        {
            message = "无法打开 \\\\.\\HidHide 控制设备（请确认已安装 HidHide）。";
            return false;
        }

        var list = ReadMultiSzIoctl(handle, IoctlGetWhitelist).ToList();
        if (list.Any(p => string.Equals(p, selfNtPath, StringComparison.OrdinalIgnoreCase)))
        {
            message = "本程序已在 HidHide 白名单中，无需重复添加。";
            return true;
        }

        list.Add(selfNtPath);
        bool ok = WriteMultiSzIoctl(handle, IoctlSetWhitelist, list);
        message = ok
            ? "已成功将 iRacing 手柄工具箱 加入 HidHide 白名单。"
            : $"写入 HidHide 白名单失败 (Win32={Marshal.GetLastWin32Error()})";
        return ok;
    }

    public static string GetCurrentProcessNtPath()
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe) || exe.Length < 3 || exe[1] != ':')
            return string.Empty;

        string drive = exe[..2];
        char[] target = new char[512];
        uint len = QueryDosDeviceW(drive, target, (uint)target.Length);
        if (len == 0)
            return string.Empty;

        string devicePrefix = new string(target, 0, Array.IndexOf(target, '\0') is int idx and >= 0 ? idx : (int)len);
        return devicePrefix + exe[2..];
    }

    private static bool ReadBoolIoctl(SafeFileHandle handle, uint code)
    {
        IntPtr buf = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(buf, 0);
            if (!Win32Hid.SendDeviceIoControl(handle, code, IntPtr.Zero, 0, buf, 1, out uint ret) || ret == 0)
                return false;
            return Marshal.ReadByte(buf) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static bool WriteBoolIoctl(SafeFileHandle handle, uint code, bool value)
    {
        IntPtr buf = Marshal.AllocHGlobal(1);
        try
        {
            Marshal.WriteByte(buf, value ? (byte)1 : (byte)0);
            return Win32Hid.SendDeviceIoControl(handle, code, buf, 1, IntPtr.Zero, 0, out _);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static string[] ReadMultiSzIoctl(SafeFileHandle handle, uint code)
    {
        Win32Hid.SendDeviceIoControl(handle, code, IntPtr.Zero, 0, IntPtr.Zero, 0, out uint needed);
        if (needed <= 2 || needed > 1024 * 1024)
            return [];

        IntPtr buf = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!Win32Hid.SendDeviceIoControl(handle, code, IntPtr.Zero, 0, buf, needed, out uint actual) || actual <= 2)
                return [];

            byte[] raw = new byte[actual];
            Marshal.Copy(buf, raw, 0, (int)actual);
            string all = Encoding.Unicode.GetString(raw);
            return all.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static bool WriteMultiSzIoctl(SafeFileHandle handle, uint code, IEnumerable<string> items)
    {
        byte[] encoded = EncodeMultiSz(items);
        IntPtr buf = Marshal.AllocHGlobal(encoded.Length);
        try
        {
            Marshal.Copy(encoded, 0, buf, encoded.Length);
            return Win32Hid.SendDeviceIoControl(handle, code, buf, (uint)encoded.Length, IntPtr.Zero, 0, out _);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static byte[] EncodeMultiSz(IEnumerable<string> items)
    {
        var sb = new StringBuilder();
        foreach (string item in items)
        {
            if (!string.IsNullOrWhiteSpace(item))
            {
                sb.Append(item);
                sb.Append('\0');
            }
        }
        sb.Append('\0');
        return Encoding.Unicode.GetBytes(sb.ToString());
    }
}
