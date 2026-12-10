using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Buddy.App.Interop;

namespace Buddy.App;

/// <summary>Mouse-operated HUD menu that leaves keyboard input with the foreground window.</summary>
internal sealed class HudMenu : Window
{
    private readonly DispatcherTimer _pointerCheck = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(200),
    };
    private IntPtr _hwnd;

    internal HudMenu(IEnumerable<PopupMenu.Item> items, bool contentProtection, Action<int> select)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        var rows = new StackPanel { Margin = new Thickness(4) };
        foreach (var item in items)
        {
            if (item.Id == 0) { rows.Children.Add(new Separator()); continue; }
            var button = new Button
            {
                Content = (item.Checked ? "✓  " : "     ") + item.Text,
                IsEnabled = item.Enabled,
                Focusable = false,
                ClickMode = ClickMode.Press,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(6, 2, 6, 2),
                MinHeight = 22,
            };
            button.Click += (_, _) => { Close(); select(item.Id); };
            rows.Children.Add(button);
        }
        var scroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        Content = scroll;
        SetResourceReference(BackgroundProperty, "Theme.FlyoutBackground");
        Native.GetCursorPos(out var cursor);
        var workArea = MonitorService.GetMonitors().FirstOrDefault(m => m.WorkArea.Contains(cursor.X, cursor.Y))?.WorkArea;

        SourceInitialized += (_, _) =>
        {
            _hwnd = HudWindowBehavior.Initialize(this, transparent: false);
            if (contentProtection) HudWindowBehavior.ApplyContentProtection(_hwnd, true);
            Native.SetWindowPos(_hwnd, IntPtr.Zero, cursor.X, cursor.Y, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            if (workArea is { } area)
                scroll.MaxHeight = Math.Max(22, (area.Height - 12) / VisualTreeHelper.GetDpi(this).DpiScaleY);
        };
        Loaded += (_, _) =>
        {
            if (workArea is { } area && Native.GetWindowRect(_hwnd, out var rect))
            {
                int left = Math.Max(area.Left, Math.Min(cursor.X, area.Right - (rect.Right - rect.Left)));
                int top = Math.Max(area.Top, Math.Min(cursor.Y, area.Bottom - (rect.Bottom - rect.Top)));
                Native.SetWindowPos(_hwnd, IntPtr.Zero, left, top, 0, 0,
                    Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            }
            _pointerCheck.Start();
        };
        _pointerCheck.Tick += CheckPointer;
        Closed += (_, _) =>
        {
            _pointerCheck.Stop();
            _pointerCheck.Tick -= CheckPointer;
            _hwnd = IntPtr.Zero;
        };
    }

    private void CheckPointer(object? sender, EventArgs e)
    {
        if (_hwnd != IntPtr.Zero && Native.GetCursorPos(out var pointer) && Native.GetWindowRect(_hwnd, out var bounds) &&
            (pointer.X < bounds.Left || pointer.X >= bounds.Right || pointer.Y < bounds.Top || pointer.Y >= bounds.Bottom))
            Close();
    }
}
