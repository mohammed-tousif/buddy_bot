using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    private const double BaseWidth = 210, BaseHeight = 258;
    private const double PetCenterX = 105, PetCenterY = 177; // centre of the sprite inside the unscaled layout
    private const double DotWindow = 34;

    private readonly AppHost _host;
    private readonly SpriteAnimator _animator;
    private readonly EyeTracker _eyeTracker;
    private readonly DispatcherTimer _bubbleHide;
    private readonly DispatcherTimer _animationRefresh;
    private readonly DispatcherTimer _dragTimer;
    private PetStatus? _status;
    private IntPtr _hwnd;
    private RingMenu? _ring;
    private HudMenu? _menu;
    private bool _contentProtectionApplied;
    private EventHandler? _dragHandler;
    private bool _eyesLive;
    private bool _closingForReal;
    private bool _collapsed;
    private double _scale = 1.0;

    internal PetWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        HudWindowBehavior.ConfigureTransparency(this);
        if (!HudWindowBehavior.UsesColorKey) Root.Opacity = 0.94;
        ToolTipOpening += (_, e) => e.Handled = _host.Settings.ContentProtection;

        _dragTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        _animator = new SpriteAnimator(Sprite, () => _host.Playback.Level);
        _eyeTracker = new EyeTracker(Eyes);
        _animator.PoseChanged += pose =>
        {
            // Awake frames get live eyes; sleeping/offline frames have their eyes drawn in the sprite.
            _eyesLive = pose is not null;
            Eyes.Visibility = _eyesLive ? Visibility.Visible : Visibility.Collapsed;
            if (pose is { } p) Eyes.Pose = p;
            Eyes.Dim = _animator!.Animation == PetAnimation.Muted;
            UpdateAnimatorPause();
        };
        _scale = AppSettings.ClampScale(host.Settings.PetScale);
        _collapsed = host.Settings.Collapsed;
        ApplyLayout();

        _bubbleHide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _bubbleHide.Tick += (_, _) => { _bubbleHide.Stop(); Bubble.Visibility = Visibility.Collapsed; };
        // Re-derives time-based animation (sleeping) once a minute; cheap and avoids a fast polling loop.
        _animationRefresh = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(60) };
        _animationRefresh.Tick += (_, _) => ApplyAnimation();
        _animationRefresh.Start();

        SourceInitialized += OnSourceInitialized;
        ContentRendered += (_, _) =>
        {
            if (_host.Settings.ContentProtection && !_contentProtectionApplied)
                SetContentProtection(true, showFailure: true);
        };
        Sprite.MouseLeftButtonDown += OnSpriteMouseDown;
        Sprite.MouseRightButtonUp += (_, e) => { e.Handled = true; _host.ShowMenu(_hwnd, fromHud: true); };
        Bubble.MouseLeftButtonUp += (_, _) => Bubble.Visibility = Visibility.Collapsed;
        Bubble.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            try
            {
                Clipboard.SetText(BubbleText.Text);
                BubbleText.Text += "  ✓ copied";
            }
            catch (COMException) { }
        };
        DotView.MouseLeftButtonDown += OnDotMouseDown;
        DotView.MouseRightButtonUp += (_, e) => { e.Handled = true; _host.ShowMenu(_hwnd, fromHud: true); };

        LiveBadge.MouseLeftButtonUp += (_, e) => { e.Handled = true; _host.ToggleLiveShare(); };
        AttachedBadge.MouseLeftButtonUp += (_, e) => { e.Handled = true; _host.Controller?.ClearScreenFrame(); };
        IsVisibleChanged += (_, _) =>
        {
            UpdateAnimatorPause();
            if (!IsVisible) CloseHudInteractions();
        };
        ThemeManager.Changed += RefreshBubbleTheme;
    }

    // ---------------- ring menu ----------------

    /// <summary>Opens or closes the ring of options around Buddy.</summary>
    public void ToggleRing()
    {
        if (_ring is not null) { CloseRing(); return; }
        if (_collapsed || _hwnd == IntPtr.Zero || IsClickThrough) return;
        _menu?.Close();
        var anchor = Anchor();
        var s = _status;
        var controller = _host.Controller;
        bool talking = s is { Activity: ActivityState.Speaking or ActivityState.Waiting };
        var items = new List<RingItem>
        {
            new("", $"Hold to talk ({_host.Settings.PushToTalkHotkey})", Accent: true,
                OnPress: () => controller?.PushToTalkDown(), OnRelease: () => controller?.PushToTalkUp()),
            new("", s?.MicMuted == true ? "Unmute microphone" : "Mute microphone", _host.ToggleMic, Active: s?.MicMuted == true, Slashed: true),
            new(s?.SpeakerMuted == true ? "" : "", s?.SpeakerMuted == true ? "Unmute speaker" : "Mute speaker", _host.ToggleSpeaker, Active: s?.SpeakerMuted == true),
        };
        if (talking) items.Add(new("", "Stop answer", () => controller?.StopResponse()));
        items.AddRange(
        [
            new("", "Look at my screen", () => _ = _host.LookAtScreenOnceAsync()),
            new("", s?.LiveSharing == true ? "Stop sharing screen" : "Share screen live", _host.ToggleLiveShare, Active: s?.LiveSharing == true),
            new("", "Type / chat", _host.OpenChat),
            new("", "Shrink to a dot", () => SetCollapsed(true)),
            new("", "What I remember", _host.OpenMemory),
            new("", "Settings", _host.OpenSettings),
        ]);
        _ring = new RingMenu(items, new Point(anchor.X, anchor.Y), _scale, _host.Settings.ContentProtection);
        _ring.Closed += (_, _) => _ring = null;
        _ring.Show();
    }

    /// <summary>Preview tooling only: renders Buddy in several states with the eyes looking around, and the ring.</summary>
    internal async Task RenderPreviewAsync(string petPath, string ringPath)
    {
        SetRenderingPaused(true);
        var shots = new (PetAnimation Anim, Vector Look, string Label)[]
        {
            (PetAnimation.Idle, new Vector(5, 0), "looks right"),
            (PetAnimation.Idle, new Vector(-3.5, -3.5), "looks up-left"),
            (PetAnimation.Listening, new Vector(0, 3.2), "listening"),
            (PetAnimation.Speaking, new Vector(-3, 1), "speaking"),
            (PetAnimation.Waiting, new Vector(2.5, -2.5), "thinking"),
            (PetAnimation.Muted, new Vector(2, 1), "muted"),
            (PetAnimation.Sleeping, default, "sleeping"),
        };
        double w = PetArea.ActualWidth, h = PetArea.ActualHeight;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle((Brush)FindResource("Theme.Background"), null, new Rect(0, 0, w * shots.Length, h + 24));
            for (int i = 0; i < shots.Length; i++)
            {
                _animator.SetAnimation(shots[i].Anim);
                Eyes.Look = shots[i].Look;
                Eyes.Openness = 1;
                dc.DrawImage(Snapshot(PetArea), new Rect(i * w, 0, w, h));
                var label = new FormattedText(shots[i].Label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 12, (Brush)FindResource("Theme.TextSecondary"), 1.25);
                dc.DrawText(label, new Point(i * w + (w - label.Width) / 2, h + 4));
            }
        }
        var strip = new RenderTargetBitmap((int)(w * shots.Length * 1.25), (int)((h + 24) * 1.25), 120, 120, PixelFormats.Pbgra32);
        strip.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(strip));
        await using (var fs = System.IO.File.Create(petPath)) enc.Save(fs);

        // Ring around Buddy, laid out for the middle of the screen (full circle), rendered off-screen.
        var area = SystemParameters.WorkArea;
        double dpi = Dpi;
        var items = new List<RingItem>
        {
            new("", "Hold to talk", Accent: true, OnPress: () => { }, OnRelease: () => { }),
            new("", "Mute microphone", () => { }, Slashed: true),
            new("", "Mute speaker", () => { }),
            new("", "Stop answer", () => { }),
            new("", "Look at my screen", () => { }),
            new("", "Share screen live", () => { }, Active: true),
            new("", "Type / chat", () => { }),
            new("", "Shrink to a dot", () => { }),
            new("", "What I remember", () => { }),
            new("", "Settings", () => { }),
        };
        var ring = new RingMenu(items, new Point(area.Width / 2 * dpi, area.Height / 2 * dpi), _scale, false) { Offscreen = true };
        ring.Show();
        await Task.Delay(400);
        _animator.SetAnimation(PetAnimation.Idle);
        Eyes.Look = new Vector(0, -1);
        var petShot = Snapshot(PetArea);
        var composed = new DrawingVisual();
        using (var dc = composed.RenderOpen())
        {
            dc.DrawRectangle((Brush)FindResource("Theme.Background"), null, new Rect(0, 0, ring.ActualWidth, ring.ActualHeight));
            dc.DrawImage(petShot, new Rect(ring.ActualWidth / 2 - w * _scale / 2, ring.ActualHeight / 2 - h * _scale / 2, w * _scale, h * _scale));
            dc.DrawRectangle(new VisualBrush((Visual)ring.Content), null, new Rect(0, 0, ring.ActualWidth, ring.ActualHeight));
        }
        var ringBmp = new RenderTargetBitmap((int)(ring.ActualWidth * 1.25), (int)(ring.ActualHeight * 1.25), 120, 120, PixelFormats.Pbgra32);
        ringBmp.Render(composed);
        var enc2 = new PngBitmapEncoder();
        enc2.Frames.Add(BitmapFrame.Create(ringBmp));
        await using (var fs = System.IO.File.Create(ringPath)) enc2.Save(fs);
        ring.Close();
        SetRenderingPaused(false);
    }

    /// <summary>Renders an element at its own origin (rendering it directly would keep its offset inside the window).</summary>
    private static RenderTargetBitmap Snapshot(FrameworkElement element)
    {
        element.UpdateLayout();
        var size = new Size(element.ActualWidth, element.ActualHeight);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None }, null, new Rect(size));
        var bmp = new RenderTargetBitmap((int)(size.Width * 2), (int)(size.Height * 2), 192, 192, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    public void CloseRing()
    {
        var ring = _ring;
        _ring = null;
        ring?.Close();
    }

    private void RefreshBubbleTheme()
    {
        Bubble.SetResourceReference(Border.BackgroundProperty, Bubble.Tag as string == "warn" ? "Theme.Warn" : "Theme.FlyoutBackground");
    }

    public bool IsCollapsed => _collapsed;
    public double PetScale => _scale;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = HudWindowBehavior.Initialize(this, windowHook: WndProc);
        SetContentProtection(_host.Settings.ContentProtection);
        PlaceFromSettings();
        _animator.SetAnimation(PetAnimation.Idle);
        UpdateAnimatorPause();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_DPICHANGED) Dispatcher.BeginInvoke(EnsureVisiblePlacement, DispatcherPriority.Background);
        return IntPtr.Zero;
    }

    public bool IsClickThrough { get; private set; }

    public void ToggleClickThrough()
    {
        bool enabled = !IsClickThrough;
        if (_hwnd == IntPtr.Zero || !HudWindowBehavior.SetClickThrough(_hwnd, enabled)) return;
        IsClickThrough = enabled;
        if (enabled) CloseHudInteractions();
    }

    internal void ShowHudMenu(IEnumerable<PopupMenu.Item> items, Action<int> select)
    {
        CloseHudInteractions();
        var menu = _menu = new HudMenu(items, _host.Settings.ContentProtection, select);
        menu.Closed += (_, _) => _menu = null;
        menu.Show();
    }

    private void CloseHudInteractions()
    {
        StopDrag();
        _menu?.Close();
        CloseRing();
    }

    public void SetContentProtection(bool enabled, bool showFailure = false)
    {
        if (_hwnd == IntPtr.Zero) return;
        _menu?.Close();
        CloseRing();
        _contentProtectionApplied = HudWindowBehavior.ApplyContentProtection(_hwnd, enabled);
        if (enabled && !_contentProtectionApplied && showFailure)
            ShowNotice("Windows could not enable Presenter Privacy Mode.", TimeSpan.FromSeconds(10));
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
            CloseRing();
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
        if (_hwnd == IntPtr.Zero) return;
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
            CloseHudInteractions();
            _host.OpenChat();
            return;
        }
        bool ringWasOpen = _ring is not null;
        CloseHudInteractions();
        BeginDrag(() => { if (!ringWasOpen) ToggleRing(); });
    }

    private void OnDotMouseDown(object sender, MouseButtonEventArgs e)
    {
        CloseHudInteractions();
        BeginDrag(() => SetCollapsed(false));
    }

    // Poll only while the button is down so dragging works across windows without activating the HUD or
    // relying on mouse capture, which is limited for background windows.
    private void BeginDrag(Action onClick)
    {
        if (!Native.GetCursorPos(out var start)) return;
        var original = CurrentRect();
        bool moved = false;
        _dragTimer.Tick += TrackPointer;
        _dragTimer.Start();

        void TrackPointer(object? sender, EventArgs e)
        {
            if ((Native.GetAsyncKeyState(Native.VK_LBUTTON) & 0x8000) == 0)
            {
                StopDrag();
                if (moved)
                {
                    ClampIntoWorkArea();
                    SavePlacement();
                }
                else onClick();
                return;
            }
            if (!Native.GetCursorPos(out var current)) return;
            int dx = current.X - start.X, dy = current.Y - start.Y;
            if (!moved && Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance * Dpi &&
                          Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance * Dpi) return;
            moved = true;
            Native.SetWindowPos(_hwnd, IntPtr.Zero, original.Left + dx, original.Top + dy, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        _dragHandler = TrackPointer;
    }

    private void StopDrag()
    {
        _dragTimer.Stop();
        _dragTimer.Tick -= _dragHandler;
        _dragHandler = null;
    }

    // ---------------- status, captions, notices ----------------

    public void UpdateStatus(PetStatus s)
    {
        _status = s;
        MicMutedBadge.Visibility = s.MicMuted ? Visibility.Visible : Visibility.Collapsed;
        SpeakerMutedBadge.Visibility = s.SpeakerMuted ? Visibility.Visible : Visibility.Collapsed;
        OfflineBadge.Visibility = s.Connection == ConnectionState.Error ? Visibility.Visible : Visibility.Collapsed;
        SimBadge.Visibility = s.Simulated ? Visibility.Visible : Visibility.Collapsed;
        LiveBadge.Visibility = s.LiveSharing ? Visibility.Visible : Visibility.Collapsed;
        AttachedBadge.Visibility = s.ScreenAttached && !s.LiveSharing ? Visibility.Visible : Visibility.Collapsed;
        ListenRing.Visibility = s.Mic == MicState.Capturing ? Visibility.Visible : Visibility.Collapsed;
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
            PetAnimation.Speaking => Color.FromRgb(0x3B, 0x82, 0xF6),
            PetAnimation.Muted => Color.FromRgb(0xE7, 0x4C, 0x3C),
            PetAnimation.Offline => Color.FromRgb(0x95, 0xA5, 0xA6),
            PetAnimation.Sleeping => Color.FromRgb(0x7F, 0x9C, 0xC0),
            _ => Color.FromRgb(0x1F, 0xB3, 0xCB),
        };
        DotColor.Color = color;
        DotGlow.Fill = new SolidColorBrush(color);
        DotGlow.Opacity = animation is PetAnimation.Listening or PetAnimation.Speaking ? 0.6 : 0.3;
        if (s.LiveSharing)
        {
            // A red halo keeps screen sharing visible even when Buddy is shrunk to a dot.
            DotGlow.Fill = new SolidColorBrush(Color.FromRgb(0xE7, 0x4C, 0x3C));
            DotGlow.Opacity = 0.75;
        }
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
        BubbleText.SetResourceReference(TextBlock.ForegroundProperty, c.Role == "user" ? "Theme.TextSecondary" : "Theme.Text");
        Bubble.Tag = "caption";
        RefreshBubbleTheme();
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
        BubbleText.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Text");
        Bubble.Tag = "warn";
        RefreshBubbleTheme();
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

    /// <summary>The sprite timer and eye tracking only run while the full pet is actually visible.</summary>
    private void UpdateAnimatorPause()
    {
        bool paused = _renderingPaused || !IsVisible || _collapsed;
        _animator.SetPaused(paused);
        _eyeTracker.SetActive(!paused && _eyesLive);
    }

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

    protected override void OnClosed(EventArgs e)
    {
        _hwnd = IntPtr.Zero;
        _bubbleHide.Stop();
        _animationRefresh.Stop();
        CloseHudInteractions();
        SetRenderingPaused(true);
        ThemeManager.Changed -= RefreshBubbleTheme;
        base.OnClosed(e);
    }

    public void CloseForReal()
    {
        _closingForReal = true;
        Close();
    }
}
