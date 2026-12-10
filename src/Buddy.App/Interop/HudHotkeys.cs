using Buddy.Core.Common;

namespace Buddy.App.Interop;

internal interface IHotkeyWindow
{
    event Action<int>? Hotkey;
    bool RegisterHotkey(int id, uint modifiers, uint key);
    void UnregisterHotkey(int id);
}

/// <summary>Toggle shortcuts use separate registrations from the hold-to-talk shortcut.</summary>
internal sealed class HudHotkeys : IDisposable
{
    private const int VisibilityId = 0xB0D2, ClickThroughId = 0xB0D3;
    internal const string VisibilityGesture = "Ctrl+Shift+H", ClickThroughGesture = "Ctrl+Shift+L";
    private const uint Modifiers = Native.MOD_CONTROL | Native.MOD_SHIFT;

    private readonly IHotkeyWindow _window;
    private readonly Action _toggleVisibility;
    private readonly Action _toggleClickThrough;
    private bool _disposed;

    public HudHotkeys(IHotkeyWindow window, Action toggleVisibility, Action toggleClickThrough)
    {
        _window = window;
        _toggleVisibility = toggleVisibility;
        _toggleClickThrough = toggleClickThrough;
        VisibilityRegistered = Register(VisibilityId, 'H', VisibilityGesture);
        ClickThroughRegistered = Register(ClickThroughId, 'L', ClickThroughGesture);
        _window.Hotkey += OnHotkey;
    }

    public bool VisibilityRegistered { get; }
    public bool ClickThroughRegistered { get; }

    internal static bool IsReserved(uint modifiers, int virtualKey) =>
        modifiers == Modifiers && virtualKey is 'H' or 'L';

    private bool Register(int id, uint key, string gesture)
    {
        if (_window.RegisterHotkey(id, Modifiers | Native.MOD_NOREPEAT, key)) return true;
        Log.Warn($"Couldn't register HUD hotkey {gesture} (Win32 error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}).");
        return false;
    }

    private void OnHotkey(int id)
    {
        if (id == VisibilityId && VisibilityRegistered) _toggleVisibility();
        if (id == ClickThroughId && ClickThroughRegistered) _toggleClickThrough();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _window.Hotkey -= OnHotkey;
        if (VisibilityRegistered) _window.UnregisterHotkey(VisibilityId);
        if (ClickThroughRegistered) _window.UnregisterHotkey(ClickThroughId);
    }
}
