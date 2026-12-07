/**
 * [INPUT]: 依赖 Infrastructure/Native（显示器枚举、BitBlt、光标）
 * [OUTPUT]: MonitorInfo、Monitors（All / AtCursor / VirtualBounds）、ScreenImage（整块虚拟屏像素 + Crop）、
 *           ScreenGrabber.Grab（冻结全屏）、GrabRegion（逐帧抓一块，滚动截图与录屏用）、ToBitmap
 * [POS]: 截图引擎的像素来源。一次 BitBlt 冻结全部显示器，所有截图模式都从这张图裁切，
 *        保证选区看到的就是最终得到的。坐标一律是虚拟屏物理像素（PerMonitorV2）。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Capture;

namespace Rockshot.App.Capture;

/// <summary>一个显示器。Bounds 与 WorkArea 是虚拟屏物理像素。</summary>
internal sealed record MonitorInfo(IntPtr Handle, Int32Rect Bounds, Int32Rect WorkArea, bool IsPrimary, string Device);

internal static class Monitors
{
    public static List<MonitorInfo> All()
    {
        var list = new List<MonitorInfo>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref Native.RECT _, IntPtr _) =>
        {
            var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
            if (Native.GetMonitorInfo(h, ref info))
            {
                list.Add(new MonitorInfo(h, ToRect(info.rcMonitor), ToRect(info.rcWork), (info.dwFlags & 1) != 0, info.szDevice));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static MonitorInfo AtCursor()
    {
        Native.GetCursorPos(out var pt);
        return AtPoint(pt.X, pt.Y);
    }

    public static MonitorInfo AtPoint(int x, int y)
    {
        var all = All();
        return all.FirstOrDefault(m => Contains(m.Bounds, x, y)) ?? all.FirstOrDefault(m => m.IsPrimary) ?? all[0];
    }

    public static MonitorInfo ForRect(Int32Rect rect) =>
        AtPoint(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);

    public static double DpiScale(MonitorInfo monitor, double fallback = 1.0) =>
        Native.MonitorDpiScale(monitor.Handle, fallback).ScaleX;

    public static Int32Rect VirtualBounds(IEnumerable<MonitorInfo> monitors)
    {
        var list = monitors.ToList();
        var left = list.Min(m => m.Bounds.X);
        var top = list.Min(m => m.Bounds.Y);
        var right = list.Max(m => m.Bounds.X + m.Bounds.Width);
        var bottom = list.Max(m => m.Bounds.Y + m.Bounds.Height);
        return new Int32Rect(left, top, right - left, bottom - top);
    }

    public static bool Contains(Int32Rect r, int x, int y) => x >= r.X && y >= r.Y && x < r.X + r.Width && y < r.Y + r.Height;

    public static Int32Rect Intersect(Int32Rect a, Int32Rect b)
    {
        var left = Math.Max(a.X, b.X);
        var top = Math.Max(a.Y, b.Y);
        var right = Math.Min(a.X + a.Width, b.X + b.Width);
        var bottom = Math.Min(a.Y + a.Height, b.Y + b.Height);
        return right <= left || bottom <= top ? Int32Rect.Empty : new Int32Rect(left, top, right - left, bottom - top);
    }

    private static Int32Rect ToRect(Native.RECT r) => new(r.Left, r.Top, r.Width, r.Height);
}

/// <summary>冻结的虚拟屏。Bitmap 为 Bgra32、96 DPI，1 像素 = 1 物理像素。</summary>
internal sealed class ScreenImage
{
    public BitmapSource Bitmap { get; }
    /// <summary>Bitmap 左上角在虚拟屏中的位置（可能为负）。</summary>
    public Int32Rect Bounds { get; }
    public IReadOnlyList<MonitorInfo> Monitors { get; }

    public ScreenImage(BitmapSource bitmap, Int32Rect bounds, IReadOnlyList<MonitorInfo> monitors)
    {
        Bitmap = bitmap;
        Bounds = bounds;
        Monitors = monitors;
    }

    /// <summary>按虚拟屏坐标裁切；超出部分自动截掉。空交集返回 null。</summary>
    public BitmapSource? Crop(Int32Rect screenRect)
    {
        var clipped = Capture.Monitors.Intersect(screenRect, Bounds);
        if (clipped.IsEmpty) return null;
        var local = new Int32Rect(clipped.X - Bounds.X, clipped.Y - Bounds.Y, clipped.Width, clipped.Height);
        var stride = local.Width * 4;
        var pixels = new byte[stride * local.Height];
        Bitmap.CopyPixels(local, pixels, stride, 0);
        var result = BitmapSource.Create(local.Width, local.Height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    /// <summary>读一个物理像素的颜色；超出范围返回透明。</summary>
    public Color PixelAt(int x, int y)
    {
        if (!Capture.Monitors.Contains(Bounds, x, y)) return Colors.Transparent;
        var buffer = new byte[4];
        Bitmap.CopyPixels(new Int32Rect(x - Bounds.X, y - Bounds.Y, 1, 1), buffer, 4, 0);
        return Color.FromRgb(buffer[2], buffer[1], buffer[0]);
    }
}

internal static class ScreenGrabber
{
    /// <summary>一次 BitBlt 冻结全部显示器。includeCursor 时把当前光标画进去。</summary>
    public static ScreenImage Grab(bool includeCursor)
    {
        var started = Environment.TickCount64;
        var monitors = Monitors.All();
        var bounds = Monitors.VirtualBounds(monitors);

        var screenDc = Native.GetDC(IntPtr.Zero);
        var memDc = Native.CreateCompatibleDC(screenDc);
        var hBitmap = Native.CreateCompatibleBitmap(screenDc, bounds.Width, bounds.Height);
        var old = Native.SelectObject(memDc, hBitmap);
        try
        {
            Native.BitBlt(memDc, 0, 0, bounds.Width, bounds.Height, screenDc, bounds.X, bounds.Y, Native.SRCCOPY | Native.CAPTUREBLT);
            if (includeCursor) DrawCursor(memDc, bounds);
            Native.SelectObject(memDc, old);

            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            // HBITMAP 的 alpha 通道未定义：转成 Bgr32 再回 Bgra32，得到全不透明像素
            var opaque = new FormatConvertedBitmap(new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0), PixelFormats.Bgra32, null, 0);
            var stride = bounds.Width * 4;
            var pixels = new byte[stride * bounds.Height];
            opaque.CopyPixels(pixels, stride, 0);
            var bitmap = BitmapSource.Create(bounds.Width, bounds.Height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            bitmap.Freeze();
            Log.Info($"Screen grabbed {bounds.Width}x{bounds.Height} monitors={monitors.Count} duration_ms={Environment.TickCount64 - started}");
            return new ScreenImage(bitmap, bounds, monitors);
        }
        finally
        {
            Native.DeleteObject(hBitmap);
            Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>只抓一块屏幕矩形（物理像素），给滚动截图与录屏逐帧用。像素为不透明 BGRA。</summary>
    public static PixelFrame GrabRegion(Int32Rect rect, bool includeCursor)
    {
        var screenDc = Native.GetDC(IntPtr.Zero);
        var memDc = Native.CreateCompatibleDC(screenDc);
        var hBitmap = Native.CreateCompatibleBitmap(screenDc, rect.Width, rect.Height);
        var old = Native.SelectObject(memDc, hBitmap);
        try
        {
            Native.BitBlt(memDc, 0, 0, rect.Width, rect.Height, screenDc, rect.X, rect.Y, Native.SRCCOPY | Native.CAPTUREBLT);
            if (includeCursor) DrawCursor(memDc, rect);
            Native.SelectObject(memDc, old);
            var pixels = new byte[rect.Width * rect.Height * 4];
            var info = new Native.BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<Native.BITMAPINFOHEADER>(), biWidth = rect.Width, biHeight = -rect.Height,
                biPlanes = 1, biBitCount = 32,
            };
            Native.GetDIBits(memDc, hBitmap, 0, (uint)rect.Height, pixels, ref info, 0);
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return new PixelFrame(rect.Width, rect.Height, pixels);
        }
        finally
        {
            Native.DeleteObject(hBitmap);
            Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public static BitmapSource ToBitmap(PixelFrame frame)
    {
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.Bgra, frame.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static void DrawCursor(IntPtr hdc, Int32Rect bounds)
    {
        var info = new Native.CURSORINFO { cbSize = Marshal.SizeOf<Native.CURSORINFO>() };
        if (!Native.GetCursorInfo(ref info) || (info.flags & Native.CURSOR_SHOWING) == 0) return;
        var hotX = 0;
        var hotY = 0;
        if (Native.GetIconInfo(info.hCursor, out var icon))
        {
            hotX = icon.xHotspot;
            hotY = icon.yHotspot;
            if (icon.hbmMask != IntPtr.Zero) Native.DeleteObject(icon.hbmMask);
            if (icon.hbmColor != IntPtr.Zero) Native.DeleteObject(icon.hbmColor);
        }
        Native.DrawIconEx(hdc, info.ptScreenPos.X - bounds.X - hotX, info.ptScreenPos.Y - bounds.Y - hotY,
            info.hCursor, 0, 0, 0, IntPtr.Zero, Native.DI_NORMAL);
    }
}
