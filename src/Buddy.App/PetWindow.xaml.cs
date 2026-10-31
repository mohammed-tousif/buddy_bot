using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Buddy.App.Interop;
using Buddy.Core.Common;
using Buddy.Core.Conversation;
using Buddy.Core.Desktop;
using Buddy.Core.Settings;

namespace Buddy.App;

/// <summary>
/// Compact transparent overlay. Never takes focus (WS_EX_NOACTIVATE + MA_NOACTIVATE), has no taskbar or Alt+Tab entry
/// (WS_EX_TOOLWINDOW), and is positioned in physical pixels through <see cref="Placement"/>. It can be scaled
/// (50–200%), shrunk to a status dot, and excluded from screen capture.
/// </summary>
public partial class PetWindow : Window
{
    private const double BaseWidth = 210, BaseHeight = 300;
    private const double PetCenterX = 105, PetCenterY = 177; // centre of the sprite inside the unscaled layout
    private const double DotWindow = 34;

    private readonly AppHost _host;
    private readonly SpriteAnimator _animator;
    private readonly DispatcherTimer _bubbleHide;
    private readonly DispatcherTimer _hoverHide;
    private readonly DispatcherTimer _animationRefresh;
    private PetStatus? _status;
    private IntPtr _hwnd;
    private bool _talking;
    private bool _closingForReal;
    private bool _collapsed;
    private double _scale = 1.0;

    internal PetWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        _animator = new SpriteAnimator(Sprite, () => _host.Playback.Level);
        _scale = AppSettings.ClampScale(host.Settings.PetScale);
        _collapsed = host.Settings.Collapsed;
        ApplyLayout();

