using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IRacingGamepadToolbox.App.Services;

public sealed record ResolvedAppIcon(ImageSource? WindowIcon, IntPtr NativeHIcon, string SourceDescription);

/// <summary>
/// Loads the bundled static iRacing icon (embedded in the executable or side-by-side app.ico)
/// or a user-selected local .ico file directly. Performs ZERO runtime scraping.
/// </summary>
public static class AppIconService
{
    private const string EmbeddedIconResourceName = "IRacingGamepadToolbox.App.Assets.app.ico";
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x00000010;
    private const uint LrDefaultSize = 0x00000040;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr hInst, IntPtr lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

    public static ResolvedAppIcon Resolve(string? customIconPath)
    {
        if (!string.IsNullOrWhiteSpace(customIconPath) && File.Exists(customIconPath))
        {
            if (TryLoadIcoFile(customIconPath, out var customIcon))
                return customIcon with { SourceDescription = $"自定义图标文件: {customIconPath}" };
        }

        string bundledIco = Path.Combine(AppContext.BaseDirectory, "app.ico");
        if (File.Exists(bundledIco) && TryLoadIcoFile(bundledIco, out var bundled))
            return bundled with { SourceDescription = "已加载同目录图标文件: app.ico" };

        if (TryLoadEmbeddedIcon(out var embedded))
            return embedded with { SourceDescription = "已加载单文件内置 iRacing 图标" };

        return CreateFallbackIcon();
    }

    public static void ReleaseNativeIcon(IntPtr hIcon)
    {
        if (hIcon != IntPtr.Zero)
            _ = DestroyIcon(hIcon);
    }

    private static bool TryLoadEmbeddedIcon(out ResolvedAppIcon resolved)
    {
        resolved = new ResolvedAppIcon(null, IntPtr.Zero, string.Empty);
        try
        {
            using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedIconResourceName);
            if (stream is null)
                return false;

            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            ms.Position = 0;

            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            ImageSource? best = decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
            if (best is not null && best.CanFreeze)
                best.Freeze();

            IntPtr hIcon = LoadOwnExecutableIcon();
            if (best is null && hIcon == IntPtr.Zero)
                return false;

            resolved = new ResolvedAppIcon(best, hIcon, EmbeddedIconResourceName);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IntPtr LoadOwnExecutableIcon()
    {
        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            var large = new IntPtr[1];
            uint extracted = ExtractIconEx(exePath, 0, large, null, 1);
            if (extracted > 0 && large[0] != IntPtr.Zero)
                return large[0];
        }

        IntPtr hModule = GetModuleHandle(null);
        if (hModule != IntPtr.Zero)
        {
            IntPtr hResIcon = LoadImage(hModule, new IntPtr(32512), ImageIcon, 32, 32, 0);
            if (hResIcon != IntPtr.Zero)
                return hResIcon;
        }

        return LoadIcon(IntPtr.Zero, new IntPtr(32512));
    }

    private static bool TryLoadIcoFile(string icoPath, out ResolvedAppIcon resolved)
    {
        resolved = new ResolvedAppIcon(null, IntPtr.Zero, string.Empty);
        try
        {
            byte[] bytes = File.ReadAllBytes(icoPath);
            using var ms = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            ImageSource? best = decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
            if (best is not null && best.CanFreeze)
                best.Freeze();

            IntPtr hIcon = LoadImage(IntPtr.Zero, icoPath, ImageIcon, 32, 32, LrLoadFromFile);
            if (hIcon == IntPtr.Zero)
                hIcon = LoadImage(IntPtr.Zero, icoPath, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);

            if (best is null && hIcon == IntPtr.Zero)
                return false;

            resolved = new ResolvedAppIcon(best, hIcon, icoPath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static ResolvedAppIcon CreateFallbackIcon()
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(15, 19, 28)), new Pen(new SolidColorBrush(Color.FromRgb(0, 212, 255)), 3), new Rect(4, 4, 56, 56), 14, 14);
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(255, 59, 86)), null, Geometry.Parse("M 14,44 L 24,18 L 36,18 L 26,44 Z"));
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0, 212, 255)), null, Geometry.Parse("M 32,44 L 42,18 L 52,18 L 42,44 Z"));
        }

        var rtb = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();

        IntPtr defaultHIcon = LoadIcon(IntPtr.Zero, new IntPtr(32512));
        return new ResolvedAppIcon(rtb, defaultHIcon, "使用默认矢量图标（未找到 app.ico）");
    }
}
