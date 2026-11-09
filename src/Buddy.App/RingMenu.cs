using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Buddy.App.Interop;
using Buddy.Core.Desktop;

namespace Buddy.App;

/// <summary>One action in the ring around Buddy.</summary>
internal sealed record RingItem(string Glyph, string Label, Action? OnClick = null, bool Active = false, bool Slashed = false,
    Action? OnPress = null, Action? OnRelease = null, bool Accent = false);

/// <summary>
/// The ring of options that opens around Buddy on click. A small transparent, never-activated window created on
/// demand and destroyed on close (nothing is kept in memory while closed). Fully transparent pixels — including the
/// centre over Buddy — click through, so clicking Buddy again closes it. Items avoid the screen edges by fanning out
/// on an arc toward the middle of the screen when a full circle would not fit.
/// </summary>
internal sealed class RingMenu : Window
{
    private const double ItemSize = 40;
    private readonly IReadOnlyList<RingItem> _items;
    private readonly Point _centerPx;
    private readonly double _scale;
    private readonly bool _excludeFromCapture;
    private readonly DispatcherTimer _awayCheck;
    private readonly TextBlock _caption;
    private readonly Canvas _canvas = new();
    private DateTime _lastNear = DateTime.UtcNow;
    private bool _holding;

    /// <summary>Preview tooling only: lay out normally, then park the window off-screen.</summary>
    internal bool Offscreen { get; init; }

