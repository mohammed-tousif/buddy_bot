using System.Buffers.Binary;
using System.Text.Json;
using System.Threading.Channels;
using Buddy.Core.Conversation;
using Buddy.Core.Memory;

namespace Buddy.Core.Gemini;

/// <summary>
/// Offline stand-in for Gemini Live, for development and demos without an API key. It is NOT a model: it uses the
/// same local rules as <see cref="LocalMemoryCommands"/> to emit memory tool calls, then speaks a synthetic tone.
/// Every caption it produces starts with "(simulated)".
/// </summary>
public sealed class SimulatedLiveTransport(bool interview = false) : ILiveTransport
{
    private readonly Channel<LiveEvent> _events = Channel.CreateUnbounded<LiveEvent>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _responseCts;
    private TaskCompletionSource<JsonElement>? _pendingTool;
    private string? _pendingToolId;
    private int _audioBytes;
    private int _callCounter;

    public bool IsSimulated => true;
    public ChannelReader<LiveEvent> Events => _events.Reader;
    public int SetupCount { get; private set; }
    public int AudioChunksReceived { get; private set; }

    public async Task ConnectAsync(LiveSessionConfig config, CancellationToken ct)
    {
        await Task.Delay(80, ct).ConfigureAwait(false);
        SetupCount++;
        _events.Writer.TryWrite(new SetupCompleteEvent());
    }

