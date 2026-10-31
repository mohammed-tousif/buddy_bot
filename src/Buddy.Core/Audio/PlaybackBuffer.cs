namespace Buddy.Core.Audio;

/// <summary>
/// Bounded ring buffer of 24 kHz mono PCM16 model speech. The speaker pulls from it on the audio thread; the
/// conversation controller pushes into it. Mute outputs silence without stopping consumption, so timing and
/// animation stay consistent. <see cref="Clear"/> drops obsolete speech immediately on interruption.
/// </summary>
public sealed class PlaybackBuffer
{
    public const int SampleRate = 24000;
    private readonly object _gate = new();
    private readonly byte[] _ring;
    private int _read;
    private int _count;
    private volatile bool _muted;
    private float _level;
    private long _lastAudioTicks;

    public PlaybackBuffer(TimeSpan capacity)
    {
        int bytes = (int)(capacity.TotalSeconds * SampleRate) * 2;
        _ring = new byte[Math.Max(bytes, 4800)];
    }

    public bool Muted { get => _muted; set => _muted = value; }
    public long DroppedBytes { get; private set; }
    public int CapacityBytes => _ring.Length;

    public int BufferedBytes { get { lock (_gate) return _count; } }
    public TimeSpan Buffered => TimeSpan.FromSeconds(BufferedBytes / 2.0 / SampleRate);
    public bool IsEmpty => BufferedBytes == 0;

    /// <summary>Smoothed output level 0..1 (silent while muted) for the speaking animation.</summary>
    public float Level => Volatile.Read(ref _level);

    /// <summary>True while audio was audible recently (used by the hands-free echo gate).</summary>
    public bool RecentlyActive(TimeSpan tail) =>
        !IsEmpty || Environment.TickCount64 - Interlocked.Read(ref _lastAudioTicks) < tail.TotalMilliseconds;

    /// <summary>Appends audio. Returns bytes accepted; the rest is dropped and counted.</summary>
    public int Write(ReadOnlySpan<byte> pcm)
    {
        int len = pcm.Length & ~1;
        lock (_gate)
        {
            int free = _ring.Length - _count;
            int accept = Math.Min(len, free) & ~1;
            int write = (_read + _count) % _ring.Length;
            int first = Math.Min(accept, _ring.Length - write);
            pcm[..first].CopyTo(_ring.AsSpan(write));
            pcm.Slice(first, accept - first).CopyTo(_ring);
            _count += accept;
            DroppedBytes += len - accept;
            return accept;
        }
    }

    /// <summary>Fills <paramref name="destination"/> fully, padding with silence. Returns real audio bytes read.</summary>
    public int Read(Span<byte> destination)
    {
        int got;
        lock (_gate)
        {
            got = Math.Min(destination.Length & ~1, _count);
            int first = Math.Min(got, _ring.Length - _read);
            _ring.AsSpan(_read, first).CopyTo(destination);
            _ring.AsSpan(0, got - first).CopyTo(destination[first..]);
            _read = (_read + got) % _ring.Length;
            _count -= got;
        }
        destination[got..].Clear();

        float rms = got > 0 ? PcmConverter.RmsPcm16(destination[..got]) : 0f;
        if (got > 0) Interlocked.Exchange(ref _lastAudioTicks, Environment.TickCount64);
        if (_muted)
        {
            destination.Clear();
            rms = 0;
        }
        float previous = Volatile.Read(ref _level);
        float target = Math.Min(1f, rms * 4f);
        Volatile.Write(ref _level, target > previous ? target : previous * 0.6f + target * 0.4f);
        return got;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _read = 0;
            _count = 0;
        }
        Volatile.Write(ref _level, 0f);
        Interlocked.Exchange(ref _lastAudioTicks, 0);
    }

    /// <summary>Converts a duration at 24 kHz mono PCM16 to bytes.</summary>
    public static int BytesFor(TimeSpan duration) => (int)(duration.TotalSeconds * SampleRate) * 2;
}
