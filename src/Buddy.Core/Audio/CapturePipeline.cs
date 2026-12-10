namespace Buddy.Core.Audio;

/// <summary>
/// Device audio (any rate/channels/format) → mono float → 16 kHz → PCM16 chunks of <see cref="ChunkMilliseconds"/>.
/// Runs on the capture thread; allocation is limited to one small array per emitted chunk.
/// </summary>
public sealed class CapturePipeline
{
    public const int TargetRate = 16000;
    public const int ChunkMilliseconds = 40;
    public const int ChunkSamples = TargetRate * ChunkMilliseconds / 1000; // 640 samples = 1280 bytes

    private readonly Action<byte[], float> _chunkReady;
    private StreamingResampler? _resampler;
    private AudioFormatInfo? _format;
    private float[] _mono = new float[4096];
    private float[] _resampled = new float[2048];
    private readonly float[] _pending = new float[ChunkSamples];
    private int _pendingCount;
    private float _level;

    /// <param name="chunkReady">Receives each PCM16 chunk and its RMS level.</param>
    public CapturePipeline(Action<byte[], float> chunkReady) => _chunkReady = chunkReady;

    public float Level => Volatile.Read(ref _level);

    public void Process(ReadOnlySpan<byte> data, AudioFormatInfo format)
    {
        if (!format.Equals(_format))
        {
            _format = format;
            _resampler = new StreamingResampler(format.SampleRate, TargetRate);
            _pendingCount = 0;
        }
        int frames = data.Length / format.BlockAlign;
        if (frames == 0) return;
        if (_mono.Length < frames) _mono = new float[frames];
        int n = PcmConverter.ToMonoFloat(data, format, _mono);

        int maxOut = _resampler!.MaxOutputFor(n);
        if (_resampled.Length < maxOut) _resampled = new float[maxOut];
        int produced = _resampler.Process(_mono.AsSpan(0, n), _resampled);

        var span = _resampled.AsSpan(0, produced);
        while (!span.IsEmpty)
        {
            int take = Math.Min(ChunkSamples - _pendingCount, span.Length);
            span[..take].CopyTo(_pending.AsSpan(_pendingCount));
            _pendingCount += take;
            span = span[take..];
            if (_pendingCount == ChunkSamples) Emit();
        }
    }

    /// <summary>Emits any partial chunk (used when push-to-talk is released).</summary>
    public void Flush()
    {
        if (_pendingCount > 0) Emit();
    }

    public void Reset()
    {
        _pendingCount = 0;
        _resampler?.Reset();
        Volatile.Write(ref _level, 0);
    }

    private void Emit()
    {
        var samples = _pending.AsSpan(0, _pendingCount);
        float rms = PcmConverter.Rms(samples);
        Volatile.Write(ref _level, rms);
        var bytes = new byte[_pendingCount * 2];
        PcmConverter.FloatToPcm16(samples, bytes);
        _pendingCount = 0;
        _chunkReady(bytes, rms);
    }
}

/// <summary>
/// Hands-free voice activity gate on 16 kHz chunks: adaptive noise floor, pre-roll and hangover.
/// While the pet is speaking the threshold is multiplied by an echo factor (half-duplex echo mitigation).
/// </summary>
public sealed class EnergyVad
{
    private readonly Queue<byte[]> _preRoll = new();
    private readonly int _preRollChunks;
    private readonly int _hangoverChunks;
    private float _noiseFloor = 0.005f;
    private int _silentChunks;
    private readonly int _onsetChunks;
    private int _loudChunks;

    public EnergyVad(int preRollMs = 320, int hangoverMs = 900, int onsetChunks = 1)
    {
        _preRollChunks = Math.Max(1, preRollMs / CapturePipeline.ChunkMilliseconds);
        _hangoverChunks = Math.Max(1, hangoverMs / CapturePipeline.ChunkMilliseconds);
        _onsetChunks = Math.Max(1, onsetChunks);
    }

    public float MinThreshold { get; init; } = 0.012f;
    public bool InSpeech { get; private set; }

    /// <summary>Feeds one chunk; returns chunks that should be transmitted (possibly including pre-roll) and whether speech ended.</summary>
    public (IReadOnlyList<byte[]> Send, bool SpeechEnded) Feed(byte[] chunk, float rms, double echoFactor)
    {
        float threshold = Math.Max(MinThreshold, _noiseFloor * 3f) * (float)Math.Max(1.0, echoFactor);
        bool loud = rms > threshold;
        if (!InSpeech)
        {
            _loudChunks = loud ? _loudChunks + 1 : 0;
            if (_loudChunks < _onsetChunks)
            {
                if (!loud) _noiseFloor = _noiseFloor * 0.95f + rms * 0.05f;
                _preRoll.Enqueue(chunk);
                while (_preRoll.Count > _preRollChunks) _preRoll.Dequeue();
                return (Array.Empty<byte[]>(), false);
            }
            InSpeech = true;
            _silentChunks = 0;
            var send = new List<byte[]>(_preRoll.Count + 1);
            send.AddRange(_preRoll);
            send.Add(chunk);
            _preRoll.Clear();
            return (send, false);
        }

        _silentChunks = loud ? 0 : _silentChunks + 1;
        if (_silentChunks >= _hangoverChunks)
        {
            InSpeech = false;
            _silentChunks = 0;
            _loudChunks = 0;
            return ([chunk], true);
        }
        return ([chunk], false);
    }

    public void Reset()
    {
        InSpeech = false;
        _silentChunks = 0;
        _loudChunks = 0;
        _preRoll.Clear();
    }
}
