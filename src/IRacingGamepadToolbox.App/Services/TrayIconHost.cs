using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace IRacingGamepadToolbox.App.Services;

/// <summary>
/// Zero-dependency native Win32 Shell_NotifyIcon system tray host with WPF context menu.
/// </summary>
public sealed class TrayIconHost : IDisposable
{
    private const int WmTrayCallback = 0x8000 + 42;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint CbSize;
        public IntPtr HWnd;
        public uint UId;
        public uint UFlags;
        public uint UCallbackMessage;
        public IntPtr HIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string SzTip;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NotifyIconData lpData);

    private readonly Window _owner;
    private readonly ContextMenu _menu;
    private HwndSource? _source;
    private IntPtr _hIcon;
    private bool _added;

    public event Action? RestoreRequested;

    public TrayIconHost(Window owner, IntPtr hIcon, ContextMenu menu)
    {
        _owner = owner;
        _hIcon = hIcon;
        _menu = menu;
    }

    public void Initialize(string tooltip)
    {
        var helper = new WindowInteropHelper(_owner);
        IntPtr hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);

        var data = new NotifyIconData
        {
            CbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            HWnd = hwnd,
            UId = 1,
            UFlags = NifMessage | NifIcon | NifTip,
            UCallbackMessage = WmTrayCallback,
            HIcon = _hIcon,
            SzTip = tooltip.Length > 120 ? tooltip[..120] : tooltip
        };

        _added = Shell_NotifyIcon(NimAdd, ref data);
    }

    public void UpdateIcon(IntPtr hIcon, string tooltip)
    {
        _hIcon = hIcon;
        if (!_added || _source is null)
            return;

        var data = new NotifyIconData
        {
            CbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            HWnd = _source.Handle,
            UId = 1,
            UFlags = NifIcon | NifTip,
            HIcon = _hIcon,
            SzTip = tooltip.Length > 120 ? tooltip[..120] : tooltip
        };
        _ = Shell_NotifyIcon(NimModify, ref data);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmTrayCallback)
        {
            int evt = lParam.ToInt32() & 0xFFFF;
            if (evt == WmLButtonDblClk)
            {
                RestoreRequested?.Invoke();
                handled = true;
            }
            else if (evt == WmRButtonUp)
            {
                _menu.IsOpen = true;
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_added && _source is not null)
        {
            var data = new NotifyIconData
            {
                CbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
                HWnd = _source.Handle,
                UId = 1
            };
            _ = Shell_NotifyIcon(NimDelete, ref data);
            _added = false;
        }

        _source?.RemoveHook(WndProc);
        _source = null;
    }
}
