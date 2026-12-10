using Buddy.Core.Audio;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Buddy.Audio;

internal interface IAudioCaptureStream : IDisposable
{
    event RawAudioHandler? DataAvailable;
    event Action<Exception?>? Faulted;
    void Start();
}

/// <summary>Owns the NAudio recorder and the endpoint it was built from.</summary>
internal sealed class WasapiCaptureStream : IAudioCaptureStream
{
    private readonly MMDevice _device;
    private readonly WasapiRecorder _recorder;
    private readonly AudioFormatInfo _format;
    private int _disposed;

    private static readonly Guid IeeeFloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");

    internal WasapiCaptureStream(MMDevice device, WasapiRecorderBuilder builder)
    {
        _device = device;
        try { _recorder = builder.WithDevice(device).Build(); }
        catch
        {
            device.Dispose();
            throw;
        }
        var format = _recorder.WaveFormat;
        bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                       (format is WaveFormatExtensible ext && ext.SubFormat == IeeeFloatSubtype);
        _format = new AudioFormatInfo(format.SampleRate, format.Channels, format.BitsPerSample, isFloat);
        _recorder.DataAvailable += OnData;
        _recorder.RecordingStopped += OnStopped;
    }

    internal AudioFormatInfo Format => _format;
    internal bool EchoCancellationControlAvailable => _recorder.AcousticEchoCancellationControl is not null;

    public event RawAudioHandler? DataAvailable;
    public event Action<Exception?>? Faulted;

    public void Start() => _recorder.StartRecording();

    private void OnData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if ((flags & AudioClientBufferFlags.Silent) == 0)
        {
            DataAvailable?.Invoke(buffer, _format);
            return;
        }
        Span<byte> silence = buffer.Length <= 16384 ? stackalloc byte[buffer.Length] : new byte[buffer.Length];
        silence.Fill(_format is { IsFloat: false, BitsPerSample: 8 } ? (byte)128 : (byte)0);
        DataAvailable?.Invoke(silence, _format);
    }

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (Volatile.Read(ref _disposed) == 0) Faulted?.Invoke(e.Exception);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _recorder.DataAvailable -= OnData;
        _recorder.RecordingStopped -= OnStopped;
        try { _recorder.Dispose(); } // Stops and joins the capture thread.
        finally { _device.Dispose(); }
    }
}