    public ValueTask SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct)
    {
        _audioBytes += pcm16k.Length;
        AudioChunksReceived++;
        return ValueTask.CompletedTask;
    }

    public ValueTask SendActivityStartAsync(CancellationToken ct)
    {
        _audioBytes = 0;
        return ValueTask.CompletedTask;
    }

    public ValueTask SendActivityEndAsync(CancellationToken ct)
    {
        double seconds = _audioBytes / 2.0 / 16000;
        _ = RespondAsync(null, seconds);
        return ValueTask.CompletedTask;
    }

    public ValueTask SendAudioStreamEndAsync(CancellationToken ct) => SendActivityEndAsync(ct);

    public int VideoFramesReceived { get; private set; }

    public ValueTask SendVideoFrameAsync(ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct)
    {
        VideoFramesReceived++;
        return ValueTask.CompletedTask;
    }

    public ValueTask SendTextWithImageAsync(string text, ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct)
    {
        VideoFramesReceived++;
        _ = RespondAsync($"(screen attached, {image.Length / 1024} KB) " + text, 0);
        return ValueTask.CompletedTask;
    }

    public ValueTask SendTextAsync(string text, CancellationToken ct)
    {
        _ = RespondAsync(text, 0);
        return ValueTask.CompletedTask;
    }

    public ValueTask SendToolResponseAsync(IReadOnlyList<FunctionResponse> responses, CancellationToken ct)
    {
        foreach (var r in responses)
            if (r.Id == _pendingToolId) _pendingTool?.TrySetResult(JsonSerializer.SerializeToElement(r.Response, r.Response.GetType()));
        return ValueTask.CompletedTask;
    }

    private async Task RespondAsync(string? text, double audioSeconds)
    {
        // New input while answering interrupts the previous answer, as the real server does.
        var previous = Interlocked.Exchange(ref _responseCts, CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token));
        if (previous is not null && !previous.IsCancellationRequested)
        {
            previous.Cancel();
            _events.Writer.TryWrite(new InterruptedEvent());
        }
        var token = _responseCts!.Token;
        try
        {
            string reply;
            if (interview)
            {
                if (text is null)
                    _events.Writer.TryWrite(new InputTranscriptEvent($"(simulated: {audioSeconds:0.0} s of audio received)"));
                reply = text switch
                {
                    MockInterview.OpenPrompt => "(simulated) Tell me about a recent project and the part you owned.",
                    MockInterview.DebriefPrompt => "(simulated) Practice complete. Connect Gemini for feedback. For another attempt, explain a decision you made and how you measured the result.",
                    _ => "(simulated) What trade-off did you consider, and how did you know your approach worked?",
                };
            }
            else if (text is null)
            {
                _events.Writer.TryWrite(new InputTranscriptEvent($"(simulated: {audioSeconds:0.0} s of audio received)"));
                reply = $"(simulated) I heard about {audioSeconds:0.0} seconds of audio. Speech recognition needs real Gemini; type to me to test memory.";
            }
            else reply = await ReplyToTextAsync(text).ConfigureAwait(false);

            foreach (var word in reply.Split(' '))
            {
                token.ThrowIfCancellationRequested();
                _events.Writer.TryWrite(new OutputTranscriptEvent(word + " "));
                if (!interview) _events.Writer.TryWrite(new AudioEvent(Tone(word.Length)));
                await Task.Delay(15, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            _events.Writer.TryWrite(new GenerationCompleteEvent());
            _events.Writer.TryWrite(new TurnCompleteEvent());
        }
        catch (OperationCanceledException) { }
        catch (TimeoutException) { }
    }

    private async Task<string> ReplyToTextAsync(string text)
    {
        switch (LocalMemoryCommands.Parse(text))
        {
            case SetNameIntent n:
                return Status(await CallAsync(MemoryTools.Save, new { subject = "user", key = "name", value = n.Name, kind = "first_person_statement", user_quote = text })) is "saved" or "already_known"
                    ? $"(simulated) Nice to meet you, {n.Name}!" : "(simulated) I didn't save that.";
            case SetPreferredNameIntent p:
                return Status(await CallAsync(MemoryTools.Save, new { subject = "user", key = "preferred_name", value = p.Name, kind = "correction", user_quote = text })) is "saved" or "already_known"
                    ? $"(simulated) Okay, I'll call you {p.Name}." : "(simulated) I didn't save that.";
            case SetResponseLengthIntent l:
                await CallAsync(MemoryTools.Save, new { subject = "user", key = "response_length", value = l.Length, kind = "explicit_request", user_quote = text });
                return $"(simulated) Got it, {l.Length} answers.";
            case RememberNoteIntent note:
                await CallAsync(MemoryTools.Save, new { subject = "user", key = "note", value = note.Note, kind = "explicit_request", user_quote = text });
                return "(simulated) Okay, I'll remember that.";
            case AskNameIntent:
                var recall = await CallAsync(MemoryTools.Recall, new { query = "name" });
                if (recall.TryGetProperty("data", out var data) && data.TryGetProperty("profile", out var profile))
                {
                    var name = profile.TryGetProperty("name", out var nm) ? nm.GetString() : null;
                    var pref = profile.TryGetProperty("preferred_name", out var pn) ? pn.GetString() : null;
                    if (name is not null && pref is not null && !string.Equals(name, pref, StringComparison.OrdinalIgnoreCase))
                        return $"(simulated) Your name is {name}, and you like to be called {pref}.";
                    if ((pref ?? name) is { } any) return $"(simulated) Your name is {any}.";
                }
                return "(simulated) I don't know your name yet.";
            case AskMemoriesIntent:
                var all = await CallAsync(MemoryTools.Recall, new { query = "everything" });
                return "(simulated) Saved memory: " + (all.TryGetProperty("data", out var d) ? d.GetRawText() : "nothing");
            case ForgetNameIntent:
                await CallAsync(MemoryTools.Forget, new { target = "key", key = "name", user_quote = text });
                return "(simulated) Done, I forgot your name.";
            case ForgetTopicIntent t:
                await CallAsync(MemoryTools.Forget, new { target = "topic", topic = t.Topic, user_quote = text });
                return $"(simulated) Done, I forgot what you told me about {t.Topic}.";
            case ClearAllIntent:
                var first = await CallAsync(MemoryTools.Forget, new { target = "all", user_quote = text });
                return Status(first) == "confirmation_required" ? "(simulated) Are you sure you want me to forget everything? Say 'yes, clear all my memories'." : "(simulated) Cleared.";
            default:
                if (text.StartsWith("yes", StringComparison.OrdinalIgnoreCase) && text.Contains("clear", StringComparison.OrdinalIgnoreCase))
                {
                    var r = await CallAsync(MemoryTools.Forget, new { target = "all", confirmed = true, user_quote = text });
                    return Status(r) == "cleared" ? "(simulated) All memories cleared." : "(simulated) I didn't clear anything.";
                }
                return $"(simulated) You said: {text}";
        }
    }

    private async Task<JsonElement> CallAsync(string name, object args)
    {
        var id = $"sim-{++_callCounter}";
        _pendingToolId = id;
        _pendingTool = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _events.Writer.TryWrite(new ToolCallEvent([new FunctionCall(id, name, JsonSerializer.SerializeToElement(args))]));
        return await _pendingTool.Task.WaitAsync(TimeSpan.FromSeconds(5), _lifetime.Token).ConfigureAwait(false);
    }

    private static string? Status(JsonElement response) =>
        response.ValueKind == JsonValueKind.Object && response.TryGetProperty("status", out var s) ? s.GetString() : null;

    /// <summary>A short, soft 24 kHz tone burst per word so playback and the mouth animation can be exercised.</summary>
    private static byte[] Tone(int letters)
    {
        int samples = 24000 * Math.Clamp(letters * 45 + 60, 120, 450) / 1000;
        var pcm = new byte[samples * 2];
        double freq = 330 + letters * 25;
        for (int i = 0; i < samples; i++)
        {
            double env = Math.Sin(Math.PI * i / samples);
            short v = (short)(Math.Sin(2 * Math.PI * freq * i / 24000) * env * 6000);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), v);
        }
        return pcm;
    }

    public Task CloseAsync()
    {
        _lifetime.Cancel();
        _events.Writer.TryWrite(new ClosedEvent(null));
        _events.Writer.TryComplete();
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        // The CTS is not disposed: in-flight simulated replies may still observe its (cancelled) token.
        _ = CloseAsync();
        return ValueTask.CompletedTask;
    }
}
