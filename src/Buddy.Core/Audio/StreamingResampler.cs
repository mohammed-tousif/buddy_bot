namespace Buddy.Core.Audio;

/// <summary>
/// Streaming mono resampler: windowed-sinc low-pass (anti-aliasing) followed by linear interpolation.
/// Good enough for speech at 16 kHz and cheap (~3 M multiply-adds per second at 48 kHz input).
/// </summary>
public sealed class StreamingResampler
{
    private readonly double _step;
    private readonly float[] _taps;
    private readonly float[] _history;
    private int _historyIndex;
    private double _position;
    private float _lastFiltered;
    private float[] _scratch = new float[4096];

    public StreamingResampler(int inputRate, int outputRate, int tapCount = 63)
    {
        if (inputRate <= 0 || outputRate <= 0) throw new ArgumentOutOfRangeException(nameof(inputRate));
        InputRate = inputRate;
        OutputRate = outputRate;
        _step = (double)inputRate / outputRate;
        // Cutoff in cycles per input sample, slightly below the output Nyquist frequency.
        double cutoff = 0.45 * Math.Min(1.0, (double)outputRate / inputRate);
        _taps = DesignLowPass(tapCount, cutoff);
        _history = new float[tapCount];
    }

    public int InputRate { get; }
    public int OutputRate { get; }

    public int MaxOutputFor(int inputCount) => (int)Math.Ceiling(inputCount / _step) + 2;

    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        int n = input.Length;
        if (n == 0) return 0;
        if (_scratch.Length < n) _scratch = new float[n];
        var filtered = _scratch.AsSpan(0, n);

        for (int i = 0; i < n; i++)
        {
            _history[_historyIndex] = input[i];
            float acc = 0;
            int idx = _historyIndex;
            for (int t = 0; t < _taps.Length; t++)
            {
                acc += _taps[t] * _history[idx];
                idx = idx == 0 ? _history.Length - 1 : idx - 1;
            }
            filtered[i] = acc;
            _historyIndex = (_historyIndex + 1) % _history.Length;
        }

        // _position is measured in input samples; index -1 refers to the last sample of the previous block.
        int written = 0;
        while (_position < n - 1 && written < output.Length)
        {
            int i0 = (int)Math.Floor(_position);
            float frac = (float)(_position - i0);
            float a = i0 < 0 ? _lastFiltered : filtered[i0];
            float b = filtered[i0 + 1];
            output[written++] = a + (b - a) * frac;
            _position += _step;
        }
        _position -= n;
        _lastFiltered = filtered[n - 1];
        return written;
    }

    public void Reset()
    {
        Array.Clear(_history);
        _historyIndex = 0;
        _position = 0;
        _lastFiltered = 0;
    }

    private static float[] DesignLowPass(int count, double cutoff)
    {
        var taps = new float[count];
        double m = count - 1;
        double sum = 0;
        for (int i = 0; i < count; i++)
        {
            double x = i - m / 2;
            double sinc = x == 0 ? 2 * cutoff : Math.Sin(2 * Math.PI * cutoff * x) / (Math.PI * x);
            double blackman = 0.42 - 0.5 * Math.Cos(2 * Math.PI * i / m) + 0.08 * Math.Cos(4 * Math.PI * i / m);
            taps[i] = (float)(sinc * blackman);
            sum += taps[i];
        }
        for (int i = 0; i < count; i++) taps[i] = (float)(taps[i] / sum);
        return taps;
    }
}
