using System.Text.Json;
using System.Threading.Channels;

namespace Buddy.Core.Gemini;

public enum LiveErrorKind { InvalidCredentials, ModelUnavailable, Quota, Network, Timeout, Protocol, Server, MissingKey }

public sealed record LiveError(LiveErrorKind Kind, string Message)
{
    /// <summary>Errors that a retry cannot fix without user action.</summary>
    public bool IsPermanent => Kind is LiveErrorKind.InvalidCredentials or LiveErrorKind.ModelUnavailable or LiveErrorKind.MissingKey or LiveErrorKind.Protocol;

    public string UserMessage => Kind switch
    {
        LiveErrorKind.InvalidCredentials => "Gemini rejected the API key. Check it in Settings.",
        LiveErrorKind.ModelUnavailable => "The configured Gemini model is unavailable. Check the model name in Settings.",
        LiveErrorKind.Quota => "Gemini quota or rate limit reached. Try again later.",
        LiveErrorKind.Network => "I can't reach Gemini right now (network).",
        LiveErrorKind.Timeout => "Gemini took too long to answer.",
        LiveErrorKind.MissingKey => "No Gemini API key yet. Add one in Settings.",
        LiveErrorKind.Protocol => "Gemini refused the session setup.",
        _ => "Gemini had a problem. Try again.",
    };
}

public sealed class LiveException(LiveError error) : Exception(error.Message)
{
    public LiveError Error { get; } = error;
}

public sealed record FunctionCall(string Id, string Name, JsonElement Args);
/// <summary>A tool result; <paramref name="Image"/> is attached as an inline part (verified to reach gemini-3.8-live).</summary>
public sealed record FunctionResponse(string Id, string Name, object Response, byte[]? Image = null, string? ImageMime = null);

public sealed record UsageInfo(int PromptTokens, int ResponseTokens, int TotalTokens, int ToolUsePromptTokens, int ThoughtsTokens);

public abstract record LiveEvent;
public sealed record SetupCompleteEvent : LiveEvent;
public sealed record AudioEvent(byte[] Pcm24k) : LiveEvent;
public sealed record InputTranscriptEvent(string Text) : LiveEvent;
public sealed record OutputTranscriptEvent(string Text) : LiveEvent;
public sealed record ToolCallEvent(IReadOnlyList<FunctionCall> Calls) : LiveEvent;
public sealed record ToolCallCancellationEvent(IReadOnlyList<string> Ids) : LiveEvent;
public sealed record InterruptedEvent : LiveEvent;
public sealed record GenerationCompleteEvent : LiveEvent;
public sealed record TurnCompleteEvent : LiveEvent;
public sealed record GoAwayEvent(TimeSpan TimeLeft) : LiveEvent;
public sealed record ResumptionUpdateEvent(string? Handle, bool Resumable) : LiveEvent;
public sealed record UsageEvent(UsageInfo Usage) : LiveEvent;
/// <summary>Terminal event: the connection ended. Error is null for a clean close.</summary>
public sealed record ClosedEvent(LiveError? Error) : LiveEvent;

public sealed record LiveSessionConfig(
    string Model,
    string SystemInstruction,
    string Voice,
    bool ManualActivity,
    string ToolsJson,
    string? ResumptionHandle,
    bool TurnIncludesAllInput = true);

/// <summary>One live connection. Create a new instance per connection; connections are not assumed to last.</summary>
public interface ILiveTransport : IAsyncDisposable
{
    bool IsSimulated { get; }
    ChannelReader<LiveEvent> Events { get; }
    /// <summary>Connects and sends setup. Completes when the server acknowledges setup; throws <see cref="LiveException"/>.</summary>
    Task ConnectAsync(LiveSessionConfig config, CancellationToken ct);
    ValueTask SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct);
    ValueTask SendActivityStartAsync(CancellationToken ct);
    ValueTask SendActivityEndAsync(CancellationToken ct);
    ValueTask SendAudioStreamEndAsync(CancellationToken ct);
    ValueTask SendTextAsync(string text, CancellationToken ct);
    /// <summary>One screen frame (JPEG/PNG), used inside a voice activity. The Live API accepts at most one frame per second.</summary>
    ValueTask SendVideoFrameAsync(ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct);
    /// <summary>A typed message with a screenshot in the same user turn (frames sent loosely before typed text are ignored).</summary>
    ValueTask SendTextWithImageAsync(string text, ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct);
    ValueTask SendToolResponseAsync(IReadOnlyList<FunctionResponse> responses, CancellationToken ct);
    Task CloseAsync();
}

/// <summary>Exponential backoff for unplanned disconnects during an active conversation.</summary>
public sealed class ReconnectPolicy(int maxAttempts = 5, double baseSeconds = 0.5, double maxSeconds = 20)
{
    public int Attempts { get; private set; }
    public bool CanRetry => Attempts < maxAttempts;

    public TimeSpan NextDelay()
    {
        var seconds = Math.Min(maxSeconds, baseSeconds * Math.Pow(2, Attempts));
        Attempts++;
        return TimeSpan.FromSeconds(seconds);
    }

    public void Reset() => Attempts = 0;
}
