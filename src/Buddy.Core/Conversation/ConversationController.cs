using System.Text;
using System.Threading.Channels;
using Buddy.Core.Audio;
using Buddy.Core.Common;
using Buddy.Core.Gemini;
using Buddy.Core.Memory;
using Buddy.Core.Settings;

namespace Buddy.Core.Conversation;

public sealed class ConversationDependencies
{
    public required Func<AppSettings> Settings { get; init; }
    public required MemoryService Memory { get; init; }
    /// <summary>Creates a fresh transport for one connection (real or simulated, chosen from settings).</summary>
    public required Func<AppSettings, ILiveTransport> TransportFactory { get; init; }
    public required Func<bool> HasCredentials { get; init; }
    public required Func<IMicrophone> MicrophoneFactory { get; init; }
    public required Func<ISpeaker> SpeakerFactory { get; init; }
    public required PlaybackBuffer Playback { get; init; }
    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>
/// Conversation orchestration. All state lives on a single actor loop: public methods only post commands, so the UI
/// thread never blocks on audio, network or SQLite. Network connect, audio upload and event reading run as separate
/// tasks that post their results back to the loop. Stale results from old connections are ignored by connection id.
/// </summary>
public sealed class ConversationController : IAsyncDisposable
{
    private const int MinimumTurnChunks = 5; // 200 ms
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan SpeakerIdleStop = TimeSpan.FromSeconds(3);

    private readonly ConversationDependencies _deps;
    private readonly Channel<Func<Task>> _commands = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _loop;
    private readonly InputQueue _input = new(maxAudioChunks: 150); // 6 s of audio at 40 ms per chunk
    private readonly CapturePipeline _capture;
    private readonly EnergyVad _vad = new();
    private readonly ReconnectPolicy _reconnect = new();

    // ---- actor-owned state ----
    private PetStatus _status;
    private AppSettings _settings;
    private ConnectionState _connection = ConnectionState.Disconnected;
    private ActivityState _activity = ActivityState.Idle;
    private LiveError? _lastError;
    private ILiveTransport? _transport;
    private CancellationTokenSource? _connectionCts;
    private int _connectionId;
    private IMicrophone? _mic;
    private ISpeaker? _speaker;
    private bool _micMuted, _speakerMuted, _handsFree, _hidden, _locked;
    private bool _pttActive;
    private bool _suppressResponse;      // drop the rest of the current model turn (stop / mic mute / timeout)
    private bool _awaitingInterruption;  // barge-in: drop old audio until the server confirms the interruption
    private bool _generating, _turnDone = true;
    private bool _goAwayPending, _contextStale;
    private bool _awaitingToolFollowUp; // tool response sent; the model's spoken follow-up has not started yet
    [ThreadStatic] private static bool t_inToolCall;
    private string? _resumptionHandle;
    private string? _pendingText;
    private long _lastActivityTicks, _waitingSinceTicks, _speakerIdleSinceTicks;
    private DateTimeOffset _lastInteraction;
    private readonly StringBuilder _userTurn = new();
    private readonly StringBuilder _modelTurn = new();
    private readonly List<string> _previousUtterances = new();
    private int _memoryCallsThisTurn;
    private bool _tickerRunning;

    // ---- shared with the audio thread ----
    private volatile bool _captureOpen;
    private volatile bool _handsFreeCapture;
    private long _captureGeneration;
    private int _turnChunks;
    private double _echoFactor = 4.0;

    public ConversationController(ConversationDependencies deps)
    {
        _deps = deps;
        _settings = deps.Settings();
        _micMuted = _settings.MicMuted;
        _speakerMuted = _settings.SpeakerMuted;
        _handsFree = _settings.IsHandsFree;
        _echoFactor = _settings.EchoGateFactor;
        deps.Playback.Muted = _speakerMuted;
        _lastInteraction = deps.Time.GetUtcNow();
        _status = BuildStatus();
        _capture = new CapturePipeline(OnCaptureChunk);
        // Read the tool flag on the raising thread: tool calls raise Changed synchronously on the actor thread.
        deps.Memory.Changed += change => { bool viaTool = t_inToolCall; Post(() => OnMemoryChanged(change, viaTool)); };
        _loop = Task.Run(RunLoopAsync);
        if (_handsFree && !_micMuted) Post(StartHandsFreeCapture);
    }

    public event Action<PetStatus>? StatusChanged;
    public event Action<Caption>? CaptionReceived;
    public event Action<string>? Notice;

    public PetStatus Status => Volatile.Read(ref _status);
    public float InputLevel => _capture.Level;
    public PlaybackBuffer Playback => _deps.Playback;
    public long DroppedInputChunks => _input.DroppedChunks;

    // ======================= public commands (thread-safe, non-blocking) =======================

