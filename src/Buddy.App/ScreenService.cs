using System.Windows.Threading;
using Buddy.App.Interop;
using Buddy.App.Windows;
using Buddy.Core.Common;
using Buddy.Core.Settings;
using Buddy.Core.Vision;

namespace Buddy.App;

/// <summary>
/// Screen access for the conversation. Every on-demand capture opens the picker; live sharing captures only the
/// target picked when sharing started and stops automatically after <see cref="AppSettings.LiveShareMinutes"/>.
/// </summary>
internal sealed class ScreenService : IScreenSource
{
    private readonly Func<AppSettings> _settings;
    private readonly Dispatcher _ui;
    private readonly DispatcherTimer _autoStop;
    private volatile CaptureTarget? _live;

    public ScreenService(Func<AppSettings> settings, Dispatcher ui)
    {
        _settings = settings;
        _ui = ui;
        _autoStop = new DispatcherTimer(DispatcherPriority.Background, ui);
        _autoStop.Tick += (_, _) =>
        {
            Log.Info("Live screen sharing reached its time limit");
            StopLiveShare();
            AutoStopped?.Invoke();
        };
    }

    /// <summary>Raised (on the UI thread) when live sharing starts or stops.</summary>
    public event Action? Changed;
    public event Action? AutoStopped;

    public bool IsLiveSharing => _live is not null;
    public string? LiveShareLabel => _live?.Label;

    private CapturePolicy Policy
    {
        get
        {
            var s = _settings();
            return new CapturePolicy { BlockPasswordManagers = s.BlockPasswordManagers, BlockBanking = s.BlockBanking };
        }
    }

    public async Task<CaptureResult> PickAndCaptureAsync(string reason, CancellationToken ct)
    {
        var target = await _ui.InvokeAsync(() => ScreenPickerWindow.Pick(reason, live: false, Policy, ct)).Task.ConfigureAwait(false);
        if (target is null) return CaptureResult.Cancelled();
        await Task.Delay(200, ct).ConfigureAwait(false); // let the picker disappear before capturing a display
        var result = ScreenCapture.Capture(target, Policy);
        Log.Info($"Screen capture ({target.Kind}): {result.Outcome}{(result.Frame is { } f ? $", {f.Width}x{f.Height}, {f.Jpeg.Length / 1024} KB" : "")}");
        return result;
    }

    public CaptureResult CaptureShared()
    {
        var target = _live;
        if (target is null) return new CaptureResult(CaptureOutcome.TargetGone, null, "Not sharing.");
        return ScreenCapture.Capture(target, Policy);
    }

    /// <summary>Asks what to share and starts live sharing. Must be called on the UI thread.</summary>
    public CaptureTarget? StartLiveShareInteractive()
    {
        var target = ScreenPickerWindow.Pick("", live: true, Policy, CancellationToken.None);
        if (target is null) return null;
        _live = target;
        _autoStop.Interval = TimeSpan.FromMinutes(Math.Clamp(_settings().LiveShareMinutes, 1, 120));
        _autoStop.Stop();
        _autoStop.Start();
        Log.Info($"Live screen sharing started ({target.Kind})");
        Changed?.Invoke();
        return target;
    }

    public void StopLiveShare()
    {
        if (Interlocked.Exchange(ref _live, null) is null) return;
        if (_ui.CheckAccess()) FinishStop();
        else if (!_ui.HasShutdownStarted) _ui.BeginInvoke(FinishStop);

        void FinishStop()
        {
            if (_live is not null) return; // A new share can start while the old stop is queued.
            _autoStop.Stop();
            Log.Info("Live screen sharing stopped");
            Changed?.Invoke();
        }
    }
}
