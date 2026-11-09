using System.Text.RegularExpressions;

namespace Buddy.Core.Vision;

/// <summary>One captured screen image ready to send (JPEG), plus a tiny grayscale thumbnail for change detection.</summary>
public sealed record ScreenFrame(byte[] Jpeg, int Width, int Height, string SourceLabel, byte[] Thumbnail, DateTimeOffset CapturedAt)
{
    public const string MimeType = "image/jpeg";
}

public enum CaptureOutcome { Captured, Cancelled, Blocked, TargetGone, Failed }

public sealed record CaptureResult(CaptureOutcome Outcome, ScreenFrame? Frame, string Message)
{
    public static CaptureResult Ok(ScreenFrame f) => new(CaptureOutcome.Captured, f, "");
    public static CaptureResult Cancelled() => new(CaptureOutcome.Cancelled, null, "The user cancelled the screen capture.");
}

/// <summary>
/// Screen access, implemented by the desktop app. Every on-demand capture lets the user pick the window or screen;
/// live sharing captures the target the user picked when sharing started. Sensitive windows are never captured.
/// </summary>
public interface IScreenSource
{
    /// <summary>Shows the picker and captures the chosen target (UI thread work is marshalled by the implementation).</summary>
    Task<CaptureResult> PickAndCaptureAsync(string reason, CancellationToken ct);

    /// <summary>Captures the current live-share target without asking. Called off the UI thread, at most once per second.</summary>
    CaptureResult CaptureShared();

    bool IsLiveSharing { get; }
    string? LiveShareLabel { get; }
    void StopLiveShare();
}

/// <summary>Decides whether a window may be captured (password managers, banking/payment pages are refused).</summary>
public sealed partial class CapturePolicy
{
    private static readonly HashSet<string> PasswordManagerProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "1Password", "Bitwarden", "KeePass", "KeePassXC", "LastPass", "Dashlane", "NordPass", "Keeper", "KeeperPasswordManager",
        "Enpass", "RoboForm", "ProtonPass", "Proton Pass", "passwordmanager", "CredentialUIBroker", "consent",
    };

    [GeneratedRegex(@"\b(1password|bitwarden|keepass(xc)?|lastpass|dashlane|nordpass|keeper|enpass|roboform|proton pass|password manager|windows security|credential manager)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PasswordManagerTitle();

    [GeneratedRegex(@"\b(bank|banking|net ?banking|netbanking|paypal|payment|payments|checkout|pay now|upi|card details|credit card|debit card|stripe|razorpay|paytm|phonepe|google pay|gpay|wallet|billing|invoice payment|wire transfer|brokerage)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BankingTitle();

    public bool BlockPasswordManagers { get; init; } = true;
    public bool BlockBanking { get; init; } = true;

    /// <summary>Returns a short reason when the window must not be captured, otherwise null.</summary>
    public string? Check(string? processName, string? windowTitle)
    {
        var process = processName ?? "";
        var title = windowTitle ?? "";
        if (BlockPasswordManagers && (PasswordManagerProcesses.Contains(process) || PasswordManagerTitle().IsMatch(title)))
            return "password manager";
        if (BlockBanking && BankingTitle().IsMatch(title))
            return "banking or payment page";
        return null;
    }
}

/// <summary>Skips sending frames that look the same as the last one sent (16×9 grayscale thumbnail comparison).</summary>
public sealed class FrameChangeDetector(double threshold = 6.0)
{
    private byte[]? _last;

    public bool HasChanged(byte[] thumbnail)
    {
        if (_last is null || _last.Length != thumbnail.Length) { _last = thumbnail; return true; }
        double sum = 0;
        for (int i = 0; i < thumbnail.Length; i++) sum += Math.Abs(thumbnail[i] - _last[i]);
        double mean = sum / thumbnail.Length;
        if (mean < threshold) return false;
        _last = thumbnail;
        return true;
    }

    public void Reset() => _last = null;
}
