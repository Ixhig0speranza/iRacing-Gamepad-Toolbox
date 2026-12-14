using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace IRacingGamepadToolbox.Hardware.Native;

public sealed record HidDeviceInfo(
    string DevicePath,
    ushort VendorId,
    ushort ProductId,
    bool IsBluetooth,
    string ProductName,
    int InputReportByteLength,
    int OutputReportByteLength,
    int FeatureReportByteLength,
    ushort UsagePage = 0,
    ushort Usage = 0);

/// <summary>
/// Clean-room Win32 SetupAPI / HID / Kernel32 P/Invoke utilities for direct controller I/O.
/// </summary>
public static class Win32Hid
{
    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;
    public const uint FileShareRead = 0x00000001;
    public const uint FileShareWrite = 0x00000002;
    public const uint OpenExisting = 3;
    public const uint FileAttributeNormal = 0x00000080;
    public const uint FileFlagOverlapped = 0x40000000;

    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public int CbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HiddAttributes
    {
        public int Size;
        public ushort VendorId;
        public ushort ProductId;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidpCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll", SetLastError = true)]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HiddAttributes attributes);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetProductString(SafeFileHandle hidDeviceObject, byte[] buffer, int bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps capabilities);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_SetOutputReport(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    public static bool GetFeatureReport(SafeFileHandle handle, byte[] buffer) =>
        HidD_GetFeature(handle, buffer, buffer.Length);

    public static bool SetOutputReport(SafeFileHandle handle, byte[] buffer) =>
        HidD_SetOutputReport(handle, buffer, buffer.Length);

    public static bool WriteBytes(SafeFileHandle handle, byte[] buffer, out uint written) =>
        WriteFile(handle, buffer, (uint)buffer.Length, out written, IntPtr.Zero);

    public static bool ReadBytes(SafeFileHandle handle, byte[] buffer, out uint read) =>
        ReadFile(handle, buffer, (uint)buffer.Length, out read, IntPtr.Zero);

    public static bool SendDeviceIoControl(SafeFileHandle handle, uint code, IntPtr inBuf, uint inSize, IntPtr outBuf, uint outSize, out uint bytesReturned) =>
        DeviceIoControl(handle, code, inBuf, inSize, outBuf, outSize, out bytesReturned, IntPtr.Zero);

    public static uint BeginHighResTimer(uint periodMs = 1) => timeBeginPeriod(periodMs);
    public static uint EndHighResTimer(uint periodMs = 1) => timeEndPeriod(periodMs);

    public static List<string> EnumerateDeviceInterfacePaths(Guid interfaceGuid)
    {
        var paths = new List<string>();
        IntPtr devInfo = SetupDiGetClassDevs(ref interfaceGuid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1))
            return paths;

        try
        {
            var ifData = new SpDeviceInterfaceData { CbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
            for (uint index = 0; SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref interfaceGuid, index, ref ifData); index++)
            {
                SetupDiGetDeviceInterfaceDetail(devInfo, ref ifData, IntPtr.Zero, 0, out uint requiredSize, IntPtr.Zero);
                if (requiredSize == 0)
                    continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetail(devInfo, ref ifData, detailBuf, requiredSize, out _, IntPtr.Zero))
                    {
                        string? path = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4));
                        if (!string.IsNullOrWhiteSpace(path))
                            paths.Add(path);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }

        return paths;
    }

    public static List<HidDeviceInfo> EnumerateHidDevices(ushort? vendorFilter = null, IReadOnlyCollection<ushort>? productFilter = null)
    {
        HidD_GetHidGuid(out Guid hidGuid);
        var paths = EnumerateDeviceInterfacePaths(hidGuid);
        var results = new List<HidDeviceInfo>();

        foreach (string path in paths)
        {
            using var handle = CreateFile(path, 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, FileAttributeNormal, IntPtr.Zero);
            if (handle.IsInvalid)
                continue;

            var attrs = new HiddAttributes { Size = Marshal.SizeOf<HiddAttributes>() };
            if (!HidD_GetAttributes(handle, ref attrs))
                continue;

            if (vendorFilter.HasValue && attrs.VendorId != vendorFilter.Value)
                continue;

            if (productFilter is { Count: > 0 } && !productFilter.Contains(attrs.ProductId))
                continue;

            int inLen = 0, outLen = 0, featLen = 0;
            ushort usagePage = 0, usage = 0;
            if (HidD_GetPreparsedData(handle, out IntPtr preparsed))
            {
                try
                {
                    if (HidP_GetCaps(preparsed, out HidpCaps caps) >= 0)
                    {
                        inLen = caps.InputReportByteLength;
                        outLen = caps.OutputReportByteLength;
                        featLen = caps.FeatureReportByteLength;
                        usagePage = caps.UsagePage;
                        usage = caps.Usage;
                    }
                }
                finally
                {
                    HidD_FreePreparsedData(preparsed);
                }
            }

            string productName = ReadProductString(handle);
            bool isBtPath = path.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase)
                            || path.Contains("00001124", StringComparison.OrdinalIgnoreCase)
                            || path.Contains("BTHLEDEVICE", StringComparison.OrdinalIgnoreCase);
            bool isUsbPath = !isBtPath
                             && path.Contains("vid_", StringComparison.OrdinalIgnoreCase)
                             && path.Contains("&pid_", StringComparison.OrdinalIgnoreCase);
            bool isBt = isBtPath || (!isUsbPath && outLen >= 78);

            results.Add(new HidDeviceInfo(path, attrs.VendorId, attrs.ProductId, isBt, productName, inLen, outLen, featLen, usagePage, usage));
        }

        return results;
    }

    public static SafeFileHandle OpenDevice(string devicePath, bool read, bool write)
    {
        uint access = (read ? GenericRead : 0u) | (write ? GenericWrite : 0u);
        return CreateFile(devicePath, access, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, FileAttributeNormal, IntPtr.Zero);
    }

    public static SafeFileHandle OpenDeviceOverlapped(string devicePath, bool read, bool write)
    {
        uint access = (read ? GenericRead : 0u) | (write ? GenericWrite : 0u);
        return CreateFile(devicePath, access, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, FileAttributeNormal | FileFlagOverlapped, IntPtr.Zero);
    }

    private static string ReadProductString(SafeFileHandle handle)
    {
        byte[] buf = new byte[256];
        if (!HidD_GetProductString(handle, buf, buf.Length))
            return string.Empty;

        string text = Encoding.Unicode.GetString(buf);
        int zero = text.IndexOf('\0');
        return zero >= 0 ? text[..zero].Trim() : text.Trim();
    }
}
