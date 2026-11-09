using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Buddy.App.Interop;
using Buddy.Core.Vision;

namespace Buddy.App.Windows;

/// <summary>Asks the user which window or display to share. Blocked (sensitive) windows are listed but cannot be chosen.</summary>
public partial class ScreenPickerWindow : Window
{
    private sealed record Row(CaptureTarget Target, string? Blocked)
    {
        public string Glyph => Target.Kind == CaptureKind.Monitor ? "" : Blocked is null ? "" : "";
        public string Primary => Target.Kind == CaptureKind.Monitor ? Target.Title : Target.Title;
        public string Secondary => Blocked is not null ? $"Not shareable: {Blocked}" : Target.Kind == CaptureKind.Monitor ? "Everything on this display" : Target.ProcessName;
        public double Opacity => Blocked is null ? 1.0 : 0.45;
        public string Tooltip => Blocked is null ? Target.Label : $"Buddy never captures this ({Blocked}).";
    }

    private CaptureTarget? _chosen;

    /// <summary>Preview tooling only: the picker with made-up entries (never lists the user's real windows).</summary>
    internal static ScreenPickerWindow CreatePreview() => new("to read the error message", false, new CapturePolicy(),
    [
        new Row(new CaptureTarget(CaptureKind.Monitor, IntPtr.Zero, "Entire screen 1 (main) · 1920×1080", "", default), null),
        new Row(new CaptureTarget(CaptureKind.Window, IntPtr.Zero, "README.md — buddy_bot — Visual Studio Code", "Code", default), null),
        new Row(new CaptureTarget(CaptureKind.Window, IntPtr.Zero, "Shopping list — Notepad", "notepad", default), null),
        new Row(new CaptureTarget(CaptureKind.Window, IntPtr.Zero, "Example Bank — Net banking", "msedge", default), "banking or payment page"),
    ]);

    private ScreenPickerWindow(string reason, bool live, CapturePolicy policy, IReadOnlyList<Row>? rows = null)
    {
        InitializeComponent();
        ThemeManager.Attach(this);
        Heading.Text = live ? "What should Buddy watch while you talk?" : "What should Buddy look at?";
        ReasonText.Text = string.IsNullOrWhiteSpace(reason) ? "" : $"Buddy wants to look: {reason}";
        ReasonText.Visibility = string.IsNullOrWhiteSpace(reason) ? Visibility.Collapsed : Visibility.Visible;
        ShareButton.Content = live ? "Start live sharing" : "Share once";
        Targets.ItemsSource = rows ?? ScreenCapture.ListTargets().Select(t => new Row(t, ScreenCapture.BlockReason(t, policy))).ToList();
        Targets.SelectionChanged += (_, _) => ShareButton.IsEnabled = Targets.SelectedItem is Row { Blocked: null };
        if (rows is not null) Targets.SelectedIndex = 1;
        Targets.MouseDoubleClick += (_, _) => Accept();
        ShareButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        SourceInitialized += (_, _) => Native.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, Native.WDA_EXCLUDEFROMCAPTURE);
        Loaded += (_, _) => { Activate(); Targets.Focus(); };
    }

    private void Accept()
    {
        if (Targets.SelectedItem is not Row { Blocked: null } row) return;
        _chosen = row.Target;
        Close();
    }

    /// <summary>Modal; returns the chosen target or null. Closes itself if <paramref name="ct"/> is cancelled.</summary>
    public static CaptureTarget? Pick(string reason, bool live, CapturePolicy policy, CancellationToken ct)
    {
        var window = new ScreenPickerWindow(reason, live, policy);
        using var reg = ct.Register(() => window.Dispatcher.BeginInvoke(window.Close));
        window.ShowDialog();
        return ct.IsCancellationRequested ? null : window._chosen;
    }
}
