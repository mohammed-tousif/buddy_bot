using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Buddy.App.Interop;
using Buddy.Core.Common;
using Buddy.Core.Desktop;
using Buddy.Core.Vision;

namespace Buddy.App;

/// <summary>
/// Developer self-test (--capture-selftest &lt;outDir&gt;): opens its OWN topmost window with known text, captures it with
/// both capture paths (PrintWindow and screen BitBlt), checks the blocklist, saves the two JPEGs of that test window
/// only, logs the results and exits. It never captures the user's other windows.
/// </summary>
internal static class CaptureSelfTest
{
    public static async Task RunAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var window = new Window
        {
            Title = "Buddy capture self-test",
            Width = 640,
            Height = 300,
            Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = Brushes.White,
            Content = new System.Windows.Controls.TextBlock
            {
                Text = "CAPTURE TEST\nCode word: MARIGOLD 8642",
                FontSize = 36,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.DarkSlateBlue,
                Margin = new Thickness(30),
            },
        };
        window.Show();
        await Task.Delay(800);
        var hwnd = new WindowInteropHelper(window).Handle;
        var policy = new CapturePolicy();

        Native.GetWindowRect(hwnd, out var r);
        var bounds = new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        var asWindow = new CaptureTarget(CaptureKind.Window, hwnd, window.Title, "Buddy", bounds);
        var asRegion = new CaptureTarget(CaptureKind.Monitor, IntPtr.Zero, "region", "", bounds);

        // The region test reads only the pixels under this topmost test window; windows behind it are not visible in
        // that region, so the per-screen blocklist (which looks at every window on the display) is relaxed for it.
        var regionPolicy = new CapturePolicy { BlockBanking = false, BlockPasswordManagers = false };
        Log.Info($"selftest region blocklist (normal policy): {ScreenCapture.BlockReason(asRegion, policy) ?? "allowed"}");
        foreach (var (name, target, p) in new[] { ("window", asWindow, policy), ("region", asRegion, regionPolicy) })
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = await Task.Run(() => ScreenCapture.Capture(target, p));
            if (result.Frame is { } f)
            {
                double mean = f.Thumbnail.Average(b => (double)b);
                double var = f.Thumbnail.Average(b => (b - mean) * (b - mean));
                File.WriteAllBytes(Path.Combine(outDir, $"selftest-{name}.jpg"), f.Jpeg);
                Log.Info($"selftest {name}: {result.Outcome} {f.Width}x{f.Height} {f.Jpeg.Length / 1024} KB in {sw.ElapsedMilliseconds} ms, thumb mean {mean:0} var {var:0}");
            }
            else Log.Info($"selftest {name}: {result.Outcome} {result.Message}");
        }

        window.Title = "PayPal Checkout - Secure payment";
        await Task.Delay(100);
        var blocked = ScreenCapture.Capture(asWindow with { Title = window.Title }, policy);
        Log.Info($"selftest blocklist: {blocked.Outcome} ({blocked.Message})");

        window.Close();
        await Task.Delay(300);
        var gone = ScreenCapture.Capture(asWindow, policy);
        Log.Info($"selftest closed window: {gone.Outcome}");
        Log.Info($"selftest targets listed: {ScreenCapture.ListTargets().Count}");
        Log.Info("selftest done");
    }
}
