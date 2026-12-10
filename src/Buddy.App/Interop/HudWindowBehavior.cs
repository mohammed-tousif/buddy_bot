using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Buddy.Core.Common;

namespace Buddy.App.Interop;

internal static class HudWindowBehavior
{
    // Older DWM builds reject display affinity on the UpdateLayeredWindow path WPF uses
    // for per-pixel transparency. A redirected, color-keyed HWND keeps both features available.
    internal static bool UsesColorKey => !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100);
    private const uint ColorKey = 0x00030201; // COLORREF for RGB(1, 2, 3)

    internal static void ConfigureTransparency(Window window)
    {
        window.AllowsTransparency = !UsesColorKey;
        window.Background = UsesColorKey ? new SolidColorBrush(Color.FromRgb(1, 2, 3)) : Brushes.Transparent;
    }

    internal static IntPtr Initialize(Window window, bool transparent = true, HwndSourceHook? windowHook = null)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("Initialize the HUD from SourceInitialized.");
        uint style = Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
        if (transparent && UsesColorKey) style |= Native.WS_EX_LAYERED;
        if (!Native.TryUpdateExtendedStyle(hwnd, add: style, remove: Native.WS_EX_APPWINDOW))
            Log.Warn($"Setting HUD window style failed (Win32 error {Marshal.GetLastPInvokeError()}).");

        var source = HwndSource.FromHwnd(hwnd);
        if (source is not null)
        {
            source.AddHook(NoActivate);
            if (windowHook is not null) source.AddHook(windowHook);
            window.Closed += Detach;

            void Detach(object? sender, EventArgs args)
            {
                window.Closed -= Detach;
                if (source.IsDisposed) return; // WPF also clears hooks when it destroys the HWND.
                source.RemoveHook(NoActivate);
                if (windowHook is not null) source.RemoveHook(windowHook);
            }
        }

        if (transparent && UsesColorKey &&
            !Native.SetLayeredWindowAttributes(hwnd, ColorKey, 240, Native.LWA_COLORKEY | Native.LWA_ALPHA))
            Log.Warn($"HUD transparency failed (Win32 error {Marshal.GetLastWin32Error()}).");

        window.Cursor = Cursors.Arrow;
        window.ForceCursor = true;
        return hwnd;
    }

    internal static bool ApplyContentProtection(IntPtr hwnd, bool enabled)
    {
        if (hwnd == IntPtr.Zero) return false;
        var affinity = enabled ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE;
        if (!Native.SetWindowDisplayAffinity(hwnd, affinity))
        {
            Log.Warn($"Setting HUD display affinity to 0x{affinity:X} failed (Win32 error {Marshal.GetLastWin32Error()}).");
            return false;
        }

        // Windows reports an affinity through this getter only for layered windows.
        if (Native.GetWindowDisplayAffinity(hwnd, out var actual) && actual != affinity)
        {
            Log.Warn($"HUD display affinity is 0x{actual:X} (requested 0x{affinity:X}).");
            return false;
        }
        return true;
    }

    internal static bool SetClickThrough(IntPtr hwnd, bool enabled)
    {
        if (hwnd == IntPtr.Zero) return false;
        bool succeeded = enabled
            ? Native.TryUpdateExtendedStyle(hwnd, add: Native.WS_EX_TRANSPARENT)
            : Native.TryUpdateExtendedStyle(hwnd, remove: Native.WS_EX_TRANSPARENT);
        if (!succeeded) Log.Warn($"Setting HUD click-through failed (Win32 error {Marshal.GetLastPInvokeError()}).");
        return succeeded;
    }

    private static IntPtr NoActivate(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Native.WM_MOUSEACTIVATE) return IntPtr.Zero;
        handled = true;
        return (IntPtr)Native.MA_NOACTIVATE;
    }
}
