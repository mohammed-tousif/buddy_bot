using Buddy.Core.Audio;
using Buddy.Core.Common;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Buddy.Audio;

/// <summary>WASAPI microphone (shared mode). Communications mode requests the Windows voice-processing path.</summary>
public sealed class WasapiMicrophone : IMicrophone
{
    private readonly object _gate = new();
    private WasapiRecorder? _recorder;
    private AudioFormatInfo? _format;
    private bool _stopping;

    public bool IsCapturing { get; private set; }
    public bool LastStartUsedCommunications { get; private set; }
    public bool EchoCancellationControlAvailable { get; private set; }
    public event RawAudioHandler? DataAvailable;
    public event Action<Exception?>? Faulted;

    public void Start(string? deviceId, bool communicationsMode)
    {
        Stop();
        using var enumerator = new MMDeviceEnumerator();
        var builder = new WasapiRecorderBuilder().WithSharedMode().WithEventSync().WithBufferLength(60);
        if (deviceId is not null)
        {
            try { builder = builder.WithDevice(enumerator.GetDevice(deviceId)); }
            catch (Exception ex) { Log.Warn($"Capture device not found, using default ({ex.GetType().Name})"); }
        }
        if (communicationsMode) builder = builder.WithCommunicationsMode();

        var recorder = builder.Build();
        var wf = recorder.WaveFormat;
        _format = new AudioFormatInfo(wf.SampleRate, wf.Channels, wf.BitsPerSample, IsFloat(wf));
        EchoCancellationControlAvailable = recorder.AcousticEchoCancellationControl is not null;
        LastStartUsedCommunications = communicationsMode;
        recorder.DataAvailable += OnData;
        recorder.RecordingStopped += OnStopped;
        lock (_gate)
        {
            _stopping = false;
            _recorder = recorder;
        }
        recorder.StartRecording();
        IsCapturing = true;
        Log.Info($"Mic started: {wf.SampleRate} Hz, {wf.Channels} ch, {wf.BitsPerSample}-bit, comms={communicationsMode}, aecControl={EchoCancellationControlAvailable}");
    }

    private void OnData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        lock (_gate)
        {
            if (_stopping || _format is null) return;
            if ((flags & AudioClientBufferFlags.Silent) != 0)
            {
                Span<byte> silence = buffer.Length <= 16384 ? stackalloc byte[buffer.Length] : new byte[buffer.Length];
                silence.Clear();
                DataAvailable?.Invoke(silence, _format);
            }
            else DataAvailable?.Invoke(buffer, _format);
        }
    }

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        bool expected;
        lock (_gate) expected = _stopping;
        IsCapturing = false;
        if (!expected) Faulted?.Invoke(e.Exception);
    }

    /// <summary>Synchronous: once this returns no further audio is delivered.</summary>
    public void Stop()
    {
        WasapiRecorder? recorder;
        lock (_gate)
        {
            _stopping = true;
            recorder = _recorder;
            _recorder = null;
        }
        if (recorder is null) return;
        try { recorder.StopRecording(); } catch (Exception ex) { Log.Warn($"StopRecording: {ex.GetType().Name}"); }
        recorder.DataAvailable -= OnData;
        recorder.RecordingStopped -= OnStopped;
        recorder.Dispose();
        IsCapturing = false;
    }

    public void Dispose() => Stop();

    // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT
    private static readonly Guid IeeeFloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");

    internal static bool IsFloat(WaveFormat wf) =>
        wf.Encoding == WaveFormatEncoding.IeeeFloat ||
        (wf is WaveFormatExtensible ext && ext.SubFormat == IeeeFloatSubtype);
}

/// <summary>WASAPI speaker pulling 24 kHz mono PCM16 from the shared playback buffer (Windows converts to the mix format).</summary>
public sealed class WasapiSpeaker(PlaybackBuffer buffer) : ISpeaker
{
    private WasapiPlayer? _player;
    private bool _stopping;

    public bool IsRunning => _player?.PlaybackState == PlaybackState.Playing;
    public event Action<Exception?>? Faulted;

    public void Start(string? deviceId)
    {
        if (_player is { PlaybackState: PlaybackState.Playing }) return;
        if (_player is not null) { _player.Play(); return; }
        using var enumerator = new MMDeviceEnumerator();
        var builder = new WasapiPlayerBuilder().WithSharedMode().WithEventSync().WithLatency(80);
        if (deviceId is not null)
        {
            try { builder = builder.WithDevice(enumerator.GetDevice(deviceId)); }
            catch (Exception ex) { Log.Warn($"Render device not found, using default ({ex.GetType().Name})"); }
        }
        var player = builder.Build();
        player.Init(new BufferProvider(buffer));
        player.PlaybackStopped += (_, e) => { if (!_stopping) Faulted?.Invoke(e.Exception); };
        _stopping = false;
        _player = player;
        player.Play();
        Log.Info($"Speaker started on {player.DeviceFriendlyName}, latency {player.LatencyMilliseconds} ms");
    }

    public void Stop()
    {
        var player = _player;
        if (player is null) return;
        _stopping = true;
        _player = null;
        try { player.Stop(); } catch (Exception ex) { Log.Warn($"Speaker stop: {ex.GetType().Name}"); }
        player.Dispose();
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
        _notifications = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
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
        string? defaultId = _enumerator.TryGetDefaultAudioEndpoint(flow, Role.Console, out var d) ? d.ID : null;
        d?.Dispose();
        var result = new List<AudioDevice>();
        using var devices = _enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
        foreach (var dev in devices)
        {
            result.Add(new AudioDevice(dev.ID, dev.FriendlyName, dev.ID == defaultId));
            dev.Dispose();
        }
        return result;
    }

    public void Dispose()
    {
        _notifications.Dispose();
        _enumerator.Dispose();
    }
}
