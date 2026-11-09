using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Buddy.Core.Common;
using Buddy.Core.Desktop;
using Buddy.Core.Vision;

namespace Buddy.App.Interop;

public enum CaptureKind { Window, Monitor }

/// <summary>Something the user can choose to share: one top-level window, or one whole display.</summary>
public sealed record CaptureTarget(CaptureKind Kind, IntPtr Handle, string Title, string ProcessName, PixelRect Bounds)
{
    public string Label => Kind == CaptureKind.Monitor ? Title : $"{Title} ({ProcessName})";
}

/// <summary>
/// Window/display enumeration and capture with GDI (PrintWindow with PW_RENDERFULLCONTENT for windows, BitBlt for
/// displays). Frames are downscaled to ≤1600 px and JPEG-encoded in memory; nothing is written to disk.
/// </summary>
internal static class ScreenCapture
{
    private const int MaxLongSide = 1600;
    private const int JpegQuality = 75;

    public static List<CaptureTarget> ListTargets()
    {
        var list = new List<CaptureTarget>();
        int ownPid = Environment.ProcessId;
        var nameCache = new Dictionary<uint, string>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;
            long ex = (long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return true;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            int len = GetWindowTextLength(hwnd);
            if (len == 0) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == ownPid) return true;
            var sb = new System.Text.StringBuilder(len + 1);
            GetWindowText(hwnd, sb, sb.Capacity);
            if (!nameCache.TryGetValue(pid, out var process))
            {
                try { using var p = Process.GetProcessById((int)pid); process = p.ProcessName; } catch (ArgumentException) { process = "?"; } catch (InvalidOperationException) { process = "?"; }
                nameCache[pid] = process;
            }
            var bounds = WindowBounds(hwnd);
            if (bounds.Width < 80 || bounds.Height < 60) return true;
            list.Add(new CaptureTarget(CaptureKind.Window, hwnd, sb.ToString(), process, bounds));
            return true;
        }, IntPtr.Zero);

        int n = 1;
        foreach (var m in MonitorService.GetMonitors().OrderByDescending(m => m.IsPrimary))
            list.Insert(n - 1, new CaptureTarget(CaptureKind.Monitor, IntPtr.Zero,
                $"Entire screen {n++}{(m.IsPrimary ? " (main)" : "")} · {m.Bounds.Width}×{m.Bounds.Height}", "", m.Bounds));
        return list;
    }

    /// <summary>Why a target may not be shared right now (null = allowed). Displays are refused while any visible window on them is sensitive.</summary>
    public static string? BlockReason(CaptureTarget target, CapturePolicy policy)
    {
        if (target.Kind == CaptureKind.Window)
            return policy.Check(target.ProcessName, CurrentTitle(target.Handle) ?? target.Title);
        foreach (var w in ListTargets().Where(t => t.Kind == CaptureKind.Window && t.Bounds.IntersectionArea(target.Bounds) > 0))
            if (policy.Check(w.ProcessName, w.Title) is { } reason) return $"{reason} visible on this screen";
        return null;
    }

    public static CaptureResult Capture(CaptureTarget target, CapturePolicy policy)
    {
        if (target.Kind == CaptureKind.Window && !IsWindow(target.Handle))
            return new CaptureResult(CaptureOutcome.TargetGone, null, "The window was closed.");
        if (BlockReason(target, policy) is { } reason)
            return new CaptureResult(CaptureOutcome.Blocked, null, reason);
        try
        {
            var bitmap = target.Kind == CaptureKind.Window ? CaptureWindow(target.Handle) : CaptureRect(target.Bounds);
            if (bitmap is null) return new CaptureResult(CaptureOutcome.Failed, null, "Nothing could be captured.");
            return CaptureResult.Ok(Encode(bitmap, target.Kind == CaptureKind.Window ? (CurrentTitle(target.Handle) ?? target.Title) : target.Title));
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException or OutOfMemoryException)
        {
            Log.Error("Capture failed", ex);
            return new CaptureResult(CaptureOutcome.Failed, null, "Capture failed.");
        }
    }

    private static ScreenFrame Encode(BitmapSource source, string label)
    {
        double scale = Math.Min(1.0, (double)MaxLongSide / Math.Max(source.PixelWidth, source.PixelHeight));
        BitmapSource sized = scale < 1.0 ? new TransformedBitmap(source, new ScaleTransform(scale, scale)) : source;
        var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(sized));
        using var ms = new MemoryStream();
        encoder.Save(ms);

        // 16×9 luminance thumbnail for "did the screen change?" checks.
        var thumbSource = new FormatConvertedBitmap(new TransformedBitmap(source, new ScaleTransform(16.0 / source.PixelWidth, 9.0 / source.PixelHeight)), PixelFormats.Gray8, null, 0);
        var thumb = new byte[thumbSource.PixelWidth * thumbSource.PixelHeight];
        thumbSource.CopyPixels(thumb, thumbSource.PixelWidth, 0);
        return new ScreenFrame(ms.ToArray(), sized.PixelWidth, sized.PixelHeight, label, thumb, DateTimeOffset.UtcNow);
    }

    private static BitmapSource? CaptureWindow(IntPtr hwnd)
    {
        GetWindowRect(hwnd, out var wr);
        int w = wr.Right - wr.Left, h = wr.Bottom - wr.Top;
        if (w <= 0 || h <= 0) return null;
        var full = WithMemoryBitmap(w, h, hdc => PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT));
        if (full is null) return null;
        // Crop the invisible resize borders: the visible frame is the DWM extended bounds.
        var visible = WindowBounds(hwnd);
        var crop = new Int32Rect(Math.Max(0, visible.Left - wr.Left), Math.Max(0, visible.Top - wr.Top),
            Math.Min(visible.Width, w), Math.Min(visible.Height, h));
        if (crop.X + crop.Width > w) crop.Width = w - crop.X;
        if (crop.Y + crop.Height > h) crop.Height = h - crop.Y;
        return crop.Width > 0 && crop.Height > 0 ? new CroppedBitmap(full, crop) : full;
    }

    private static BitmapSource? CaptureRect(PixelRect r)
    {
        var screen = GetDC(IntPtr.Zero);
        try
        {
            return WithMemoryBitmap(r.Width, r.Height, hdc => BitBlt(hdc, 0, 0, r.Width, r.Height, screen, r.Left, r.Top, SRCCOPY | CAPTUREBLT));
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }
    }

    private static BitmapSource? WithMemoryBitmap(int w, int h, Func<IntPtr, bool> draw)
    {
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var info = new BITMAPINFO { biSize = Marshal.SizeOf<BITMAPINFO>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var dib = CreateDIBSection(screen, ref info, 0, out var bits, IntPtr.Zero, 0);
        var old = SelectObject(mem, dib);
        try
        {
            if (dib == IntPtr.Zero || !draw(mem)) return null;
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, bits, w * h * 4, w * 4);
            bmp.Freeze();
            return bmp;
        }
        finally
        {
            SelectObject(mem, old);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static PixelRect WindowBounds(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT r, Marshal.SizeOf<Native.RECT>()) != 0)
            GetWindowRect(hwnd, out r);
        return new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private static string? CurrentTitle(IntPtr hwnd)
    {
        int len = GetWindowTextLength(hwnd);
        if (len == 0) return null;
        var sb = new System.Text.StringBuilder(len + 1);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    // ---------------- Win32 ----------------

    private const uint GW_OWNER = 4;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14;
    private const uint PW_RENDERFULLCONTENT = 2;
    private const int SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        public int bmiColors;
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Native.RECT rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out Native.RECT value, int size);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
}
