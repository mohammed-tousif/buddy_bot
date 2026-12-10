using Buddy.Core.Audio;
using Buddy.Core.Common;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Buddy.Audio;

/// <summary>WASAPI microphone (shared mode). Communications mode requests the Windows voice-processing path.</summary>
public sealed class WasapiMicrophone : IMicrophone
{
    private readonly object _lifecycle = new();
    private WasapiCaptureStream? _capture;
    private volatile bool _isCapturing;

    public bool IsCapturing => _isCapturing;
    public bool LastStartUsedCommunications { get; private set; }
    public bool EchoCancellationControlAvailable { get; private set; }
    public event RawAudioHandler? DataAvailable;
    public event Action<Exception?>? Faulted;

    public void Start(string? deviceId, bool communicationsMode)
    {
        lock (_lifecycle)
        {
            Stop();
            using var enumerator = new MMDeviceEnumerator();
            var builder = new WasapiRecorderBuilder().WithSharedMode().WithEventSync().WithBufferLength(60);
            if (communicationsMode) builder = builder.WithCommunicationsMode();
            var capture = new WasapiCaptureStream(WasapiEndpoint.OpenPreferred(enumerator, deviceId, DataFlow.Capture), builder);
            capture.DataAvailable += (data, format) =>
            {
                if (ReferenceEquals(Volatile.Read(ref _capture), capture)) DataAvailable?.Invoke(data, format);
            };
            capture.Faulted += ex =>
            {
                if (!ReferenceEquals(Volatile.Read(ref _capture), capture)) return;
                _isCapturing = false;
                Faulted?.Invoke(ex);
            };
            Volatile.Write(ref _capture, capture);
            _isCapturing = true;
            try
            {
                capture.Start();
                EchoCancellationControlAvailable = capture.EchoCancellationControlAvailable;
                LastStartUsedCommunications = communicationsMode;
                var format = capture.Format;
                Log.Info($"Mic started: {format.SampleRate} Hz, {format.Channels} ch, {format.BitsPerSample}-bit, comms={communicationsMode}, aecControl={EchoCancellationControlAvailable}");
            }
            catch
            {
                Stop();
                throw;
            }
        }
    }

    public void Stop()
    {
        lock (_lifecycle)
        {
            var capture = Interlocked.Exchange(ref _capture, null);
            _isCapturing = false;
            capture?.Dispose();
        }
    }

    public void Dispose() => Stop();
}

internal static class WasapiEndpoint
{
    internal static MMDevice OpenPreferred(MMDeviceEnumerator enumerator, string? id, DataFlow flow)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            MMDevice? selected = null;
            try
            {
                selected = enumerator.GetDevice(id);
                if (selected.DataFlow == flow && selected.State == DeviceState.Active)
                {
                    var preferred = selected;
                    selected = null;
                    return preferred;
                }
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException)
            {
                Log.Warn($"Couldn't open the selected {flow} endpoint ({ex.GetType().Name}).");
            }
            finally { selected?.Dispose(); }
            Log.Warn($"Selected {flow} endpoint is unavailable. Trying the Windows default.");
        }

        if (enumerator.TryGetDefaultAudioEndpoint(flow, Role.Console, out var device)) return device;
        throw new InvalidOperationException($"No active WASAPI {flow} endpoint is available.");
    }
}

/// <summary>WASAPI speaker pulling 24 kHz mono PCM16 from the shared playback buffer (Windows converts to the mix format).</summary>
public sealed class WasapiSpeaker(PlaybackBuffer buffer) : ISpeaker
{
    private WasapiPlayer? _player;
    private MMDevice? _device;

    public bool IsRunning => _player?.PlaybackState == PlaybackState.Playing;
    public event Action<Exception?>? Faulted;

    public void Start(string? deviceId)
    {
        if (_player is { PlaybackState: PlaybackState.Playing }) return;
        Stop();
        using var enumerator = new MMDeviceEnumerator();
        _device = WasapiEndpoint.OpenPreferred(enumerator, deviceId, DataFlow.Render);
        try
        {
            var player = new WasapiPlayerBuilder().WithSharedMode().WithEventSync().WithLatency(80)
                .WithDevice(_device).Build();
            Volatile.Write(ref _player, player);
            player.Init(new BufferProvider(buffer));
            player.PlaybackStopped += (_, e) =>
            {
                if (ReferenceEquals(Volatile.Read(ref _player), player)) Faulted?.Invoke(e.Exception);
            };
            player.Play();
            Log.Info($"Speaker started on {player.DeviceFriendlyName}, latency {player.LatencyMilliseconds} ms");
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        var player = Interlocked.Exchange(ref _player, null);
        var device = _device;
        _device = null;
        try { player?.Dispose(); }
        finally { device?.Dispose(); }
    }

    public void Dispose() => Stop();

    private sealed class BufferProvider(PlaybackBuffer buffer) : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = new(PlaybackBuffer.SampleRate, 16, 1);
        public int Read(Span<byte> destination)
        {
            buffer.Read(destination);
            return destination.Length; // keep the stream alive with silence; the controller stops the device when idle
        }
    }
}

public sealed class WasapiDeviceCatalog : IAudioDeviceCatalog, IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDeviceNotificationClient _notifications;

    public WasapiDeviceCatalog()
    {
        try { _notifications = _enumerator.CreateNotificationClient(useSynchronizationContext: false); }
        catch
        {
            _enumerator.Dispose();
            throw;
        }
        _notifications.DeviceStateChanged += (_, _) => DevicesChanged?.Invoke();
        _notifications.DefaultDeviceChanged += (_, _) => DevicesChanged?.Invoke();
        _notifications.DeviceAdded += (_, _) => DevicesChanged?.Invoke();
        _notifications.DeviceRemoved += (_, _) => DevicesChanged?.Invoke();
    }

    public event Action? DevicesChanged;

    public IReadOnlyList<AudioDevice> CaptureDevices() => List(DataFlow.Capture);
    public IReadOnlyList<AudioDevice> RenderDevices() => List(DataFlow.Render);

    private List<AudioDevice> List(DataFlow flow)
    {
        _enumerator.TryGetDefaultAudioEndpoint(flow, Role.Console, out var d);
        using var defaultDevice = d;
        string? defaultId = defaultDevice?.ID;
        var result = new List<AudioDevice>();
        using var devices = _enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
        foreach (var dev in devices)
        {
            using (dev) result.Add(new AudioDevice(dev.ID, dev.FriendlyName, dev.ID == defaultId));
        }
        return result;
    }

    public void Dispose()
    {
        try { _notifications.Dispose(); }
        finally { _enumerator.Dispose(); }
    }
}
