using Buddy.Core.Audio;

namespace Buddy.Tests;

public class AudioAndQueueTests
{
    private static byte[] Chunk(byte tag) => [tag, 0];

    [Fact]
    public void Input_queue_is_bounded_and_drops_oldest_audio_but_never_markers()
    {
        var q = new InputQueue(maxAudioChunks: 3);
        q.Enqueue(InputItem.Start);
        for (byte i = 1; i <= 5; i++) q.Enqueue(InputItem.Chunk(Chunk(i)));
        q.Enqueue(InputItem.End);

        Assert.Equal(3, q.AudioCount);
        Assert.Equal(2, q.DroppedChunks);
        var order = new List<string>();
        while (q.TryDequeue(out var item)) order.Add(item.Kind == InputKind.Audio ? $"a{item.Audio![0]}" : item.Kind.ToString());
        Assert.Equal(["ActivityStart", "a3", "a4", "a5", "ActivityEnd"], order);
    }

    [Fact]
    public void Clearing_the_input_queue_rejects_chunks_from_before_the_clear()
    {
        var q = new InputQueue(10);
        long generation = q.Generation;
        q.Enqueue(InputItem.Chunk(Chunk(1)), generation);
        q.Clear();
        Assert.False(q.Enqueue(InputItem.Chunk(Chunk(2)), generation)); // a chunk racing with mic mute
        Assert.False(q.TryDequeue(out _));
        Assert.Equal(0, q.Count);
    }

    [Fact]
    public async Task Input_queue_reader_waits_and_wakes()
    {
        var q = new InputQueue(10);
        var read = q.DequeueAsync(CancellationToken.None).AsTask();
        Assert.False(read.IsCompleted);
        q.Enqueue(InputItem.Chunk(Chunk(9)));
        var item = await read.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(9, item.Audio![0]);
    }

    [Fact]
    public void Playback_buffer_is_bounded_and_clear_drops_everything()
    {
        var p = new PlaybackBuffer(TimeSpan.FromSeconds(1));
        var twoSeconds = new byte[PlaybackBuffer.BytesFor(TimeSpan.FromSeconds(2))];
        int accepted = p.Write(twoSeconds);
        Assert.Equal(p.CapacityBytes, accepted);
        Assert.True(p.DroppedBytes > 0);
        Assert.InRange(p.Buffered.TotalSeconds, 0.99, 1.01);

        p.Clear(); // interruption
        Assert.True(p.IsEmpty);
        var outBuf = new byte[960];
        Assert.Equal(0, p.Read(outBuf));
        Assert.All(outBuf, b => Assert.Equal(0, b));
    }

    [Fact]
    public void Speaker_mute_outputs_silence_but_keeps_consuming()
    {
        var p = new PlaybackBuffer(TimeSpan.FromSeconds(2));
        var loud = new byte[4800];
        for (int i = 0; i < loud.Length; i += 2) { loud[i] = 0xFF; loud[i + 1] = 0x3F; }
        p.Write(loud);
        p.Muted = true;
        var outBuf = new byte[4800];
        Assert.Equal(4800, p.Read(outBuf));
        Assert.All(outBuf, b => Assert.Equal(0, b));
        Assert.True(p.IsEmpty);
        Assert.Equal(0, p.Level);
    }

    [Fact]
    public void Ring_buffer_wraps_without_corrupting_order()
    {
        var p = new PlaybackBuffer(TimeSpan.FromMilliseconds(200)); // 9600 bytes
        var a = Enumerable.Range(0, 6000).Select(i => (byte)(i % 251)).ToArray();
        p.Write(a);
        var first = new byte[5000];
        p.Read(first);
        var b = Enumerable.Range(6000, 6000).Select(i => (byte)(i % 251)).ToArray();
        p.Write(b);
        var rest = new byte[7000];
        int got = p.Read(rest);
        Assert.Equal(7000, got);
        for (int i = 0; i < 1000; i++) Assert.Equal(a[5000 + i], rest[i]);
        for (int i = 0; i < 6000; i++) Assert.Equal(b[i], rest[1000 + i]);
    }

    [Fact]
    public void Resampler_preserves_speech_band_and_rejects_aliasing()
    {
        static float[] Sine(double hz, int rate, int n) => Enumerable.Range(0, n).Select(i => (float)Math.Sin(2 * Math.PI * hz * i / rate)).ToArray();

        var rs = new StreamingResampler(48000, 16000);
        var input = Sine(1000, 48000, 48000);
        var output = new float[rs.MaxOutputFor(input.Length)];
        int n = 0;
        for (int off = 0; off < input.Length; off += 480) // streamed in 10 ms blocks
            n += rs.Process(input.AsSpan(off, 480), output.AsSpan(n));
        Assert.InRange(n, 15990, 16010);
        int crossings = 0;
        for (int i = 1000; i < n; i++) if (output[i - 1] < 0 && output[i] >= 0) crossings++;
        Assert.InRange(crossings / ((n - 1000) / 16000.0), 990, 1010);
        Assert.InRange(PcmConverter.Rms(output.AsSpan(1000, n - 1000)), 0.65f, 0.75f);

        var alias = new StreamingResampler(48000, 16000);
        var high = Sine(11000, 48000, 48000); // above the 8 kHz output Nyquist
        var hOut = new float[alias.MaxOutputFor(high.Length)];
        int hn = alias.Process(high, hOut);
        Assert.True(PcmConverter.Rms(hOut.AsSpan(1000, hn - 1000)) < 0.05f);
    }

    [Fact]
    public void Capture_pipeline_emits_40ms_16k_pcm_chunks_from_48k_stereo_float()
    {
        var chunks = new List<byte[]>();
        var pipeline = new CapturePipeline((c, _) => chunks.Add(c));
        var mic = new FakeMicrophone();
        mic.DataAvailable += (data, format) => pipeline.Process(data, format);
        mic.Start(null, false);
        mic.Feed(chunks: 25); // 1 second
        pipeline.Flush();
        Assert.All(chunks.Take(chunks.Count - 1), c => Assert.Equal(CapturePipeline.ChunkSamples * 2, c.Length));
        int totalSamples = chunks.Sum(c => c.Length) / 2;
        Assert.InRange(totalSamples, 15990, 16000);
        Assert.True(pipeline.Level > 0.1f);
    }

    [Fact]
    public void Energy_vad_uses_preroll_hangover_and_echo_gate()
    {
        var vad = new EnergyVad(preRollMs: 120, hangoverMs: 200);
        var quiet = new byte[1280];
        for (int i = 0; i < 10; i++) Assert.Empty(vad.Feed(quiet, 0.001f, 1.0).Send);
        // Loud playback echo: the same level is below the raised threshold while the pet speaks.
        Assert.Empty(vad.Feed(quiet, 0.03f, echoFactor: 4.0).Send);
        var start = vad.Feed(quiet, 0.2f, 1.0);
        Assert.True(vad.InSpeech);
        Assert.Equal(4, start.Send.Count); // 3 pre-roll chunks + current
        bool ended = false;
        for (int i = 0; i < 6 && !ended; i++) ended = vad.Feed(quiet, 0.001f, 1.0).SpeechEnded;
        Assert.True(ended);
        Assert.False(vad.InSpeech);
    }
}
