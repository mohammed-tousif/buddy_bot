using System.Buffers.Binary;

namespace Buddy.Core.Audio;

public static class PcmConverter
{
    /// <summary>Converts interleaved device audio to mono float [-1, 1]. Returns frames written.</summary>
    public static int ToMonoFloat(ReadOnlySpan<byte> data, AudioFormatInfo format, Span<float> destination)
    {
        int bytesPerSample = format.BitsPerSample / 8;
        int frames = Math.Min(data.Length / format.BlockAlign, destination.Length);
        int channels = format.Channels;
        float scale = 1f / channels;
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            int offset = f * format.BlockAlign;
            for (int c = 0; c < channels; c++)
                sum += ReadSample(data.Slice(offset + c * bytesPerSample, bytesPerSample), format);
            destination[f] = sum * scale;
        }
        return frames;
    }

    private static float ReadSample(ReadOnlySpan<byte> s, AudioFormatInfo format)
    {
        if (format.IsFloat)
            return format.BitsPerSample == 64
                ? (float)BinaryPrimitives.ReadDoubleLittleEndian(s)
                : BinaryPrimitives.ReadSingleLittleEndian(s);
        return format.BitsPerSample switch
        {
            16 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
            24 => ((s[0] | (s[1] << 8) | ((sbyte)s[2] << 16))) / 8388608f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
            8 => (s[0] - 128) / 128f,
            _ => throw new NotSupportedException($"Unsupported PCM bit depth {format.BitsPerSample}"),
        };
    }

    public static void FloatToPcm16(ReadOnlySpan<float> source, Span<byte> destination)
    {
        for (int i = 0; i < source.Length; i++)
        {
            float v = Math.Clamp(source[i], -1f, 1f);
            BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(i * 2, 2), (short)Math.Round(v * 32767f));
        }
    }

    public static float Rms(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return 0;
        double sum = 0;
        foreach (var v in samples) sum += v * v;
        return (float)Math.Sqrt(sum / samples.Length);
    }

    public static float RmsPcm16(ReadOnlySpan<byte> pcm)
    {
        int n = pcm.Length / 2;
        if (n == 0) return 0;
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            float v = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(i * 2, 2)) / 32768f;
            sum += v * v;
        }
        return (float)Math.Sqrt(sum / n);
    }
}