        _bubbleHide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _bubbleHide.Tick += (_, _) => { _bubbleHide.Stop(); Bubble.Visibility = Visibility.Collapsed; };
        _hoverHide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _hoverHide.Tick += (_, _) => { _hoverHide.Stop(); SetHover(false); };
        // Re-derives time-based animation (sleeping) once a minute; cheap and avoids a fast polling loop.
        _animationRefresh = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(60) };
        _animationRefresh.Tick += (_, _) => ApplyAnimation();
        _animationRefresh.Start();

        SourceInitialized += OnSourceInitialized;
        FullView.MouseEnter += (_, _) => { _hoverHide.Stop(); SetHover(true); };
        FullView.MouseLeave += (_, _) => { if (!_talking) _hoverHide.Start(); };
        Sprite.MouseLeftButtonDown += OnSpriteMouseDown;
        Sprite.MouseRightButtonUp += (_, e) => { e.Handled = true; _host.ShowMenu(_hwnd); };
        Bubble.MouseLeftButtonUp += (_, _) => Bubble.Visibility = Visibility.Collapsed;
        DotView.MouseLeftButtonDown += OnDotMouseDown;
        DotView.MouseRightButtonUp += (_, e) => { e.Handled = true; _host.ShowMenu(_hwnd); };

        TalkButton.PreviewMouseLeftButtonDown += OnTalkDown;
        TalkButton.PreviewMouseLeftButtonUp += (_, e) => { e.Handled = true; EndTalk(); };
        TalkButton.LostMouseCapture += (_, _) => EndTalk();
        MicButton.Click += (_, _) => _host.ToggleMic();
        SpeakerButton.Click += (_, _) => _host.ToggleSpeaker();
        StopButton.Click += (_, _) => _host.Controller?.StopResponse();
        ChatButton.Click += (_, _) => _host.OpenChat();
        CollapseButton.Click += (_, _) => SetCollapsed(true);
        IsVisibleChanged += (_, _) => UpdateAnimatorPause();
    }

    public bool IsCollapsed => _collapsed;
    public double PetScale => _scale;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var ex = (long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        ApplyCaptureExclusion(_host.Settings.ExcludeFromCapture);
        PlaceFromSettings();
        _animator.SetAnimation(PetAnimation.Idle);
        UpdateAnimatorPause();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_MOUSEACTIVATE)
        {
            handled = true;
            return (IntPtr)Native.MA_NOACTIVATE;
        }
        if (msg == Native.WM_DPICHANGED) Dispatcher.BeginInvoke(EnsureVisiblePlacement, DispatcherPriority.Background);
        return IntPtr.Zero;
    }

    // ---------------- capture exclusion ----------------

    /// <summary>
    /// WDA_EXCLUDEFROMCAPTURE (Windows 10 2004+): the pet stays visible on the physical screen but is left out of
    /// screenshots, screen recordings and screen sharing that use the standard Windows capture APIs.
    /// </summary>
    public void ApplyCaptureExclusion(bool exclude)
    {
        if (_hwnd == IntPtr.Zero) return;
        bool ok = Native.SetWindowDisplayAffinity(_hwnd, exclude ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);
        Native.GetWindowDisplayAffinity(_hwnd, out var actual);
        if (!ok) Log.Warn($"SetWindowDisplayAffinity failed (error {Marshal.GetLastWin32Error()})");
        Log.Info($"Capture exclusion requested={exclude}, affinity now 0x{actual:X}");
    }

    // ---------------- size, dot mode and placement ----------------

    private double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;

    private void ApplyLayout()
    {
        if (_collapsed)
        {
            FullView.Visibility = Visibility.Collapsed;
            DotView.Visibility = Visibility.Visible;
            Bubble.Visibility = Visibility.Collapsed;
            SetHover(false);
            Width = Height = DotWindow;
        }
        else
        {
            DotView.Visibility = Visibility.Collapsed;
            FullView.Visibility = Visibility.Visible;
            FullView.LayoutTransform = _scale == 1.0 ? Transform.Identity : new ScaleTransform(_scale, _scale);
            Width = BaseWidth * _scale;
            Height = BaseHeight * _scale;
        }
    }

    /// <summary>Physical-pixel point that stays fixed across resizes: the sprite centre, or the dot centre.</summary>
    private (double X, double Y) Anchor()
    {
        var r = CurrentRect();
        return _collapsed
            ? (r.Left + r.Width / 2.0, r.Top + r.Height / 2.0)
            : (r.Left + PetCenterX * _scale * Dpi, r.Top + PetCenterY * _scale * Dpi);
    }

    private PixelRect RectForAnchor((double X, double Y) a)
    {
        double d = Dpi;
        return _collapsed
            ? new PixelRect((int)Math.Round(a.X - DotWindow * d / 2), (int)Math.Round(a.Y - DotWindow * d / 2), (int)Math.Round(DotWindow * d), (int)Math.Round(DotWindow * d))
            : new PixelRect((int)Math.Round(a.X - PetCenterX * _scale * d), (int)Math.Round(a.Y - PetCenterY * _scale * d),
                (int)Math.Round(BaseWidth * _scale * d), (int)Math.Round(BaseHeight * _scale * d));
    }

    private void MoveTo(PixelRect rect) =>
        Native.SetWindowPos(_hwnd, IntPtr.Zero, rect.Left, rect.Top, rect.Width, rect.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);

    /// <summary>The full-size rectangle the pet occupies (or would occupy when expanded from the dot).</summary>
    private PixelRect ExpandedRect()
    {
        if (!_collapsed) return CurrentRect();
        var a = Anchor();
        double d = Dpi;
        return new PixelRect((int)Math.Round(a.X - PetCenterX * _scale * d), (int)Math.Round(a.Y - PetCenterY * _scale * d),
            (int)Math.Round(BaseWidth * _scale * d), (int)Math.Round(BaseHeight * _scale * d));
    }

    public void SetCollapsed(bool collapsed)
    {
        if (_collapsed == collapsed || _hwnd == IntPtr.Zero) return;
        var anchor = Anchor();
        _collapsed = collapsed;
        ApplyLayout();
        MoveTo(RectForAnchor(anchor));
        ClampIntoWorkArea();
        UpdateAnimatorPause();
        if (_status is { } s) UpdateStatus(s);
        _host.Settings.Collapsed = collapsed;
        SavePlacement();
    }

    /// <summary>Resizes around the sprite centre. <paramref name="persist"/> false is used for live preview from Settings.</summary>
    public void SetScale(double scale, bool persist)
    {
        scale = AppSettings.ClampScale(scale);
        if (_hwnd == IntPtr.Zero || Math.Abs(scale - _scale) < 0.001) { if (persist) _host.Settings.PetScale = scale; return; }
        var anchor = _collapsed ? (0.0, 0.0) : Anchor();
        _scale = scale;
        ApplyLayout();
        if (!_collapsed)
        {
            MoveTo(RectForAnchor(anchor));
            ClampIntoWorkArea();
        }
        if (persist)
        {
            _host.Settings.PetScale = scale;
            SavePlacement();
        }
    }

    private void PlaceFromSettings()
    {
        var monitors = MonitorService.GetMonitors();
        var full = Placement.Resolve(monitors, _host.Settings.Placement, BaseWidth * _scale, BaseHeight * _scale);
        var monitorScale = Placement.MonitorFor(monitors, full)?.Scale ?? Dpi;
        if (_collapsed)
        {
            double cx = full.Left + PetCenterX * _scale * monitorScale, cy = full.Top + PetCenterY * _scale * monitorScale;
            int size = (int)Math.Round(DotWindow * monitorScale);
            MoveTo(new PixelRect((int)Math.Round(cx - size / 2.0), (int)Math.Round(cy - size / 2.0), size, size));
        }
        else MoveTo(full);
        // A DPI change from the move resizes the window; clamp afterwards.
        Dispatcher.BeginInvoke(ClampIntoWorkArea, DispatcherPriority.Background);
    }

    /// <summary>After display changes: keep the pet where it was if still visible, otherwise restore it to a visible spot.</summary>
    public void EnsureVisiblePlacement()
    {
        if (_hwnd == IntPtr.Zero) return;
        var monitors = MonitorService.GetMonitors();
        if (!Placement.IsMostlyVisible(monitors, CurrentRect()))
        {
            PlaceFromSettings();
            return;
        }
        ClampIntoWorkArea();
    }

    private void ClampIntoWorkArea()
    {
        var monitors = MonitorService.GetMonitors();
        var rect = CurrentRect();
        var monitor = Placement.MonitorFor(monitors, rect) ?? monitors.FirstOrDefault(m => m.IsPrimary);
        if (monitor is null) return;
        var clamped = Placement.Clamp(rect, monitor.WorkArea);
        if (clamped != rect)
            Native.SetWindowPos(_hwnd, IntPtr.Zero, clamped.Left, clamped.Top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private PixelRect CurrentRect()
    {
        Native.GetWindowRect(_hwnd, out var r);
        return new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private void SavePlacement()
    {
        _host.Settings.Placement = Placement.Capture(MonitorService.GetMonitors(), ExpandedRect());
        _host.ScheduleSave();
    }

    // ---------------- input ----------------

    private void OnSpriteMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _host.OpenChat();
            return;
        }
        DragAndSave();
    }

    private void OnDotMouseDown(object sender, MouseButtonEventArgs e)
    {
        // A click (no movement) expands; a drag moves the dot.
        if (!DragAndSave()) SetCollapsed(false);
    }

    /// <summary>Runs the system move loop; returns true if the window actually moved.</summary>
    private bool DragAndSave()
    {
        var before = CurrentRect();
        try { DragMove(); } catch (InvalidOperationException) { return false; }
        if (CurrentRect() == before) return false;
        ClampIntoWorkArea();
        SavePlacement();
        return true;
    }

    private void OnTalkDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_host.Controller is null) return;
        _talking = true;
        TalkButton.CaptureMouse();
        _host.Controller.PushToTalkDown();
    }

    private void EndTalk()
    {
        if (!_talking) return;
        _talking = false;
        if (TalkButton.IsMouseCaptured) TalkButton.ReleaseMouseCapture();
        _host.Controller?.PushToTalkUp();
        if (!FullView.IsMouseOver) _hoverHide.Start();
    }

    private void SetHover(bool on)
    {
        Controls.Visibility = on && !_collapsed ? Visibility.Visible : Visibility.Hidden;
        HoverBackdrop.Visibility = on && !_collapsed ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------- status, captions, notices ----------------

    public void UpdateStatus(PetStatus s)
    {
        _status = s;
        MicMutedBadge.Visibility = s.MicMuted ? Visibility.Visible : Visibility.Collapsed;
        SpeakerMutedBadge.Visibility = s.SpeakerMuted ? Visibility.Visible : Visibility.Collapsed;
        OfflineBadge.Visibility = s.Connection == ConnectionState.Error ? Visibility.Visible : Visibility.Collapsed;
        SimBadge.Visibility = s.Simulated ? Visibility.Visible : Visibility.Collapsed;
        ListenRing.Visibility = s.Mic == MicState.Capturing ? Visibility.Visible : Visibility.Collapsed;
        MicSlash.Visibility = s.MicMuted ? Visibility.Visible : Visibility.Collapsed;
        SpeakerButton.Content = s.SpeakerMuted ? "" : "";
        var description = $"{_host.Settings.CompanionName} — {PetStateDeriver.Describe(s)}";
        ToolTip = _collapsed ? description + " (click to expand)" : description;
        UpdateDot(s);
        ApplyAnimation();
    }

    private void UpdateDot(PetStatus s)
    {
        var animation = PetStateDeriver.Derive(s, DateTimeOffset.UtcNow);
        var color = animation switch
        {
            PetAnimation.Listening => Color.FromRgb(0x2E, 0xCC, 0x71),
            PetAnimation.Waiting => Color.FromRgb(0xF5, 0xB0, 0x41),
            PetAnimation.Speaking => Color.FromRgb(0x2A, 0xA8, 0xD8),
            PetAnimation.Muted => Color.FromRgb(0xE7, 0x4C, 0x3C),
            PetAnimation.Offline => Color.FromRgb(0x95, 0xA5, 0xA6),
            PetAnimation.Sleeping => Color.FromRgb(0x7F, 0x9C, 0xC0),
            _ => Color.FromRgb(0x23, 0x9E, 0x8A),
        };
        DotColor.Color = color;
        DotGlow.Fill = new SolidColorBrush(color);
        DotGlow.Opacity = animation is PetAnimation.Listening or PetAnimation.Speaking ? 0.6 : 0.3;
    }

    private void ApplyAnimation()
    {
        if (_status is { } s) _animator.SetAnimation(PetStateDeriver.Derive(s, DateTimeOffset.UtcNow));
    }

    public void ShowCaption(Caption c)
    {
        if (!_host.Settings.ShowCaptions) return;
        if (c.Role == "user" && !_host.Settings.ShowUserCaptions) return;
        var text = c.Text.Trim();
        if (text.Length == 0) return;
        if (text.Length > 200) text = "…" + text[^200..];
        if (_collapsed)
        {
            DotView.ToolTip = (c.Role == "user" ? "You: " : "") + text;
            return;
        }
        BubbleText.Text = c.Role == "user" ? "You: " + text : text;
        BubbleText.FontStyle = c.Role == "user" ? FontStyles.Italic : FontStyles.Normal;
        BubbleText.Foreground = (Brush)FindResource(c.Role == "user" ? "SubtleInkBrush" : "InkBrush");
        Bubble.Background = (Brush)FindResource("BubbleBrush");
        Bubble.Visibility = Visibility.Visible;
        _bubbleHide.Stop();
        _bubbleHide.Interval = TimeSpan.FromSeconds(c.Final ? 7 : 12);
        _bubbleHide.Start();
    }

    public void ShowNotice(string message, TimeSpan? duration = null)
    {
        if (_collapsed)
        {
            DotView.ToolTip = message;
            return;
        }
        BubbleText.Text = message;
        BubbleText.FontStyle = FontStyles.Normal;
        BubbleText.Foreground = (Brush)FindResource("InkBrush");
        Bubble.Background = (Brush)FindResource("WarnBrush");
        Bubble.Visibility = Visibility.Visible;
        _bubbleHide.Stop();
        _bubbleHide.Interval = duration ?? TimeSpan.FromSeconds(5);
        _bubbleHide.Start();
    }

    private bool _renderingPaused;

    public void SetRenderingPaused(bool paused)
    {
        _renderingPaused = paused;
        UpdateAnimatorPause();
    }

    /// <summary>The sprite timer only runs while the full pet is actually visible.</summary>
    private void UpdateAnimatorPause() => _animator.SetPaused(_renderingPaused || !IsVisible || _collapsed);

    protected override void OnClosing(CancelEventArgs e)
    {
        // Alt+F4 or a stray close hides the pet; quitting is explicit (tray/menu).
        if (!_closingForReal)
        {
            e.Cancel = true;
            _host.HidePet();
        }
        base.OnClosing(e);
    }

    public void CloseForReal()
    {
        _closingForReal = true;
        Close();
    }
}
