using System.Text.Json;
using System.Threading.Channels;
using Buddy.Core.Audio;
using Buddy.Core.Gemini;
using Buddy.Core.Memory;
using Buddy.Core.Settings;

namespace Buddy.Tests;

public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "buddy-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }
    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Disposable bundle: a store + service over a temp database.</summary>
public sealed class MemoryFixture : IDisposable
{
    private readonly TempDir _dir = new();

    public MemoryFixture(AppSettings? settings = null)
    {
        Settings = settings ?? new AppSettings();
        DbPath = _dir.File("memory.db");
        Open();
    }

    public AppSettings Settings { get; }
    public string DbPath { get; }
    public MemoryStore Store { get; private set; } = null!;
    public MemoryService Service { get; private set; } = null!;

    private void Open()
    {
        Store = new MemoryStore(DbPath);
        Service = new MemoryService(Store, () => Settings);
    }

    /// <summary>Simulates closing and reopening the application.</summary>
    public void Restart()
    {
        Store.Dispose();
        Open();
    }

    public MemoryResult Tool(string name, object args, string? userSaid = null) =>
        Service.HandleToolCall(name, JsonSerializer.SerializeToElement(args), userSaid is null ? Evidence.None : new Evidence(userSaid, []));

    public MemoryResult SaveUser(string key, string value, string quote, string kind = "first_person_statement") =>
        Tool(MemoryTools.Save, new { subject = "user", key, value, kind, user_quote = quote }, quote);

    public void Dispose()
    {
        Store.Dispose();
        _dir.Dispose();
    }
}

public sealed class FakeMicrophone : IMicrophone
{
    public static readonly AudioFormatInfo Format = new(48000, 2, 32, true);
    public bool IsCapturing { get; private set; }
    public int StartCount { get; private set; }
    public string? DeviceId { get; private set; }
    public event RawAudioHandler? DataAvailable;
    public event Action<Exception?>? Faulted;

    public void Start(string? deviceId, bool communicationsMode)
    {
        DeviceId = deviceId;
        IsCapturing = true;
        StartCount++;
    }
    public void Stop() => IsCapturing = false;
    public void Dispose() => IsCapturing = false;

    /// <summary>Delivers 40 ms of a 440 Hz tone, as a real device callback would (only while capturing).</summary>
    public void Feed(int chunks = 1, bool evenIfStopped = false, bool silent = false)
    {
        for (int c = 0; c < chunks; c++)
        {
            if (!IsCapturing && !evenIfStopped) return;
            var frames = 48000 * 40 / 1000;
            var bytes = new byte[frames * Format.BlockAlign];
            for (int i = 0; i < frames; i++)
            {
                float v = silent ? 0f : (float)Math.Sin(2 * Math.PI * 440 * i / 48000) * 0.3f;
                BitConverter.TryWriteBytes(bytes.AsSpan(i * 8), v);
                BitConverter.TryWriteBytes(bytes.AsSpan(i * 8 + 4), v);
            }
            DataAvailable?.Invoke(bytes, Format);
        }
    }

    public void Fail() => Faulted?.Invoke(new IOException("device removed"));
}

public sealed class FakeSpeaker : ISpeaker
{
    public bool IsRunning { get; private set; }
    public event Action<Exception?>? Faulted;
    public void Start(string? deviceId) => IsRunning = true;
    public void Stop() => IsRunning = false;
    public void Dispose() => IsRunning = false;
    public void Fail() => Faulted?.Invoke(null);
}

/// <summary>Scriptable transport that records everything the controller sends.</summary>
public sealed class FakeTransport : ILiveTransport
{
    private readonly Channel<LiveEvent> _events = Channel.CreateUnbounded<LiveEvent>();
    public LiveError? FailConnectWith { get; init; }
    public bool IsSimulated => false;
    public ChannelReader<LiveEvent> Events => _events.Reader;
    public LiveSessionConfig? Config { get; private set; }
    public int AudioChunks;
    public int ActivityStarts;
    public int ActivityEnds;
    public List<string> Texts { get; } = new();
    public List<FunctionResponse> ToolResponses { get; } = new();
    public bool Connected { get; private set; }
    public bool Closed { get; private set; }
    public bool Disposed { get; private set; }

    public async Task ConnectAsync(LiveSessionConfig config, CancellationToken ct)
    {
        await Task.Yield();
        Config = config;
        if (FailConnectWith is { } e) throw new LiveException(e);
        Connected = true;
    }

    public ValueTask SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct) { Interlocked.Increment(ref AudioChunks); return ValueTask.CompletedTask; }
    public ValueTask SendActivityStartAsync(CancellationToken ct) { Interlocked.Increment(ref ActivityStarts); return ValueTask.CompletedTask; }
    public ValueTask SendActivityEndAsync(CancellationToken ct) { Interlocked.Increment(ref ActivityEnds); return ValueTask.CompletedTask; }
    public ValueTask SendAudioStreamEndAsync(CancellationToken ct) => ValueTask.CompletedTask;
    public ValueTask SendTextAsync(string text, CancellationToken ct) { lock (Texts) Texts.Add(text); return ValueTask.CompletedTask; }
    public int VideoFrames;
    public ValueTask SendVideoFrameAsync(ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct) { Interlocked.Increment(ref VideoFrames); return ValueTask.CompletedTask; }
    public List<string> TextsWithImage { get; } = new();
    public ValueTask SendTextWithImageAsync(string text, ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct) { lock (TextsWithImage) TextsWithImage.Add(text); return ValueTask.CompletedTask; }
    public ValueTask SendToolResponseAsync(IReadOnlyList<FunctionResponse> responses, CancellationToken ct) { lock (ToolResponses) ToolResponses.AddRange(responses); return ValueTask.CompletedTask; }

    public void Emit(LiveEvent ev) => _events.Writer.TryWrite(ev);

    public Task CloseAsync()
    {
        Closed = true;
        _events.Writer.TryComplete();
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Closed = true;
        Disposed = true;
        _events.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}

public static class Wait
{
    public static async Task Until(Func<bool> condition, Func<Task>? flush = null, int timeoutMs = 4000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (flush is not null) await flush();
            if (condition()) return;
            await Task.Delay(10);
        }
        Assert.Fail("Condition not met within timeout.");
    }
}
