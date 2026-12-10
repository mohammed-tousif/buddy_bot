namespace Buddy.Core.Audio;

public sealed record AudioFormatInfo(int SampleRate, int Channels, int BitsPerSample, bool IsFloat)
{
    public int BlockAlign => Channels * BitsPerSample / 8;
}

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

public delegate void RawAudioHandler(ReadOnlySpan<byte> data, AudioFormatInfo format);

/// <summary>Microphone endpoint. Implementations must deliver no data after <see cref="Stop"/> returns.</summary>
public interface IMicrophone : IDisposable
{
    bool IsCapturing { get; }
    /// <summary>Communications mode asks Windows for its voice-processing path (may include driver AEC/NS).</summary>
    void Start(string? deviceId, bool communicationsMode);
    void Stop();
    event RawAudioHandler? DataAvailable;
    /// <summary>Raised when capture stops without being asked (for example the device was unplugged).</summary>
    event Action<Exception?>? Faulted;
}

/// <summary>Playback capture endpoint. Stop waits for in-flight capture callbacks.</summary>
public interface IAudioLoopback : IDisposable
{
    void Start(string? renderDeviceId);
    void Stop();
    /// <summary>Device-format samples on the capture thread. The span is valid only during the callback.</summary>
    event RawAudioHandler? DataAvailable;
    /// <summary>Raised before a new endpoint starts delivering data, after the previous endpoint stops.</summary>
    event Action? StreamChanged;
    /// <summary>Capture is unavailable. The endpoint may recover without a new Start call.</summary>
    event Action<Exception?>? Faulted;
}

public enum AudioCaptureSource { Microphone, SystemOutput }

/// <summary>Speaker endpoint that pulls 24 kHz mono PCM16 from a <see cref="PlaybackBuffer"/>.</summary>
public interface ISpeaker : IDisposable
{
    bool IsRunning { get; }
    void Start(string? deviceId);
    void Stop();
    event Action<Exception?>? Faulted;
}

public interface IAudioDeviceCatalog
{
    IReadOnlyList<AudioDevice> CaptureDevices();
    IReadOnlyList<AudioDevice> RenderDevices();
    event Action? DevicesChanged;
}
