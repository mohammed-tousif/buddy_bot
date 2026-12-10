using Buddy.Core.Audio;
using Buddy.Core.Common;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Buddy.Audio;

/// <summary>Captures the shared WASAPI mix on the selected or default Windows render endpoint.</summary>
/// <remarks>Schedule lifecycle calls outside capture callbacks, since stopping waits for the capture thread.</remarks>
public sealed class AudioLoopback : IAudioLoopback
{
    private readonly object _lifecycle = new();
    private readonly Func<ILoopbackEndpoints> _openEndpoints;
    private ILoopbackEndpoints? _endpoints;
    private IAudioCaptureStream? _capture;
    private string? _requestedDevice;
    private string? _activeDevice;
    private bool _reportedUnavailable;

    public AudioLoopback() : this(() => new WasapiLoopbackEndpoints()) { }
    internal AudioLoopback(Func<ILoopbackEndpoints> openEndpoints) => _openEndpoints = openEndpoints;

    public event RawAudioHandler? DataAvailable;
    public event Action? StreamChanged;
    public event Action<Exception?>? Faulted;

    public void Start(string? renderDeviceId)
    {
        lock (_lifecycle)
        {
            Stop();
            _requestedDevice = string.IsNullOrWhiteSpace(renderDeviceId) ? null : renderDeviceId;
            _reportedUnavailable = false;
            try
            {
                var endpoints = _endpoints = _openEndpoints();
                endpoints.Changed += () => ThreadPool.QueueUserWorkItem(_ => Refresh(endpoints));
                Refresh(endpoints);
            }
            catch (Exception ex)
            {
                Stop();
                ReportUnavailable(ex);
            }
        }
    }

    private void Refresh(ILoopbackEndpoints endpoints)
    {
        lock (_lifecycle)
        {
            if (!ReferenceEquals(_endpoints, endpoints)) return;
            try
            {
                string? id = endpoints.Resolve(_requestedDevice);
                if (_capture is not null && string.Equals(id, _activeDevice, StringComparison.OrdinalIgnoreCase)) return;
                CloseCapture();
                if (id is null)
                {
                    ReportUnavailable(new InvalidOperationException("No active WASAPI render endpoint is available."));
                    return;
                }

                var capture = endpoints.Open(id);
                _activeDevice = id;
                Volatile.Write(ref _capture, capture);
                StreamChanged?.Invoke();
                capture.DataAvailable += (data, format) =>
                {
                    if (ReferenceEquals(Volatile.Read(ref _capture), capture)) DataAvailable?.Invoke(data, format);
                };
                capture.Faulted += ex => ThreadPool.QueueUserWorkItem(_ => CaptureStopped(capture, ex));
                capture.Start();
                _reportedUnavailable = false;
            }
            catch (Exception ex)
            {
                CloseCapture();
                ReportUnavailable(ex);
            }
        }
    }

    private void CaptureStopped(IAudioCaptureStream capture, Exception? error)
    {
        lock (_lifecycle)
        {
            if (!ReferenceEquals(_capture, capture)) return;
            var endpoints = _endpoints;
            var previousDevice = _activeDevice;
            CloseCapture();
            // The endpoint can disappear before its notification reaches us. Retry automatically when
            // Windows has already switched to another endpoint, or on the next device notification.
            try
            {
                var currentDevice = endpoints?.Resolve(_requestedDevice);
                if (endpoints is not null && currentDevice is not null &&
                    !string.Equals(currentDevice, previousDevice, StringComparison.OrdinalIgnoreCase))
                {
                    Refresh(endpoints);
                    return;
                }
            }
            catch (Exception ex) { error ??= ex; }
            ReportUnavailable(error);
        }
    }

    private void ReportUnavailable(Exception? error)
    {
        if (_reportedUnavailable) return;
        _reportedUnavailable = true;
        try { Faulted?.Invoke(error); }
        catch (Exception ex) { Log.Error("WASAPI loopback fault subscriber failed", ex); }
    }

    private void CloseCapture()
    {
        var capture = Interlocked.Exchange(ref _capture, null);
        _activeDevice = null;
        try { capture?.Dispose(); }
        catch (Exception ex) { Log.Error("WASAPI loopback capture shutdown failed", ex); }
    }

    public void Stop()
    {
        lock (_lifecycle)
        {
            var endpoints = _endpoints;
            _endpoints = null;
            CloseCapture();
            try { endpoints?.Dispose(); }
            catch (Exception ex) { Log.Error("WASAPI endpoint notifications shutdown failed", ex); }
        }
    }

    public void Dispose() => Stop();
}

internal interface ILoopbackEndpoints : IDisposable
{
    event Action? Changed;
    string? Resolve(string? requestedId);
    IAudioCaptureStream Open(string endpointId);
}

internal sealed class WasapiLoopbackEndpoints : ILoopbackEndpoints
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDeviceNotificationClient? _notifications;

    public WasapiLoopbackEndpoints()
    {
        try
        {
            _notifications = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
            _notifications.DefaultDeviceChanged += (_, e) =>
            {
                if (e.Flow == DataFlow.Render && e.Role == Role.Console) Changed?.Invoke();
            };
            _notifications.DeviceStateChanged += (_, _) => Changed?.Invoke();
            _notifications.DeviceAdded += (_, _) => Changed?.Invoke();
            _notifications.DeviceRemoved += (_, _) => Changed?.Invoke();
        }
        catch (Exception ex) { Log.Warn($"WASAPI render endpoint notifications unavailable ({ex.GetType().Name})."); }
    }

    public event Action? Changed;

    public string? Resolve(string? requestedId)
    {
        if (requestedId is null)
        {
            if (!_enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Console, out var device)) return null;
            using (device) return device.ID;
        }
        using var selected = _enumerator.GetDevice(requestedId);
        return selected.DataFlow == DataFlow.Render && selected.State == DeviceState.Active ? selected.ID : null;
    }

    public IAudioCaptureStream Open(string endpointId) =>
        new WasapiCaptureStream(_enumerator.GetDevice(endpointId),
            new WasapiRecorderBuilder().WithLoopbackCapture().WithSharedMode().WithEventSync().WithBufferLength(60));

    public void Dispose()
    {
        Changed = null;
        try { _notifications?.Dispose(); }
        finally { _enumerator.Dispose(); }
    }
}