    public RingMenu(IReadOnlyList<RingItem> items, Point centerPx, double petScale, bool excludeFromCapture)
    {
        _items = items;
        _centerPx = centerPx;
        _scale = petScale;
        _excludeFromCapture = excludeFromCapture;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Manual;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Segoe UI");

        _caption = new TextBlock { FontSize = 12, Padding = new Thickness(10, 3, 10, 4) };
        _awayCheck = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _awayCheck.Tick += (_, _) => CloseWhenMouseLeaves();
        SourceInitialized += OnSourceInitialized;
        Closed += (_, _) => _awayCheck.Stop();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = (long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
        HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg != Native.WM_MOUSEACTIVATE) return IntPtr.Zero;
            handled = true;
            return (IntPtr)Native.MA_NOACTIVATE;
        });
        if (_excludeFromCapture) Native.SetWindowDisplayAffinity(hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
        _awayCheck.Start();
        Build(VisualTreeHelper.GetDpi(this).DpiScaleX);
    }

    private void Build(double dpi)
    {
        int n = _items.Count;
        double radius = 62 * _scale + 34;          // just outside Buddy's body
        double minSpacing = ItemSize + 8;

        // Work area of the monitor Buddy is on, in DIPs relative to the ring centre.
        var monitors = MonitorService.GetMonitors();
        var monitor = monitors.FirstOrDefault(m => m.WorkArea.Contains((int)_centerPx.X, (int)_centerPx.Y)) ?? monitors.FirstOrDefault(m => m.IsPrimary);
        Rect area = monitor is null
            ? new Rect(-10000, -10000, 20000, 20000)
            : new Rect((monitor.WorkArea.Left - _centerPx.X) / dpi, (monitor.WorkArea.Top - _centerPx.Y) / dpi, monitor.WorkArea.Width / dpi, monitor.WorkArea.Height / dpi);
        var toMiddle = new Vector(area.X + area.Width / 2, area.Y + area.Height / 2);
        double facing = Math.Atan2(toMiddle.Y, toMiddle.X);

        // Widest arc (from a full circle down to a half circle) whose items all stay on screen.
        List<Point> positions = [];
        for (double span = 360; span >= 150; span -= 15)
        {
            double r = Math.Max(radius, minSpacing * (span >= 360 ? n : n - 1) / (span * Math.PI / 180));
            positions = Layout(n, r, span, span >= 360 ? -Math.PI / 2 : facing);
            var inset = new Rect(area.X + ItemSize / 2 + 4, area.Y + ItemSize / 2 + 4, Math.Max(0, area.Width - ItemSize - 8), Math.Max(0, area.Height - ItemSize - 8));
            if (positions.All(inset.Contains)) break;
        }

        double extent = positions.Max(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y))) + ItemSize / 2 + 30;
        Width = Height = extent * 2;
        _canvas.Width = _canvas.Height = extent * 2;
        for (int i = 0; i < n; i++) AddItem(_items[i], new Point(positions[i].X + extent, positions[i].Y + extent));

        var captionHost = new Border { Child = _caption, CornerRadius = new CornerRadius(10), Visibility = Visibility.Hidden };
        captionHost.SetResourceReference(Border.BackgroundProperty, "Theme.FlyoutBackground");
        captionHost.SetResourceReference(Border.BorderBrushProperty, "Theme.Stroke");
        captionHost.BorderThickness = new Thickness(1);
        _caption.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Text");
        _canvas.Children.Add(captionHost);
        _captionHost = captionHost;
        _extent = extent;

        Content = _canvas;
        Native.SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero,
            Offscreen ? -32000 : (int)Math.Round(_centerPx.X - extent * dpi), Offscreen ? -32000 : (int)Math.Round(_centerPx.Y - extent * dpi), 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        if (Offscreen) _awayCheck.Stop();

        // Quick, subtle entrance.
        var scale = new ScaleTransform(0.85, 0.85, extent, extent);
        _canvas.RenderTransform = scale;
        _canvas.Opacity = 0;
        var duration = new Duration(TimeSpan.FromMilliseconds(140));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, duration) { EasingFunction = ease });
        _canvas.BeginAnimation(OpacityProperty, new DoubleAnimation(1, duration));
    }

    private Border? _captionHost;
    private double _extent;

    private static List<Point> Layout(int n, double r, double spanDeg, double centerAngle)
    {
        var list = new List<Point>(n);
        double span = spanDeg * Math.PI / 180;
        for (int i = 0; i < n; i++)
        {
            double a = spanDeg >= 360
                ? centerAngle + i * 2 * Math.PI / n
                : centerAngle - span / 2 + (n == 1 ? span / 2 : i * span / (n - 1));
            list.Add(new Point(Math.Cos(a) * r, Math.Sin(a) * r));
        }
        return list;
    }

    private void AddItem(RingItem item, Point center)
    {
        var glyph = new TextBlock
        {
            Text = item.Glyph,
            FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
            FontSize = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, item.Accent ? "Theme.OnAccent" : "Theme.Text");
        var grid = new Grid();
        grid.Children.Add(glyph);
        if (item.Slashed)
            grid.Children.Add(new Line { X1 = 12, Y1 = 12, X2 = 28, Y2 = 28, Stroke = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38)), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });

        var button = new Border
        {
            Width = ItemSize,
            Height = ItemSize,
            CornerRadius = new CornerRadius(ItemSize / 2),
            BorderThickness = new Thickness(1),
            Child = grid,
            Cursor = Cursors.Hand,
        };
        button.SetResourceReference(Border.BackgroundProperty, item.Accent ? "Theme.Accent" : item.Active ? "Theme.ActiveFill" : "Theme.FlyoutBackground");
        button.SetResourceReference(Border.BorderBrushProperty, item.Active ? "Theme.Danger" : "Theme.Stroke");
        Canvas.SetLeft(button, center.X - ItemSize / 2);
        Canvas.SetTop(button, center.Y - ItemSize / 2);

        button.MouseEnter += (_, _) =>
        {
            button.SetResourceReference(Border.BackgroundProperty, item.Accent ? "Theme.AccentHover" : "Theme.HoverFill");
            ShowCaption(item.Label, center);
        };
        button.MouseLeave += (_, _) =>
        {
            button.SetResourceReference(Border.BackgroundProperty, item.Accent ? "Theme.Accent" : item.Active ? "Theme.ActiveFill" : "Theme.FlyoutBackground");
            if (_captionHost is not null) _captionHost.Visibility = Visibility.Hidden;
        };
        if (item.OnPress is not null)
        {
            button.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                _holding = true;
                button.CaptureMouse();
                item.OnPress();
                ShowCaption("Listening… release to send", center);
            };
            void Release()
            {
                if (!_holding) return;
                _holding = false;
                if (button.IsMouseCaptured) button.ReleaseMouseCapture();
                item.OnRelease?.Invoke();
                Close();
            }
            button.MouseLeftButtonUp += (_, e) => { e.Handled = true; Release(); };
            button.LostMouseCapture += (_, _) => Release();
        }
        else
        {
            button.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                Close();
                item.OnClick?.Invoke();
            };
        }
        _canvas.Children.Add(button);
    }

    private void ShowCaption(string text, Point near)
    {
        if (_captionHost is null) return;
        _caption.Text = text;
        _captionHost.Visibility = Visibility.Visible;
        _captionHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = _captionHost.DesiredSize;
        // Put the label on the outer side of the hovered item.
        var outward = new Vector(near.X - _extent, near.Y - _extent);
        if (outward.Length > 0.1) outward.Normalize();
        var pos = near + outward * (ItemSize / 2 + 6 + Math.Max(size.Width, size.Height) / 2);
        Canvas.SetLeft(_captionHost, Math.Clamp(pos.X - size.Width / 2, 0, Width - size.Width));
        Canvas.SetTop(_captionHost, Math.Clamp(pos.Y - size.Height / 2, 0, Height - size.Height));
    }

    /// <summary>Closes when the mouse has been away from the ring for 2.5 s (never while holding Talk).</summary>
    private void CloseWhenMouseLeaves()
    {
        if (_holding) return;
        if (!Native.GetCursorPos(out var p)) return;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double dist = Math.Sqrt(Math.Pow(p.X - _centerPx.X, 2) + Math.Pow(p.Y - _centerPx.Y, 2)) / dpi;
        if (dist <= _extent + 20) _lastNear = DateTime.UtcNow;
        else if (DateTime.UtcNow - _lastNear > TimeSpan.FromSeconds(2.5)) Close();
    }
}
