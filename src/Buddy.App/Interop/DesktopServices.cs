using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using Buddy.Core.Common;
using Buddy.Core.Desktop;
using Microsoft.Win32;

namespace Buddy.App.Interop;

/// <summary>Enumerates displays in physical pixels with their work areas and DPI scale.</summary>
internal static class MonitorService
{
    public static List<MonitorDesc> GetMonitors()
    {
        var list = new List<MonitorDesc>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref Native.RECT _, IntPtr _) =>
        {
            var info = new Native.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFOEX>() };
            if (!Native.GetMonitorInfo(h, ref info)) return true;
            double scale = Native.GetDpiForMonitor(h, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;
            list.Add(new MonitorDesc(info.szDevice, ToRect(info.rcMonitor), ToRect(info.rcWork), (info.dwFlags & 1) != 0, scale));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static PixelRect ToRect(Native.RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
}

/// <summary>
/// Global hold-to-talk hotkey. RegisterHotKey reports only the press, so release is detected by polling the key
/// state every 30 ms while held (no low-level keyboard hook is installed).
/// </summary>
internal sealed class HotkeyService : IDisposable
{
    private const int HotkeyId = 0xB0D1;
    private readonly SystemMessageWindow _window;
    private readonly DispatcherTimer _poll;
    private int _vk;
    private bool _registered;
    private bool _held;

    public HotkeyService(SystemMessageWindow window)
    {
        _window = window;
        _poll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
        _poll.Tick += (_, _) =>
        {
            if ((Native.GetAsyncKeyState(_vk) & 0x8000) != 0) return;
            _poll.Stop();
            _held = false;
            Released?.Invoke();
        };
        window.Hotkey += OnHotkey;
    }

    private void OnHotkey(int id)
    {
        if (id != HotkeyId || !_registered || _held) return;
        _held = true;
        Pressed?.Invoke();
        _poll.Start();
    }

    public event Action? Pressed;
    public event Action? Released;

    public string? CurrentGesture { get; private set; }

    public bool Register(string gesture)
    {
        if (_registered && string.Equals(CurrentGesture, gesture, StringComparison.OrdinalIgnoreCase)) return true;
        Unregister();
        if (!TryParse(gesture, out var mods, out var vk) || HudHotkeys.IsReserved(mods, vk))
        {
            Log.Warn($"Unrecognized hotkey '{gesture}'");
            return false;
        }
        _vk = vk;
        _registered = Native.RegisterHotKey(_window.Handle, HotkeyId, mods | Native.MOD_NOREPEAT, (uint)vk);
        if (!_registered) Log.Warn($"Hotkey '{gesture}' is in use by another application");
        CurrentGesture = _registered ? gesture : null;
        return _registered;
    }

    public void Unregister()
    {
        if (_registered) Native.UnregisterHotKey(_window.Handle, HotkeyId);
        _registered = false;
        CurrentGesture = null;
        if (_held) { _held = false; _poll.Stop(); Released?.Invoke(); }
    }

    public static bool TryParse(string gesture, out uint modifiers, out int vk)
    {
        modifiers = 0;
        vk = 0;
        foreach (var raw in gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= Native.MOD_CONTROL; break;
                case "alt": modifiers |= Native.MOD_ALT; break;
                case "shift": modifiers |= Native.MOD_SHIFT; break;
                case "win" or "windows": modifiers |= Native.MOD_WIN; break;
                default:
                    if (!Enum.TryParse<Key>(raw, ignoreCase: true, out var key)) return false;
                    vk = KeyInterop.VirtualKeyFromKey(key);
                    break;
            }
        }
        return vk != 0 && modifiers != 0;
    }

    public void Dispose()
    {
        _window.Hotkey -= OnHotkey;
        Unregister();
    }
}

/// <summary>Single instance per user session; a second launch asks the first to show the pet.</summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private RegisteredWaitHandle? _wait;

    public SingleInstance(string name)
    {
        _mutex = new Mutex(initiallyOwned: true, $@"Local\{name}.Instance", out bool created);
        IsFirst = created;
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.Activate");
    }

    public bool IsFirst { get; }

    public void SignalFirstInstance() => _activate.Set();

    public void ListenForActivation(Action onActivate) =>
        _wait = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => onActivate(), null, Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        _wait?.Unregister(null);
        _activate.Dispose();
        if (IsFirst) _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}

/// <summary>Optional launch at Windows sign-in via the per-user Run key (off by default).</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "BuddyBot";

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --autostart");
            else if (key.GetValue(ValueName) is not null) key.DeleteValue(ValueName);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Error("Could not update launch-at-sign-in", ex);
        }
    }
}
