using System.Runtime.InteropServices;
using Buddy.App.Interop;

namespace Buddy.Tests;

public sealed class HudInteropTests
{
    [Theory]
    [InlineData('H')]
    [InlineData('L')]
    public void A_conflicting_shortcut_does_not_disable_the_other_or_unregister_a_foreign_hotkey(char conflict)
    {
        var window = new FakeHotkeyWindow(conflict);
        int visibility = 0, clickThrough = 0;
        using var hotkeys = new HudHotkeys(window, () => visibility++, () => clickThrough++);
        var h = window.Requests['H'];
        var l = window.Requests['L'];
        Assert.NotEqual(h.Id, l.Id);
        Assert.Equal((uint)0x4006, h.Modifiers);
        Assert.Equal(h.Modifiers, l.Modifiers);
        Assert.Equal(conflict != 'H', hotkeys.VisibilityRegistered);
        Assert.Equal(conflict != 'L', hotkeys.ClickThroughRegistered);

        window.Dispatch(h.Id);
        window.Dispatch(l.Id);
        Assert.Equal(conflict == 'H' ? (0, 1) : (1, 0), (visibility, clickThrough));

        hotkeys.Dispose();
        hotkeys.Dispose();
        window.Dispatch(h.Id);
        window.Dispatch(l.Id);
        Assert.Equal(conflict == 'H' ? (0, 1) : (1, 0), (visibility, clickThrough));
        Assert.Equal([conflict == 'H' ? l.Id : h.Id], window.Unregistered);
    }

    [Fact]
    public void Win32_layout_and_flag_values_match_the_desktop_ABI()
    {
        Assert.Equal(8, Marshal.SizeOf<Native.POINT>());
        Assert.Equal(16, Marshal.SizeOf<Native.RECT>());
        Assert.Equal(104, Marshal.SizeOf<Native.MONITORINFOEX>());
        Assert.Equal(0x00000008, Native.WS_EX_TOPMOST);
        Assert.Equal(0x08000000, Native.WS_EX_NOACTIVATE);
        Assert.Equal(0x00000080, Native.WS_EX_TOOLWINDOW);
        Assert.Equal(0x00000020, Native.WS_EX_TRANSPARENT);
        Assert.Equal(0x00000011u, Native.WDA_EXCLUDEFROMCAPTURE);
    }

    public static bool IsWindows => OperatingSystem.IsWindows();

    [Fact(SkipUnless = nameof(IsWindows), Skip = "Requires a Windows desktop ABI.")]
    public void Windows_x64_style_updates_keep_existing_bits_and_distinguish_zero_from_failure()
    {
        Assert.Equal(8, IntPtr.Size);
        Assert.False(Native.TryUpdateExtendedStyle(IntPtr.Zero, add: Native.WS_EX_TOOLWINDOW));

        var hwnd = CreateWindowExW(0, "Static", "BuddyBot interop test", Native.WS_POPUP,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Assert.True(hwnd != IntPtr.Zero, $"CreateWindowExW failed: {Marshal.GetLastPInvokeError()}");
        try
        {
            Assert.True(Native.TryGetExtendedStyle(hwnd, out var initial));
            const uint tool = Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            Assert.True(Native.TryUpdateExtendedStyle(hwnd, add: tool));
            Assert.True(Native.TryUpdateExtendedStyle(hwnd, add: Native.WS_EX_TRANSPARENT));
            Assert.True(Native.TryGetExtendedStyle(hwnd, out var locked));
            Assert.Equal(initial | tool | Native.WS_EX_TRANSPARENT, locked);
            Assert.True(Native.TryUpdateExtendedStyle(hwnd, remove: Native.WS_EX_TRANSPARENT));
            Assert.True(Native.TryGetExtendedStyle(hwnd, out var restored));
            Assert.Equal((initial | tool) & ~((uint)Native.WS_EX_TRANSPARENT), restored);
        }
        finally { DestroyWindow(hwnd); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint extendedStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    private sealed class FakeHotkeyWindow(char conflictingKey) : IHotkeyWindow
    {
        public event Action<int>? Hotkey;
        public Dictionary<uint, (int Id, uint Modifiers)> Requests { get; } = [];
        public List<int> Unregistered { get; } = [];
        public bool RegisterHotkey(int id, uint modifiers, uint key)
        {
            Requests.Add(key, (id, modifiers));
            return key != conflictingKey;
        }
        public void UnregisterHotkey(int id) => Unregistered.Add(id);
        public void Dispatch(int id) => Hotkey?.Invoke(id);
    }
}
