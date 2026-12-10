using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Buddy.Core.Common;

namespace Buddy.App.Interop;

/// <summary>
/// Hidden top-level window that receives tray callbacks, the global hotkey, display/work-area changes and session
/// lock notifications. Top-level (not message-only) so it also gets the TaskbarCreated broadcast after Explorer restarts.
/// </summary>
internal sealed class SystemMessageWindow : IDisposable, IHotkeyWindow
{
    public const int TrayCallbackMessage = Native.WM_APP + 1;
    private readonly HwndSource _source;
    private readonly int _taskbarCreated;

    public SystemMessageWindow()
    {
        var p = new HwndSourceParameters("BuddyBot.Messages")
        {
            Width = 0,
            Height = 0,
            WindowStyle = Native.WS_POPUP, // never shown
            ExtendedWindowStyle = Native.WS_EX_TOOLWINDOW,
        };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
        _taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
        if (!Native.WTSRegisterSessionNotification(Handle, 0)) Log.Warn("Session notifications unavailable");
    }

    public IntPtr Handle => _source.Handle;

    public bool RegisterHotkey(int id, uint modifiers, uint key) =>
        Native.RegisterHotKey(Handle, id, modifiers, key);

    public void UnregisterHotkey(int id) => Native.UnregisterHotKey(Handle, id);

    public event Action<int>? TrayEvent;
    public event Action? TaskbarCreated;
    public event Action<int>? Hotkey;
    public event Action? DisplayChanged;
    public event Action<bool>? SessionLockChanged;
    /// <summary>Windows light/dark app mode changed.</summary>
    public event Action? ThemeChanged;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case TrayCallbackMessage:
                TrayEvent?.Invoke(unchecked((int)(long)lParam) & 0xFFFF);
                handled = true;
                break;
            case Native.WM_HOTKEY:
                Hotkey?.Invoke((int)wParam);
                handled = true;
                break;
            case Native.WM_DISPLAYCHANGE:
                DisplayChanged?.Invoke();
                break;
            case Native.WM_SETTINGCHANGE when (int)wParam == Native.SPI_SETWORKAREA:
                DisplayChanged?.Invoke();
                break;
            case Native.WM_SETTINGCHANGE when lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet":
                ThemeChanged?.Invoke();
                break;
            case Native.WM_WTSSESSION_CHANGE:
                if ((int)wParam == Native.WTS_SESSION_LOCK) SessionLockChanged?.Invoke(true);
                else if ((int)wParam == Native.WTS_SESSION_UNLOCK) SessionLockChanged?.Invoke(false);
                break;
            default:
                if (msg == _taskbarCreated && _taskbarCreated != 0) TaskbarCreated?.Invoke();
                break;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_source.IsDisposed) return;
        Native.WTSUnRegisterSessionNotification(Handle);
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}

/// <summary>Notification-area icon with a native popup menu (no WinForms dependency).</summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;

    private readonly SystemMessageWindow _window;
    private readonly IntPtr _icon;
    private readonly bool _ownsIcon;
    private string _tooltip = "Buddy";
    private bool _added;
    private bool _disposed;

    public TrayIcon(SystemMessageWindow window, string iconPath)
    {
        _window = window;
        int size = Native.GetSystemMetricsForDpi(Native.SM_CXSMICON, Native.GetDpiForSystem());
        _icon = File.Exists(iconPath) ? Native.LoadImage(IntPtr.Zero, iconPath, Native.IMAGE_ICON, size, size, Native.LR_LOADFROMFILE) : IntPtr.Zero;
        _ownsIcon = _icon != IntPtr.Zero;
        if (_icon == IntPtr.Zero) _icon = Native.LoadIcon(IntPtr.Zero, (IntPtr)32512); // IDI_APPLICATION
        window.TaskbarCreated += OnTaskbarCreated;
        window.TrayEvent += OnTrayEvent;
        Show();
    }

    public event Action? LeftClick;
    public event Action? MenuRequested;

    public void SetTooltip(string text)
    {
        _tooltip = text.Length > 120 ? text[..120] : text;
        if (_added) Notify(NIM_MODIFY);
    }

    private void OnTaskbarCreated() { _added = false; Show(); }

    private void Show()
    {
        if (_added) return;
        _added = Notify(NIM_ADD);
        if (!_added) Log.Warn("Tray icon could not be added");
    }

    private void OnTrayEvent(int message)
    {
        if (message == Native.WM_LBUTTONUP) LeftClick?.Invoke();
        else if (message is Native.WM_RBUTTONUP or Native.WM_CONTEXTMENU) MenuRequested?.Invoke();
    }

    private bool Notify(uint action)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _window.Handle,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = SystemMessageWindow.TrayCallbackMessage,
            hIcon = _icon,
            szTip = _tooltip,
            szInfo = "",
            szInfoTitle = "",
        };
        return Shell_NotifyIcon(action, ref data);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _window.TaskbarCreated -= OnTaskbarCreated;
        _window.TrayEvent -= OnTrayEvent;
        if (_added) Notify(NIM_DELETE);
        _added = false;
        if (_ownsIcon) Native.DestroyIcon(_icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATAW data);
}

/// <summary>A native popup menu shown at the cursor. Returns the chosen command id, or 0.</summary>
internal static class PopupMenu
{
    public sealed record Item(int Id, string Text, bool Checked = false, bool Enabled = true)
    {
        public static readonly Item Separator = new(0, "-");
    }

    public static int Show(IntPtr owner, IEnumerable<Item> items)
    {
        var menu = Native.CreatePopupMenu();
        if (menu == IntPtr.Zero) return 0;
        try
        {
            foreach (var item in items)
            {
                if (item.Text == "-") { Native.AppendMenu(menu, Native.MF_SEPARATOR, UIntPtr.Zero, null); continue; }
                uint flags = Native.MF_STRING | (item.Checked ? Native.MF_CHECKED : 0) | (item.Enabled ? 0 : Native.MF_GRAYED);
                Native.AppendMenu(menu, flags, (UIntPtr)item.Id, item.Text);
            }
            if (!Native.GetCursorPos(out var pt)) return 0;
            // Required so the menu closes when clicking elsewhere (documented TrackPopupMenu behavior).
            Native.SetForegroundWindow(owner);
            int cmd = Native.TrackPopupMenuEx(menu, Native.TPM_RETURNCMD | Native.TPM_RIGHTBUTTON | Native.TPM_NONOTIFY | Native.TPM_BOTTOMALIGN, pt.X, pt.Y, owner, IntPtr.Zero);
            Native.PostMessage(owner, Native.WM_NULL, IntPtr.Zero, IntPtr.Zero);
            return cmd;
        }
        finally
        {
            Native.DestroyMenu(menu);
        }
    }
}
