using System.Net.WebSockets;
using System.Threading.Channels;
using Buddy.Core.Common;

namespace Buddy.Core.Gemini;

/// <summary>
/// One Gemini Live WebSocket connection. Sends are serialized; the receive loop turns server frames into events.
/// The API key is only placed in the connection URI and is never logged.
/// </summary>
public sealed class GeminiLiveTransport : ILiveTransport
{
    public const string Endpoint = "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";
    private const int MaxMessageBytes = 8 * 1024 * 1024;

    private readonly Func<string?> _apiKey;
    private readonly TimeSpan _connectTimeout;
    private readonly Channel<LiveEvent> _events = Channel.CreateBounded<LiveEvent>(new BoundedChannelOptions(512)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource _setup = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ClientWebSocket? _socket;
    private Task? _receiveLoop;
    private int _closed;

    public GeminiLiveTransport(Func<string?> apiKey, TimeSpan? connectTimeout = null)
    {
        _apiKey = apiKey;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
    }

    public bool IsSimulated => false;
    public ChannelReader<LiveEvent> Events => _events.Reader;

    public async Task ConnectAsync(LiveSessionConfig config, CancellationToken ct)
    {
        var key = _apiKey();
        if (string.IsNullOrWhiteSpace(key)) throw new LiveException(new LiveError(LiveErrorKind.MissingKey, "no API key configured"));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        timeout.CancelAfter(_connectTimeout);

        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.CollectHttpResponseDetails = true;
        _socket = socket;
        try
        {
            await socket.ConnectAsync(new Uri($"{Endpoint}?key={Uri.EscapeDataString(key)}"), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LiveException(new LiveError(LiveErrorKind.Timeout, "connect timed out"));
        }
        catch (WebSocketException ex)
        {
            var status = (int)socket.HttpStatusCode;
            throw new LiveException(status > 0
                ? LiveErrors.FromHttpStatus(status, Sanitizer.Clean(ex.Message))
                : new LiveError(LiveErrorKind.Network, Sanitizer.Clean(ex.Message)));
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException)
        {
            throw new LiveException(new LiveError(LiveErrorKind.Network, Sanitizer.Clean(ex.Message)));
        }

        _receiveLoop = Task.Run(ReceiveLoopAsync);
        await SendRawAsync(LiveMessageWriter.Setup(config), timeout.Token).ConfigureAwait(false);

        try
        {
            await _setup.Task.WaitAsync(timeout.Token).ConfigureAwait(false); // rethrows a setup failure
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LiveException(new LiveError(LiveErrorKind.Timeout, "setup not acknowledged"));
        }
    }

    public ValueTask SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct) => SendRawAsync(LiveMessageWriter.Audio(pcm16k), ct);
    public ValueTask SendActivityStartAsync(CancellationToken ct) => SendRawAsync(LiveMessageWriter.ActivityStart(), ct);
    public ValueTask SendActivityEndAsync(CancellationToken ct) => SendRawAsync(LiveMessageWriter.ActivityEnd(), ct);
    public ValueTask SendAudioStreamEndAsync(CancellationToken ct) => SendRawAsync(LiveMessageWriter.AudioStreamEnd(), ct);
    public ValueTask SendTextAsync(string text, CancellationToken ct) => SendRawAsync(LiveMessageWriter.Text(text), ct);
    public ValueTask SendVideoFrameAsync(ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct) => SendRawAsync(LiveMessageWriter.Video(image, mimeType), ct);

    public ValueTask SendTextWithImageAsync(string text, ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct) => SendRawAsync(LiveMessageWriter.TextWithImage(text, image, mimeType), ct);

    /// <summary>Sends an already-serialized client message (protocol probes in tools/Buddy.LiveCheck).</summary>
    public ValueTask SendRawJsonAsync(byte[] json, CancellationToken ct) => SendRawAsync(json, ct);
    public ValueTask SendToolResponseAsync(IReadOnlyList<FunctionResponse> responses, CancellationToken ct) => SendRawAsync(LiveMessageWriter.ToolResponse(responses), ct);

    private async ValueTask SendRawAsync(byte[] payload, CancellationToken ct)
    {
        var socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open)
            throw new LiveException(new LiveError(LiveErrorKind.Network, "connection is not open"));
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(payload, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }
        catch (WebSocketException ex)
        {
            throw new LiveException(new LiveError(LiveErrorKind.Network, Sanitizer.Clean(ex.Message)));
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync()
    {
        var socket = _socket!;
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        LiveError? error = null;
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                message.SetLength(0);
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer.AsMemory(), _lifetime.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    message.Write(buffer, 0, result.Count);
                    if (message.Length > MaxMessageBytes) throw new InvalidDataException("server message too large");
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    var desc = Sanitizer.Clean(socket.CloseStatusDescription ?? "");
                    if (socket.CloseStatus != WebSocketCloseStatus.NormalClosure || !_setup.Task.IsCompleted)
                        error = LiveErrors.FromClose(socket.CloseStatus, desc);
                    Log.Info($"Live socket closed by server: {socket.CloseStatus} {desc}");
                    break;
                }

                foreach (var ev in LiveMessageParser.Parse(message.GetBuffer().AsSpan(0, (int)message.Length)))
                {
                    if (ev is SetupCompleteEvent) _setup.TrySetResult();
                    if (ev is ClosedEvent closed) { error = closed.Error; continue; }
                    await _events.Writer.WriteAsync(ev, _lifetime.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException ex)
        {
            error = new LiveError(LiveErrorKind.Network, Sanitizer.Clean(ex.Message));
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException)
        {
            error = new LiveError(LiveErrorKind.Protocol, ex.Message);
        }
        finally
        {
            if (error is not null) Log.Warn($"Live connection ended: {error.Kind} {error.Message}");
            _setup.TrySetException(new LiveException(error ?? new LiveError(LiveErrorKind.Network, "closed before setup completed")));
            _events.Writer.TryWrite(new ClosedEvent(error));
            _events.Writer.TryComplete();
        }
    }

    public async Task CloseAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        var socket = _socket;
        if (socket is { State: WebSocketState.Open or WebSocketState.CloseReceived })
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
        }
        _lifetime.Cancel();
        socket?.Abort();
        if (_receiveLoop is not null)
        {
            try { await _receiveLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        _socket?.Dispose();
        _lifetime.Dispose();
        _sendLock.Dispose();
    }
}
