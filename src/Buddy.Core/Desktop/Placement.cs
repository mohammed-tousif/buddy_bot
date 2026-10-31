using Buddy.Core.Settings;

namespace Buddy.Core.Desktop;

public readonly record struct PixelRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
    public int CenterX => Left + Width / 2;
    public int CenterY => Top + Height / 2;
    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    public int IntersectionArea(PixelRect o)
    {
        int w = Math.Min(Right, o.Right) - Math.Max(Left, o.Left);
        int h = Math.Min(Bottom, o.Bottom) - Math.Max(Top, o.Top);
        return w > 0 && h > 0 ? w * h : 0;
    }
}

/// <summary>A display in physical pixels (virtual-screen coordinates may be negative). Scale = DPI / 96.</summary>
public sealed record MonitorDesc(string Id, PixelRect Bounds, PixelRect WorkArea, bool IsPrimary, double Scale);

/// <summary>
/// Pure placement math for the pet window: default position near the right edge, saved-position restore,
/// clamping into the work area, and recovery when the saved monitor is gone.
/// </summary>
public static class Placement
{
    public const int MarginDip = 12;

    public static PixelRect Resolve(IReadOnlyList<MonitorDesc> monitors, PetPlacementSetting? saved, double widthDip, double heightDip)
    {
        if (monitors.Count == 0) return new PixelRect(0, 0, (int)widthDip, (int)heightDip);
        var monitor = FindSavedMonitor(monitors, saved) ?? Primary(monitors);
        var size = SizeOn(monitor, widthDip, heightDip);
        var work = monitor.WorkArea;
        int freeX = Math.Max(0, work.Width - size.W);
        int freeY = Math.Max(0, work.Height - size.H);

        if (saved is null || FindSavedMonitor(monitors, saved) is null)
        {
            // Default: right edge, slightly below the vertical middle of the work area.
            int margin = (int)Math.Round(MarginDip * monitor.Scale);
            return Clamp(new PixelRect(work.Right - size.W - margin, work.Top + (int)(freeY * 0.62), size.W, size.H), work);
        }
        var rect = new PixelRect(work.Left + (int)Math.Round(Math.Clamp(saved.RelX, 0, 1) * freeX),
                                 work.Top + (int)Math.Round(Math.Clamp(saved.RelY, 0, 1) * freeY), size.W, size.H);
        return Clamp(rect, work);
    }

    /// <summary>Converts the current window rectangle into a monitor-relative, resolution-independent placement.</summary>
    public static PetPlacementSetting Capture(IReadOnlyList<MonitorDesc> monitors, PixelRect window)
    {
        var monitor = MonitorFor(monitors, window) ?? Primary(monitors);
        var work = monitor.WorkArea;
        int freeX = Math.Max(1, work.Width - window.Width);
        int freeY = Math.Max(1, work.Height - window.Height);
        return new PetPlacementSetting
        {
            MonitorId = monitor.Id,
            MonitorLeft = monitor.Bounds.Left,
            MonitorTop = monitor.Bounds.Top,
            MonitorWidth = monitor.Bounds.Width,
            MonitorHeight = monitor.Bounds.Height,
            RelX = Math.Clamp((window.Left - work.Left) / (double)freeX, 0, 1),
            RelY = Math.Clamp((window.Top - work.Top) / (double)freeY, 0, 1),
        };
    }

    /// <summary>True when at least half of the window lies within some monitor's work area.</summary>
    public static bool IsMostlyVisible(IReadOnlyList<MonitorDesc> monitors, PixelRect window)
    {
        long area = (long)window.Width * window.Height;
        if (area == 0) return false;
        long visible = monitors.Sum(m => (long)m.WorkArea.IntersectionArea(window));
        return visible * 2 >= area;
    }

    public static PixelRect Clamp(PixelRect rect, PixelRect work)
    {
        int left = Math.Clamp(rect.Left, work.Left, Math.Max(work.Left, work.Right - rect.Width));
        int top = Math.Clamp(rect.Top, work.Top, Math.Max(work.Top, work.Bottom - rect.Height));
        return rect with { Left = left, Top = top };
    }

    public static MonitorDesc? MonitorFor(IReadOnlyList<MonitorDesc> monitors, PixelRect window) =>
        monitors.FirstOrDefault(m => m.Bounds.Contains(window.CenterX, window.CenterY))
        ?? monitors.OrderByDescending(m => m.Bounds.IntersectionArea(window)).FirstOrDefault(m => m.Bounds.IntersectionArea(window) > 0);

    private static MonitorDesc? FindSavedMonitor(IReadOnlyList<MonitorDesc> monitors, PetPlacementSetting? saved)
    {
        if (saved?.MonitorId is null) return null;
        // Device names can be reassigned after reconnecting displays, so the bounds must match too; fall back to bounds alone.
        return monitors.FirstOrDefault(m => m.Id == saved.MonitorId && SameBounds(m, saved))
               ?? monitors.FirstOrDefault(m => SameBounds(m, saved))
               ?? monitors.FirstOrDefault(m => m.Id == saved.MonitorId);
    }

    private static bool SameBounds(MonitorDesc m, PetPlacementSetting s) =>
        m.Bounds.Left == s.MonitorLeft && m.Bounds.Top == s.MonitorTop && m.Bounds.Width == s.MonitorWidth && m.Bounds.Height == s.MonitorHeight;

    private static MonitorDesc Primary(IReadOnlyList<MonitorDesc> monitors) => monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];

    private static (int W, int H) SizeOn(MonitorDesc m, double widthDip, double heightDip) =>
        ((int)Math.Round(widthDip * m.Scale), (int)Math.Round(heightDip * m.Scale));
}