    public void PushToTalkDown() => Post(OnPushToTalkDown);
    public void PushToTalkUp() => Post(OnPushToTalkUp);
    public void SendText(string text) => Post(() => OnSendText(text));
    public void StopResponse() => Post(OnStopResponse);
    public void SetMicMuted(bool muted) => Post(() => OnSetMicMuted(muted));
    public void SetSpeakerMuted(bool muted) => Post(() => OnSetSpeakerMuted(muted));
    public void SetHidden(bool hidden) => Post(() => OnSetHidden(hidden));
    public void SetSessionLocked(bool locked) => Post(() => OnSetLocked(locked));
    /// <summary>Stops any answer and closes the Gemini connection now (the next turn opens a fresh session).</summary>
    public void EndSession() => Post(() =>
    {
        OnStopResponse();
        _resumptionHandle = null;
        _ = CloseConnectionAsync("session ended");
    });

    /// <summary>Re-reads settings (mode, model, voice, persona). Context changes apply from the next session.</summary>
    public void ApplySettings() => Post(OnApplySettings);

    /// <summary>Completes after all previously posted commands have run (used by tests and shutdown).</summary>
    public Task FlushAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_commands.Writer.TryWrite(() => { tcs.TrySetResult(); return Task.CompletedTask; })) tcs.TrySetResult();
        return tcs.Task;
    }

    internal Task TickForTestAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() => { OnTick(); tcs.TrySetResult(); return Task.CompletedTask; });
        return tcs.Task;
    }

    private void Post(Func<Task> work) => _commands.Writer.TryWrite(work);
    private void Post(Action work) => _commands.Writer.TryWrite(() => { work(); return Task.CompletedTask; });

    private async Task RunLoopAsync()
    {
        await foreach (var work in _commands.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try { await work().ConfigureAwait(false); }
            catch (Exception ex) { Log.Error("Conversation command failed", ex); }
            PublishIfChanged();
        }
    }

    // ======================= push-to-talk =======================

    private void OnPushToTalkDown()
    {
        Touch();
        if (_hidden || _locked) return;
        if (_micMuted) { Say("Microphone is muted. Unmute it to talk."); return; }
        if (_handsFree) { BargeIn(); return; }
        if (_pttActive) return;

        BargeIn();
        CloseTurnRecords();
        _pttActive = true;
        _suppressResponse = false;
        ClearInput();
        _input.Enqueue(InputItem.Start);
        Interlocked.Exchange(ref _turnChunks, 0);
        if (!StartCapture(communications: false))
        {
            _pttActive = false;
            ClearInput();
            return;
        }
        _activity = ActivityState.Listening;
        _deps.Memory.NoteUserUtterance();
        EnsureConnection();
        EnsureTicker();
    }

    private void OnPushToTalkUp()
    {
        if (!_pttActive) return;
        _pttActive = false;
        StopCapture(flush: true);
        Touch();
        if (Volatile.Read(ref _turnChunks) < MinimumTurnChunks)
        {
            // Too short to be speech: nothing goes to Gemini if it has not been sent yet.
            bool startMayHaveBeenSent = _connection == ConnectionState.Connected;
            ClearInput();
            if (startMayHaveBeenSent) { _input.Enqueue(InputItem.End); _suppressResponse = true; }
            _activity = ActivityState.Idle;
            Say("Hold the talk button while you speak.");
            return;
        }
        _input.Enqueue(InputItem.End);
        _activity = ActivityState.Waiting;
        _waitingSinceTicks = NowTicks;
    }

    /// <summary>
    /// Speaking over the pet: stop its audio now. For voice activity the server answers with "interrupted", so leftovers
    /// of the old answer are dropped until then; typed input has no such acknowledgement and only clears playback.
    /// </summary>
    private void BargeIn(bool expectServerInterrupt = true)
    {
        if (_activity == ActivityState.Speaking || !_deps.Playback.IsEmpty || _generating)
        {
            _deps.Playback.Clear();
            if (_generating && expectServerInterrupt) _awaitingInterruption = true;
            _generating = false;
            _turnDone = true;
            if (_activity == ActivityState.Speaking) _activity = ActivityState.Idle;
        }
    }

    // ======================= typed input =======================

    private void OnSendText(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || text.Length > 2000) return;
        Touch();
        BargeIn(expectServerInterrupt: false);
        CloseTurnRecords();
        _deps.Memory.NoteUserUtterance();
        _userTurn.Append(text);
        CaptionReceived?.Invoke(new Caption("user", text, true));

        bool simulated = _settings.SimulatedMode;
        if (!simulated && !_deps.HasCredentials())
        {
            AnswerOffline(text, LiveErrorKind.MissingKey);
            return;
        }
        _suppressResponse = false;
        _activity = ActivityState.Waiting;
        _waitingSinceTicks = NowTicks;
        if (_connection == ConnectionState.Connected && _transport is { } t)
            _ = SendSafeAsync(t, _connectionId, (tr, ct) => tr.SendTextAsync(text, ct));
        else
        {
            _pendingText = text;
            EnsureConnection();
        }
        EnsureTicker();
    }

    private void AnswerOffline(string text, LiveErrorKind reason)
    {
        var answer = _deps.Memory.AnswerLocally(text)
                     ?? (reason == LiveErrorKind.MissingKey
                         ? "I need a Gemini API key to chat. Add one in Settings — I can still answer memory questions offline."
                         : "I'm offline right now, but I can still answer memory questions like \"what's my name?\"");
        _modelTurn.Clear().Append(answer);
        CaptionReceived?.Invoke(new Caption("assistant", answer, true));
        CloseTurnRecords(localOnly: true);
        _activity = ActivityState.Idle;
    }

    // ======================= stop / mute / visibility =======================

    private void OnStopResponse()
    {
        Touch();
        _deps.Playback.Clear();
        if (_generating || _activity == ActivityState.Waiting) _suppressResponse = true;
        _generating = false;
        _turnDone = true;
        _pendingText = null;
        if (_activity is ActivityState.Speaking or ActivityState.Waiting) _activity = ActivityState.Idle;
        CloseTurnRecords();
    }

    private void OnSetMicMuted(bool muted)
    {
        if (_micMuted == muted) return;
        _micMuted = muted;
        PersistToggle(s => s.MicMuted = muted);
        if (muted)
        {
            bool wasPtt = _pttActive;
            bool vadInSpeech = _vad.InSpeech;
            _pttActive = false;
            StopCapture(flush: false);
            ClearInput(); // pending unsent microphone audio is discarded, never transmitted
            if ((wasPtt || vadInSpeech) && _connection == ConnectionState.Connected)
            {
                // Close the open turn so the server is not left waiting, and discard whatever it answers to the partial audio.
                _input.Enqueue(wasPtt ? InputItem.End : InputItem.StreamEnd);
                _suppressResponse = true;
            }
            if (_activity is ActivityState.Listening) _activity = ActivityState.Idle;
        }
        else if (_handsFree && !_hidden && !_locked)
        {
            StartHandsFreeCapture();
        }
    }

    private void OnSetSpeakerMuted(bool muted)
    {
        _speakerMuted = muted;
        _deps.Playback.Muted = muted;
        PersistToggle(s => s.SpeakerMuted = muted);
    }

    /// <summary>
    /// Hidden pet = quiet pet: capture stops, any answer is stopped and the connection closes. Mute settings are not
    /// changed. Showing it again resumes hands-free listening only if hands-free mode is on.
    /// </summary>
    private void OnSetHidden(bool hidden)
    {
        if (_hidden == hidden) return;
        _hidden = hidden;
        if (hidden) GoQuiet("hidden");
        else if (_handsFree && !_micMuted && !_locked) StartHandsFreeCapture();
    }

    private void OnSetLocked(bool locked)
    {
        if (_locked == locked) return;
        _locked = locked;
        if (locked) GoQuiet("session locked");
        else if (_handsFree && !_micMuted && !_hidden) StartHandsFreeCapture();
    }

    private void GoQuiet(string reason)
    {
        _pttActive = false;
        StopCapture(flush: false);
        ClearInput();
        OnStopResponse();
        _activity = ActivityState.Idle;
        _ = CloseConnectionAsync(reason);
    }

    private void OnApplySettings()
    {
        var old = _settings;
        _settings = _deps.Settings();
        _echoFactor = _settings.EchoGateFactor;
        bool sessionShapeChanged = old.Model != _settings.Model || old.Voice != _settings.Voice || old.SimulatedMode != _settings.SimulatedMode ||
                                   old.CompanionName != _settings.CompanionName || old.Personality != _settings.Personality ||
                                   old.Mode != _settings.Mode;
        if (sessionShapeChanged)
        {
            _contextStale = true;
            _resumptionHandle = null;
        }
        if (old.InputDeviceId != _settings.InputDeviceId && _mic is not null) { StopCapture(false); _mic.Dispose(); _mic = null; }
        if (old.OutputDeviceId != _settings.OutputDeviceId && _speaker is not null) { _speaker.Dispose(); _speaker = null; }

        if (_handsFree != _settings.IsHandsFree)
        {
            _handsFree = _settings.IsHandsFree;
            _pttActive = false;
            StopCapture(false);
            ClearInput();
            _ = CloseConnectionAsync("mode changed");
            if (_handsFree && !_micMuted && !_hidden && !_locked) StartHandsFreeCapture();
        }
        else if (sessionShapeChanged && IsQuiet) _ = CloseConnectionAsync("settings changed");
    }

    private void OnMemoryChanged(MemoryChange change, bool viaTool)
    {
        // Updates made through a tool call are already known to the model (it received the tool response).
        if (viaTool && change.Kind == MemoryChangeKind.Updated) return;
        // Deletions (and UI edits) invalidate what the live session has seen: rebuild context from the database next session.
        _contextStale = true;
        _resumptionHandle = null;
        if (IsQuiet && _connection == ConnectionState.Connected) _ = CloseConnectionAsync("memory changed");
    }

    // ======================= hands-free =======================

    private void StartHandsFreeCapture()
    {
        if (!_handsFree || _micMuted || _hidden || _locked || _captureOpen) return;
        _vad.Reset();
        if (StartCapture(communications: true)) EnsureTicker();
    }

    private void OnHandsFreeSpeechStart()
    {
        Touch();
        BargeIn();
        CloseTurnRecords();
        _suppressResponse = false;
        _deps.Memory.NoteUserUtterance();
        _activity = ActivityState.Listening;
        EnsureConnection();
        EnsureTicker();
    }

    private void OnHandsFreeSpeechEnd()
    {
        if (_activity == ActivityState.Listening)
        {
            _activity = ActivityState.Waiting;
            _waitingSinceTicks = NowTicks;
        }
    }

    // ======================= microphone =======================

    private bool StartCapture(bool communications)
    {
        try
        {
            _mic ??= CreateMicrophone();
            _capture.Reset();
            _captureGeneration = _input.Generation;
            _handsFreeCapture = communications;
            _captureOpen = true;
            _mic.Start(_settings.InputDeviceId, communications);
            return true;
        }
        catch (Exception ex)
        {
            _captureOpen = false;
            Log.Error("Microphone start failed", ex);
            Say("I can't open the microphone. Check the input device in Settings or Windows privacy settings.");
            _mic?.Dispose();
            _mic = null;
            return false;
        }
    }

    private void StopCapture(bool flush)
    {
        if (_mic is null) { _captureOpen = false; return; }
        if (!flush) _captureOpen = false;
        try { _mic.Stop(); } catch (Exception ex) { Log.Error("Microphone stop failed", ex); }
        if (flush && _captureOpen) _capture.Flush();
        _captureOpen = false;
        _capture.Reset();
        _vad.Reset();
    }

    private IMicrophone CreateMicrophone()
    {
        var mic = _deps.MicrophoneFactory();
        mic.DataAvailable += (data, format) =>
        {
            if (_captureOpen) _capture.Process(data, format);
        };
        mic.Faulted += ex => Post(() => OnMicrophoneFaulted(ex));
        return mic;
    }

    private void OnMicrophoneFaulted(Exception? ex)
    {
        Log.Error("Microphone stopped unexpectedly", ex);
        bool wasCapturing = _captureOpen;
        _captureOpen = false;
        _mic?.Dispose();
        _mic = null;
        if (!wasCapturing) return;
        if (_pttActive)
        {
            _pttActive = false;
            _input.Enqueue(InputItem.End);
            _activity = ActivityState.Waiting;
            _waitingSinceTicks = NowTicks;
        }
        Say("The microphone disconnected. I'll use the default microphone next time.");
        if (_settings.InputDeviceId is not null) _settings.InputDeviceId = null;
        if (_handsFree) StartHandsFreeCapture();
    }

    /// <summary>Capture thread: one 40 ms, 16 kHz PCM16 chunk.</summary>
    private void OnCaptureChunk(byte[] chunk, float rms)
    {
        if (!_captureOpen) return;
        long generation = Interlocked.Read(ref _captureGeneration);
        if (!_handsFreeCapture)
        {
            if (_input.Enqueue(InputItem.Chunk(chunk), generation)) Interlocked.Increment(ref _turnChunks);
            return;
        }
        double echo = _deps.Playback.RecentlyActive(TimeSpan.FromMilliseconds(400)) ? Volatile.Read(ref _echoFactor) : 1.0;
        bool wasSpeech = _vad.InSpeech;
        var (send, ended) = _vad.Feed(chunk, rms, echo);
        if (!wasSpeech && _vad.InSpeech) Post(OnHandsFreeSpeechStart);
        foreach (var c in send) _input.Enqueue(InputItem.Chunk(c), generation);
        if (ended)
        {
            _input.Enqueue(InputItem.StreamEnd, generation);
            Post(OnHandsFreeSpeechEnd);
        }
    }

    // ======================= connection lifecycle =======================

    private void EnsureConnection()
    {
        if (_connection is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting) return;
        _reconnect.Reset();
        StartConnect(resume: false);
    }

    private void StartConnect(bool resume)
    {
        if (!_settings.SimulatedMode && !_deps.HasCredentials())
        {
            OnConnectFailed(_connectionId, new LiveError(LiveErrorKind.MissingKey, "no API key"));
            return;
        }
        _connection = resume ? ConnectionState.Reconnecting : ConnectionState.Connecting;
        int id = ++_connectionId;
        var config = BuildSessionConfig(resume && !_contextStale ? _resumptionHandle : null);
        if (!resume || _contextStale) _contextStale = false;
        var transport = _deps.TransportFactory(_settings);
        var shutdown = _shutdown.Token;
        Log.Info($"Connecting (id {id}, {(transport.IsSimulated ? "simulated" : config.Model)}, resume={config.ResumptionHandle is not null})");
        _ = Task.Run(async () =>
        {
            try
            {
                await transport.ConnectAsync(config, shutdown).ConfigureAwait(false);
                Post(() => OnConnected(id, transport));
            }
            catch (Exception ex)
            {
                await transport.DisposeAsync().ConfigureAwait(false);
                if (ex is OperationCanceledException && shutdown.IsCancellationRequested) return;
                var error = ex is LiveException le ? le.Error : new LiveError(LiveErrorKind.Network, Sanitizer.Clean(ex.Message));
                Post(() => OnConnectFailed(id, error));
            }
        });
    }

    private LiveSessionConfig BuildSessionConfig(string? resumptionHandle)
    {
        var context = _deps.Memory.BuildSessionContext(_settings.MemoryTokenBudget);
        var system = Persona.BuildSystemInstruction(_settings, _deps.Memory.Store.GetProfile(), context);
        return new LiveSessionConfig(_settings.Model, system, _settings.Voice, ManualActivity: !_handsFree, _deps.Memory.ToolsJson, resumptionHandle);
    }

    private void OnConnected(int id, ILiveTransport transport)
    {
        if (id != _connectionId || _shutdown.IsCancellationRequested || _connection is not (ConnectionState.Connecting or ConnectionState.Reconnecting))
        {
            _ = transport.DisposeAsync().AsTask();
            return;
        }
        _transport = transport;
        _connection = ConnectionState.Connected;
        _lastError = null;
        _reconnect.Reset();
        _lastActivityTicks = NowTicks;
        _connectionCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        var ct = _connectionCts.Token;
        _ = Task.Run(() => PumpInputAsync(id, transport, ct));
        _ = Task.Run(() => ReadEventsAsync(id, transport, ct));
        if (_pendingText is { } text)
        {
            _pendingText = null;
            _ = SendSafeAsync(transport, id, (t, c) => t.SendTextAsync(text, c));
        }
        Log.Info($"Connected (id {id})");
        EnsureTicker();
    }

    private void OnConnectFailed(int id, LiveError error)
    {
        if (id != _connectionId) return;
        Log.Warn($"Connect failed: {error.Kind}");
        if (_connection == ConnectionState.Reconnecting && !error.IsPermanent && _reconnect.CanRetry)
        {
            ScheduleReconnect();
            return;
        }
        _connection = ConnectionState.Error;
        _lastError = error;
        if (_pttActive) { _pttActive = false; StopCapture(false); }
        ClearInput();
        if (_pendingText is { } text)
        {
            _pendingText = null;
            _userTurn.Clear();
            _userTurn.Append(text);
            AnswerOffline(text, error.Kind);
            Say(error.UserMessage);
        }
        else
        {
            Say(error.UserMessage);
        }
        if (_activity != ActivityState.Speaking) _activity = ActivityState.Idle;
    }

    private void ScheduleReconnect()
    {
        var delay = _reconnect.NextDelay();
        _connection = ConnectionState.Reconnecting;
        int expected = _connectionId;
        Log.Info($"Reconnecting in {delay.TotalSeconds:0.0}s (attempt {_reconnect.Attempts})");
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(delay, _deps.Time, _shutdown.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            Post(() => { if (_connectionId == expected && _connection == ConnectionState.Reconnecting) StartConnect(resume: true); });
        });
    }

    private void OnConnectionLost(int id, LiveError? error)
    {
        if (id != _connectionId || _transport is null) return;
        DetachTransport();
        bool conversationActive = _pttActive || _activity is ActivityState.Waiting or ActivityState.Listening || _generating || _pendingText is not null;
        if (conversationActive && (error is null || !error.IsPermanent) && _reconnect.CanRetry && !_shutdown.IsCancellationRequested)
        {
            Log.Info("Connection lost mid-conversation; resuming.");
            // Audio already in flight is lost. Restart the open turn on the new connection so markers stay paired.
            ClearInput();
            if (_pttActive) _input.Enqueue(InputItem.Start);
            else if (_activity == ActivityState.Waiting && _pendingText is null)
            {
                _activity = ActivityState.Idle;
                Say("The connection dropped. Please say that again.");
            }
            ScheduleReconnect();
            return;
        }
        _connection = error is null ? ConnectionState.Disconnected : ConnectionState.Error;
        _lastError = error;
        if (error is not null) Say(error.UserMessage);
        if (_pttActive) { _pttActive = false; StopCapture(false); }
        if (_activity is ActivityState.Listening or ActivityState.Waiting) _activity = ActivityState.Idle;
    }

    private void DetachTransport()
    {
        var transport = _transport;
        _transport = null;
        _connectionCts?.Cancel();
        _connectionCts?.Dispose();
        _connectionCts = null;
        _generating = false;
        if (transport is not null) _ = transport.DisposeAsync().AsTask();
    }

    private async Task CloseConnectionAsync(string reason)
    {
        _connectionId++; // invalidates any in-flight connect or event from the old connection
        _pendingText = null;
        var transport = _transport;
        DetachTransport();
        if (transport is not null) Log.Info($"Closed connection ({reason})");
        _connection = ConnectionState.Disconnected;
        _goAwayPending = false;
        if (transport is not null)
        {
            try { await transport.CloseAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is TimeoutException or LiveException or ObjectDisposedException) { }
        }
    }

    private async Task PumpInputAsync(int id, ILiveTransport transport, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var item = await _input.DequeueAsync(ct).ConfigureAwait(false);
                switch (item.Kind)
                {
                    case InputKind.Audio: await transport.SendAudioAsync(item.Audio, ct).ConfigureAwait(false); break;
                    case InputKind.ActivityStart: await transport.SendActivityStartAsync(ct).ConfigureAwait(false); break;
                    case InputKind.ActivityEnd: await transport.SendActivityEndAsync(ct).ConfigureAwait(false); break;
                    case InputKind.AudioStreamEnd: await transport.SendAudioStreamEndAsync(ct).ConfigureAwait(false); break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (LiveException ex) { Post(() => OnConnectionLost(id, ex.Error)); }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            Post(() => OnConnectionLost(id, new LiveError(LiveErrorKind.Network, ex.Message)));
        }
    }

    private async Task ReadEventsAsync(int id, ILiveTransport transport, CancellationToken ct)
    {
        try
        {
            await foreach (var ev in transport.Events.ReadAllAsync(ct).ConfigureAwait(false))
            {
                Post(() => OnLiveEvent(id, ev));
                if (ev is ClosedEvent) return;
            }
            Post(() => OnConnectionLost(id, null));
        }
        catch (OperationCanceledException) { }
    }

    private async Task SendSafeAsync(ILiveTransport transport, int id, Func<ILiveTransport, CancellationToken, ValueTask> send)
    {
        try { await send(transport, _shutdown.Token).ConfigureAwait(false); }
        catch (LiveException ex) { Post(() => OnConnectionLost(id, ex.Error)); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
    }

    // ======================= server events =======================

    private void OnLiveEvent(int id, LiveEvent ev)
    {
        if (id != _connectionId) return;
        switch (ev)
        {
            case AudioEvent audio:
                if (_suppressResponse || _awaitingInterruption) return;
                _awaitingToolFollowUp = false;
                _deps.Playback.Write(audio.Pcm24k);
                _generating = true;
                _turnDone = false;
                _waitingSinceTicks = 0;
                _activity = ActivityState.Speaking;
                EnsureSpeaker();
                break;
            case OutputTranscriptEvent output:
                if (_suppressResponse || _awaitingInterruption) return;
                _awaitingToolFollowUp = false;
                _modelTurn.Append(output.Text);
                if (_settings.ShowCaptions) CaptionReceived?.Invoke(new Caption("assistant", _modelTurn.ToString(), false));
                break;
            case InputTranscriptEvent input:
                _userTurn.Append(input.Text);
                if (_settings.ShowCaptions && _settings.ShowUserCaptions) CaptionReceived?.Invoke(new Caption("user", _userTurn.ToString().Trim(), false));
                break;
            case ToolCallEvent call:
                HandleToolCalls(id, call);
                break;
            case ToolCallCancellationEvent cancel:
                Log.Info($"Server cancelled {cancel.Ids.Count} tool call(s)");
                break;
            case InterruptedEvent:
                _deps.Playback.Clear();
                _awaitingInterruption = false;
                _generating = false;
                break;
            case GenerationCompleteEvent:
                _generating = false;
                break;
            case TurnCompleteEvent:
                OnTurnComplete();
                break;
            case GoAwayEvent goAway:
                Log.Info($"Server GoAway, {goAway.TimeLeft.TotalSeconds:0}s left");
                _goAwayPending = true;
                break;
            case ResumptionUpdateEvent update:
                if (update.Resumable && !string.IsNullOrEmpty(update.Handle)) _resumptionHandle = update.Handle;
                break;
            case UsageEvent usage:
                Log.Info($"Usage report: prompt={usage.Usage.PromptTokens} response={usage.Usage.ResponseTokens} total={usage.Usage.TotalTokens} toolPrompt={usage.Usage.ToolUsePromptTokens}");
                _deps.Memory.Store.AddUsage("live", usage.Usage.PromptTokens, usage.Usage.ResponseTokens, usage.Usage.TotalTokens);
                break;
            case ClosedEvent closed:
                OnConnectionLost(id, closed.Error);
                break;
        }
        _lastActivityTicks = NowTicks;
    }

    private void HandleToolCalls(int id, ToolCallEvent call)
    {
        var responses = new List<FunctionResponse>(call.Calls.Count);
        var evidence = new Evidence(_userTurn.ToString(), _previousUtterances.ToList());
        foreach (var fc in call.Calls)
        {
            t_inToolCall = true;
            MemoryResult result;
            try { result = _deps.Memory.HandleToolCall(fc.Name, fc.Args, evidence); }
            finally { t_inToolCall = false; }
            _memoryCallsThisTurn++;
            _deps.Memory.Store.AddUsage("memory_tool", 0, 0, 0);
            Log.Info($"Tool {fc.Name}: {result.Status}");
            responses.Add(new FunctionResponse(fc.Id, fc.Name, result.ToToolResponse()));
        }
        if (_activity is ActivityState.Waiting or ActivityState.Idle && !_pttActive)
        {
            _activity = ActivityState.Waiting;
            _waitingSinceTicks = NowTicks;
        }
        _awaitingToolFollowUp = true;
        if (_transport is { } t && id == _connectionId) _ = SendSafeAsync(t, id, (tr, ct) => tr.SendToolResponseAsync(responses, ct));
    }

    private void OnTurnComplete()
    {
        // The turn that only carried a function call can complete before the model speaks its follow-up.
        if (_awaitingToolFollowUp && !_suppressResponse && _modelTurn.Length == 0 && _deps.Playback.IsEmpty && !_generating)
        {
            Log.Info("Turn complete after tool call; waiting for the model's follow-up");
            return;
        }
        _awaitingToolFollowUp = false;
        _awaitingInterruption = false;
        _generating = false;
        _turnDone = true;
        if (_suppressResponse)
        {
            _suppressResponse = false;
            _modelTurn.Clear();
        }
        if (_settings.ShowCaptions && _modelTurn.Length > 0) CaptionReceived?.Invoke(new Caption("assistant", _modelTurn.ToString(), true));
        CloseTurnRecords();
        if (_activity == ActivityState.Waiting && !_pttActive) _activity = _deps.Playback.IsEmpty ? ActivityState.Idle : ActivityState.Speaking;
    }

    /// <summary>Moves the finished turn into short-term memory and runs the local fallback extractor if the model saved nothing.</summary>
    private void CloseTurnRecords(bool localOnly = false)
    {
        _awaitingToolFollowUp = false;
        var user = _userTurn.ToString().Trim();
        var model = _modelTurn.ToString().Trim();
        _userTurn.Clear();
        _modelTurn.Clear();
        if (user.Length > 0)
        {
            _deps.Memory.RecordTurn("user", user);
            if (_memoryCallsThisTurn == 0 && !localOnly && _settings.AutoSaveMemories)
            {
                var saved = _deps.Memory.ExtractFromUtterance(user);
                if (saved is not null) Log.Info($"Fallback extractor stored {saved}");
            }
            _previousUtterances.Add(user);
            if (_previousUtterances.Count > 4) _previousUtterances.RemoveAt(0);
        }
        if (model.Length > 0) _deps.Memory.RecordTurn(_settings.CompanionName, model);
        _memoryCallsThisTurn = 0;
    }

    // ======================= speaker =======================

    private void EnsureSpeaker()
    {
        _speakerIdleSinceTicks = 0;
        if (_speaker is { IsRunning: true }) return;
        try
        {
            _speaker ??= CreateSpeaker();
            _speaker.Start(_settings.OutputDeviceId);
        }
        catch (Exception ex)
        {
            Log.Error("Speaker start failed", ex);
            _speaker?.Dispose();
            _speaker = null;
            if (_settings.OutputDeviceId is not null)
            {
                _settings.OutputDeviceId = null;
                Say("The selected speaker is unavailable; using the default device.");
            }
            else Say("I can't open the speaker.");
        }
    }

    private ISpeaker CreateSpeaker()
    {
        var speaker = _deps.SpeakerFactory();
        speaker.Faulted += ex => Post(() =>
        {
            Log.Error("Speaker stopped unexpectedly", ex);
            _speaker?.Dispose();
            _speaker = null;
            _settings.OutputDeviceId = null;
            if (!_deps.Playback.IsEmpty) EnsureSpeaker();
        });
        return speaker;
    }

    // ======================= ticker: timeouts, idle disconnect, playback drain =======================

    private void EnsureTicker()
    {
        if (_tickerRunning) return;
        _tickerRunning = true;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!_shutdown.IsCancellationRequested)
                {
                    await Task.Delay(TickInterval, _deps.Time, _shutdown.Token).ConfigureAwait(false);
                    var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Post(() => tcs.TrySetResult(OnTick()));
                    if (!await tcs.Task.ConfigureAwait(false)) break;
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>Returns false when nothing needs periodic attention (the ticker then stops to keep idle CPU near zero).</summary>
    private bool OnTick()
    {
        long now = NowTicks;
        var playback = _deps.Playback;

        if (_activity == ActivityState.Speaking && playback.IsEmpty && (_turnDone || !_generating)) _activity = ActivityState.Idle;

        if (_activity == ActivityState.Waiting && _waitingSinceTicks > 0 &&
            Elapsed(_waitingSinceTicks, now) > TimeSpan.FromSeconds(Math.Max(5, _settings.ResponseTimeoutSeconds)))
        {
            _activity = ActivityState.Idle;
            _suppressResponse = true;
            _waitingSinceTicks = 0;
            Say("No answer from Gemini. Try again.");
        }

        if (_speaker is { IsRunning: true } && playback.IsEmpty && !_generating)
        {
            if (_speakerIdleSinceTicks == 0) _speakerIdleSinceTicks = now;
            else if (Elapsed(_speakerIdleSinceTicks, now) > SpeakerIdleStop) { _speaker.Stop(); _speakerIdleSinceTicks = 0; }
        }

        if (_connection == ConnectionState.Connected && IsQuiet)
        {
            if (_goAwayPending || _contextStale)
            {
                bool resume = _goAwayPending && !_contextStale && _resumptionHandle is not null;
                _ = CloseThenAsync(resume ? "go-away" : "context refresh", resume);
            }
            else if (Elapsed(_lastActivityTicks, now) > TimeSpan.FromSeconds(Math.Max(10, _settings.IdleDisconnectSeconds)))
            {
                _resumptionHandle = null; // next conversation starts fresh with rebuilt memory context
                _ = CloseConnectionAsync("idle timeout");
            }
        }

        bool needed = _connection is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting
                      || _activity != ActivityState.Idle || _speaker is { IsRunning: true } || _pttActive;
        if (!needed) _tickerRunning = false;
        return needed;
    }

    private async Task CloseThenAsync(string reason, bool resume)
    {
        var handle = _resumptionHandle;
        var closing = CloseConnectionAsync(reason); // state changes happen synchronously, on the actor
        if (resume && handle is not null)
        {
            _resumptionHandle = handle;
            StartConnect(resume: true);
        }
        await closing.ConfigureAwait(false);
    }

    private bool IsQuiet => !_pttActive && _activity == ActivityState.Idle && _deps.Playback.IsEmpty && !_generating && _pendingText is null && !_vad.InSpeech;

    // ======================= helpers =======================

    /// <summary>Drops unsent input. A capture that keeps running re-binds to the new generation; racing chunks are rejected.</summary>
    private void ClearInput()
    {
        _input.Clear();
        Interlocked.Exchange(ref _captureGeneration, _input.Generation);
    }

    private long NowTicks => _deps.Time.GetTimestamp();
    private TimeSpan Elapsed(long from, long to) => _deps.Time.GetElapsedTime(from, to);

    private void Touch() => _lastInteraction = _deps.Time.GetUtcNow();

    private void Say(string message)
    {
        Log.Info($"Notice: {message}");
        Notice?.Invoke(message);
    }

    private void PersistToggle(Action<AppSettings> apply)
    {
        apply(_settings);
        apply(_deps.Settings());
    }

    private PetStatus BuildStatus() => new(
        _captureOpen ? MicState.Capturing : MicState.Off,
        _micMuted, _speakerMuted, _connection, _activity, _lastError, _handsFree, _settings.SimulatedMode, _hidden, _lastInteraction);

    private void PublishIfChanged()
    {
        var next = BuildStatus();
        if (next == _status) return;
        Volatile.Write(ref _status, next);
        StatusChanged?.Invoke(next);
    }

    public async ValueTask DisposeAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async () =>
        {
            _pttActive = false;
            StopCapture(false);
            ClearInput();
            await CloseConnectionAsync("shutdown").ConfigureAwait(false);
            _mic?.Dispose();
            _mic = null;
            _speaker?.Dispose();
            _speaker = null;
            done.TrySetResult();
        });
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        _shutdown.Cancel();
        _commands.Writer.TryComplete();
        try { await _loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch (TimeoutException) { }
        _shutdown.Dispose();
    }
}
