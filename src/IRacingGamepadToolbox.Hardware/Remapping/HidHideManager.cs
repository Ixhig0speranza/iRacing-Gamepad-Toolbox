using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using IRacingGamepadToolbox.Hardware.Native;

namespace IRacingGamepadToolbox.Hardware.Remapping;

public sealed record HidHideStatus(
    bool IsInstalled,
    bool IsActive,
    bool SelfWhitelisted,
    IReadOnlyList<string> WhitelistedApps,
    IReadOnlyList<string> HiddenDeviceInstances,
    string Summary);

/// <summary>
/// Clean-room native Win32 DeviceIoControl client for the MIT-licensed HidHide filter driver (\\.\HidHide).
/// Detects whether HidHide is installed/active and can check or add IRacingGamepadToolbox.exe to the whitelist.
/// </summary>
public static class HidHideManager
{
    private const string ControlDevicePath = @"\\.\HidHide";
    private const uint IoctlGetWhitelist = 0x80016000;
    private const uint IoctlSetWhitelist = 0x80016004;
    private const uint IoctlGetBlacklist = 0x80016008;
    private const uint IoctlGetActive = 0x80016010;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string lpDeviceName, char[] lpTargetPath, uint ucchMax);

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
            ? "HidHide 已安装（当前未开启隐藏规则）"
            : selfWhitelisted
                ? $"HidHide 运行中（已隐藏 {blacklist.Length} 个设备，本程序已在白名单 ✅）"
                : $"HidHide 运行中（已隐藏 {blacklist.Length} 个设备，本程序尚未加入白名单 ⚠️）";

        return new HidHideStatus(true, active, selfWhitelisted, whitelist, blacklist, summary);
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
        byte[] encoded = EncodeMultiSz(list);
        IntPtr buf = Marshal.AllocHGlobal(encoded.Length);
        try
        {
            Marshal.Copy(encoded, 0, buf, encoded.Length);
            bool ok = Win32Hid.SendDeviceIoControl(handle, IoctlSetWhitelist, buf, (uint)encoded.Length, IntPtr.Zero, 0, out _);
            message = ok
                ? "已成功将 iRacing 手柄工具箱 加入 HidHide 白名单 ✅"
                : $"写入 HidHide 白名单失败 (Win32={Marshal.GetLastWin32Error()})";
            return ok;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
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
