using Buddy.Core.Audio;
using Buddy.Core.Conversation;
using Buddy.Core.Gemini;
using Buddy.Core.Memory;
using Buddy.Core.Settings;
using Microsoft.Extensions.Time.Testing;

namespace Buddy.Tests;

public sealed class ControllerHarness : IAsyncDisposable
{
    public readonly MemoryFixture Memory;
    public readonly FakeMicrophone Mic = new();
    public readonly FakeSpeaker Speaker = new();
    public readonly FakeTimeProvider Time = new(DateTimeOffset.UtcNow);
    public readonly PlaybackBuffer Playback = new(TimeSpan.FromSeconds(30));
    public readonly List<FakeTransport> Transports = new();
    public readonly List<Caption> Captions = new();
    public readonly List<string> Notices = new();
    public Func<FakeTransport> NextTransport = () => new FakeTransport();
    public bool HasKey = true;
    public ConversationController Controller { get; }

    public ControllerHarness(AppSettings? settings = null, MockInterview? interview = null,
        Func<IAudioLoopback>? loopbackFactory = null)
    {
        Memory = new MemoryFixture(settings ?? new AppSettings { IdleDisconnectSeconds = 30 });
        Controller = new ConversationController(new ConversationDependencies
        {
            Settings = () => Memory.Settings,
            Interview = interview,
            Memory = Memory.Service,
            TransportFactory = _ =>
            {
                var t = NextTransport();
                lock (Transports) Transports.Add(t);
                return t;
            },
            HasCredentials = () => HasKey,
            MicrophoneFactory = () => Mic,
            AudioLoopbackFactory = loopbackFactory,
            SpeakerFactory = () => Speaker,
            Playback = Playback,
            Time = Time,
        });
        Controller.CaptionReceived += c => { lock (Captions) Captions.Add(c); };
        Controller.Notice += n => { lock (Notices) Notices.Add(n); };
    }

    public FakeTransport Current { get { lock (Transports) return Transports[^1]; } }

    public Task Flush() => Controller.FlushAsync();

    public async Task ConnectViaPushToTalk()
    {
        Controller.PushToTalkDown();
        await Wait.Until(() => Transports.Count > 0 && Current.Connected && Controller.Status.Connection == ConnectionState.Connected, Flush);
    }

    public async ValueTask DisposeAsync()
    {
        await Controller.DisposeAsync();
        Memory.Dispose();
    }
}

public class ControllerTests
{
    [Fact]
    public async Task Microphone_mute_stops_capture_and_transmission()
    {
        await using var h = new ControllerHarness();
        await h.ConnectViaPushToTalk();
        Assert.True(h.Mic.IsCapturing);
        h.Mic.Feed(chunks: 10);
        await Wait.Until(() => h.Current.AudioChunks >= 9, h.Flush);

        h.Controller.SetMicMuted(true);
        await h.Flush();
        Assert.False(h.Mic.IsCapturing);
        Assert.True(h.Controller.Status.MicMuted);
        int sent = h.Current.AudioChunks;

        h.Mic.Feed(chunks: 10, evenIfStopped: true); // a late device callback after mute
        await Task.Delay(150);
        await h.Flush();
        Assert.Equal(sent, h.Current.AudioChunks);

        h.Controller.PushToTalkDown(); // talking while muted does not open the microphone
        await h.Flush();
        Assert.False(h.Mic.IsCapturing);
        Assert.Contains(h.Notices, n => n.Contains("muted"));
    }

    [Fact]
    public async Task Loopback_keeps_system_audio_local_and_releases_it_on_session_lock()
    {
        var settings = new AppSettings { OutputDeviceId = "test-speaker" };
        var loopback = new FakeLoopback();
        await using var h = new ControllerHarness(settings, loopbackFactory: () => loopback);
        var chunks = new List<(AudioCaptureSource Source, ReadOnlyMemory<byte> Data)>();
        h.Controller.AudioChunkAvailable += (source, data) => chunks.Add((source, data));
        await h.ConnectViaPushToTalk();
        Assert.False(loopback.IsCapturing);
        settings.CaptureSystemAudio = true;
        h.Controller.ApplySettings();
        await h.Flush();
        Assert.True(loopback.IsCapturing);
        Assert.Equal("test-speaker", loopback.RenderDeviceId);

        loopback.Feed();
        Assert.Equal(0, h.Current.AudioChunks);
        h.Mic.Feed();
        await Wait.Until(() => h.Current.AudioChunks == 1, h.Flush);
        Assert.Collection(chunks,
            chunk => Assert.Equal((AudioCaptureSource.SystemOutput, 1280), (chunk.Source, chunk.Data.Length)),
            chunk => Assert.Equal((AudioCaptureSource.Microphone, 1280), (chunk.Source, chunk.Data.Length)));

        loopback.Fail();
        await h.Flush();
        Assert.False(loopback.IsCapturing);
        Assert.True(h.Mic.IsCapturing);
        loopback.Recover();
        Assert.True(loopback.IsCapturing);

        h.Controller.SetSessionLocked(true);
        await h.Flush();
        Assert.False(loopback.IsCapturing);
        Assert.False(h.Mic.IsCapturing);
    }

    [Fact]
    public async Task Applying_a_new_input_setting_restarts_active_hands_free_capture()
    {
        var settings = new AppSettings { Mode = ConversationMode.HandsFree, InputDeviceId = "old" };
        await using var h = new ControllerHarness(settings);
        await h.Flush();
        Assert.Equal("old", h.Mic.DeviceId);

        settings.InputDeviceId = "new";
        h.Controller.ApplySettings();
        await h.Flush();

        Assert.True(h.Mic.IsCapturing);
        Assert.Equal("new", h.Mic.DeviceId);
        Assert.Equal(2, h.Mic.StartCount);
    }

    [Fact]
    public async Task Repeated_shutdown_calls_share_one_cleanup_and_close_both_audio_sources()
    {
        var settings = new AppSettings { Mode = ConversationMode.HandsFree, CaptureSystemAudio = true };
        var loopback = new FakeLoopback();
        await using var h = new ControllerHarness(settings, loopbackFactory: () => loopback);
        await h.Flush();
        Assert.True(h.Mic.IsCapturing);
        Assert.True(loopback.IsCapturing);

        var shutdown = h.Controller.DisposeAsync().AsTask();
        Assert.Same(shutdown, h.Controller.DisposeAsync().AsTask());
        await shutdown;
        Assert.False(h.Mic.IsCapturing);
        Assert.False(loopback.IsCapturing);
    }

    private sealed class FakeLoopback : IAudioLoopback
    {
        public bool IsCapturing { get; private set; }
        public string? RenderDeviceId { get; private set; }
        public event RawAudioHandler? DataAvailable;
        public event Action<Exception?>? Faulted;
        public event Action? StreamChanged;
        public void Start(string? renderDeviceId)
        {
            RenderDeviceId = renderDeviceId;
            IsCapturing = true;
        }
        public void Stop() => IsCapturing = false;
        public void Dispose() => Stop();
        public void Feed()
        {
            if (IsCapturing) DataAvailable?.Invoke(new byte[1282], new AudioFormatInfo(16000, 1, 16, false));
        }
        public void Fail()
        {
            IsCapturing = false;
            Faulted?.Invoke(new IOException("render endpoint disconnected"));
        }
        public void Recover()
        {
            StreamChanged?.Invoke();
            IsCapturing = true;
        }
    }

    [Fact]
    public async Task Interrupting_a_response_clears_queued_playback()
    {
        await using var h = new ControllerHarness();
        await h.ConnectViaPushToTalk();
        h.Mic.Feed(chunks: 10);
        h.Controller.PushToTalkUp();
        h.Current.Emit(new AudioEvent(new byte[PlaybackBuffer.BytesFor(TimeSpan.FromSeconds(3))]));
        await Wait.Until(() => !h.Playback.IsEmpty && h.Controller.Status.Activity == ActivityState.Speaking, h.Flush);
        Assert.True(h.Speaker.IsRunning);

        // Barge-in with push-to-talk: old speech is dropped immediately, late chunks of the old answer are ignored.
        h.Controller.PushToTalkDown();
        await h.Flush();
        Assert.True(h.Playback.IsEmpty);
        h.Current.Emit(new AudioEvent(new byte[4800]));
        await Task.Delay(50);
        await h.Flush();
        Assert.True(h.Playback.IsEmpty);
        h.Current.Emit(new InterruptedEvent());
        h.Mic.Feed(chunks: 10);
        h.Controller.PushToTalkUp();

        // Server-side interruption and the stop button both clear playback.
        h.Current.Emit(new AudioEvent(new byte[48000]));
        await Wait.Until(() => !h.Playback.IsEmpty, h.Flush);
        h.Controller.StopResponse();
        await h.Flush();
        Assert.True(h.Playback.IsEmpty);
        Assert.Equal(ActivityState.Idle, h.Controller.Status.Activity);
    }

    [Fact]
    public async Task Network_failure_leaves_controller_responsive_and_memory_available()
    {
        await using var h = new ControllerHarness();
        h.Memory.SaveUser("name", "Tousif", "My name is Tousif");
        h.NextTransport = () => new FakeTransport { FailConnectWith = new LiveError(LiveErrorKind.Network, "no route to host") };

        h.Controller.PushToTalkDown();
        await Wait.Until(() => h.Controller.Status.Connection == ConnectionState.Error, h.Flush);
        Assert.False(h.Mic.IsCapturing);
        Assert.Equal(ActivityState.Idle, h.Controller.Status.Activity);

        var flushed = h.Flush();
        Assert.Same(flushed, await Task.WhenAny(flushed, Task.Delay(1000)));

        h.Controller.SendText("What is my name?");
        await Wait.Until(() => h.Captions.Any(c => c.Role == "assistant" && c.Text.Contains("Tousif")), h.Flush);
    }

    [Fact]
    public async Task Missing_key_answers_memory_questions_locally_without_connecting()
    {
        await using var h = new ControllerHarness();
        h.HasKey = false;
        h.Memory.SaveUser("name", "Tousif", "My name is Tousif");
        h.Controller.SendText("what's my name?");
        await Wait.Until(() => h.Captions.Any(c => c.Role == "assistant" && c.Text.Contains("Tousif")), h.Flush);
        Assert.Empty(h.Transports);
    }

    [Fact]
    public async Task Idle_mode_does_not_keep_an_ai_connection()
    {
        await using var h = new ControllerHarness();
        await h.ConnectViaPushToTalk();
        h.Mic.Feed(chunks: 10);
        h.Controller.PushToTalkUp();
        h.Current.Emit(new OutputTranscriptEvent("hello"));
        h.Current.Emit(new TurnCompleteEvent());
        await Wait.Until(() => h.Controller.Status.Activity == ActivityState.Idle, h.Flush);
        Assert.Equal(ConnectionState.Connected, h.Controller.Status.Connection);

        h.Time.Advance(TimeSpan.FromSeconds(31));
        await h.Controller.TickForTestAsync();
        await Wait.Until(() => h.Controller.Status.Connection == ConnectionState.Disconnected, h.Flush);
        Assert.True(h.Current.Closed);
        Assert.False(h.Mic.IsCapturing);
    }

    [Fact]
    public async Task Repeated_sessions_release_resources()
    {
        await using var h = new ControllerHarness();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        long before = GC.GetTotalMemory(forceFullCollection: true);
        for (int i = 0; i < 25; i++)
        {
            h.Controller.SendText($"hello number {i}");
            await Wait.Until(() => h.Transports.Count == i + 1 && h.Current.Texts.Count == 1, h.Flush);
            h.Current.Emit(new AudioEvent(new byte[9600]));
            h.Current.Emit(new OutputTranscriptEvent($"reply {i}"));
            h.Current.Emit(new TurnCompleteEvent());
            await Wait.Until(() => h.Captions.Any(c => c.Final && c.Text == $"reply {i}"), h.Flush);
            h.Playback.Clear(); // the fake speaker does not consume audio
            await Wait.Until(() => h.Controller.Status.Activity == ActivityState.Idle, async () => { await h.Controller.TickForTestAsync(); });
            h.Time.Advance(TimeSpan.FromSeconds(31));
            await h.Controller.TickForTestAsync();
            await Wait.Until(() => h.Controller.Status.Connection == ConnectionState.Disconnected, h.Flush);
        }
        await Wait.Until(() => h.Transports.All(t => t.Disposed), h.Flush);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        long after = GC.GetTotalMemory(forceFullCollection: true);
        Assert.True(after - before < 4_000_000, $"managed heap grew by {(after - before) / 1024} KB");
        Assert.True(h.Memory.Store.GetRecentTurns().Count <= MemoryStore.RecentTurnLimit);
    }

    [Fact]
    public async Task Hiding_stops_listening_and_closes_the_session_without_changing_mute()
    {
        await using var h = new ControllerHarness();
        await h.ConnectViaPushToTalk();
        h.Controller.SetHidden(true);
        await Wait.Until(() => h.Controller.Status.Connection == ConnectionState.Disconnected, h.Flush);
        Assert.False(h.Mic.IsCapturing);
        Assert.False(h.Controller.Status.MicMuted);
        h.Controller.PushToTalkDown();
        await h.Flush();
        Assert.False(h.Mic.IsCapturing);
    }

    [Fact]
    public async Task Tool_calls_are_validated_against_the_users_transcript()
    {
        await using var h = new ControllerHarness();
        await h.ConnectViaPushToTalk();
        h.Mic.Feed(chunks: 10);
        h.Controller.PushToTalkUp();
        h.Current.Emit(new InputTranscriptEvent("My friend's name is Rahul"));
        var args = System.Text.Json.JsonSerializer.SerializeToElement(new { subject = "user", key = "name", value = "Rahul", kind = "first_person_statement", user_quote = "My friend's name is Rahul" });
        h.Current.Emit(new ToolCallEvent([new FunctionCall("t1", MemoryTools.Save, args)]));
        await Wait.Until(() => h.Current.ToolResponses.Count == 1, h.Flush);
        Assert.Null(h.Memory.Store.GetProfileValue(ProfileKeys.Name));
        Assert.Equal("t1", h.Current.ToolResponses[0].Id);
    }

    [Fact]
    public async Task Turn_complete_after_a_tool_call_waits_for_the_spoken_follow_up()
    {
        await using var h = new ControllerHarness();
        h.Controller.SendText("My name is Tousif");
        await Wait.Until(() => h.Transports.Count == 1 && h.Current.Texts.Count == 1, h.Flush);
        var args = System.Text.Json.JsonSerializer.SerializeToElement(new { subject = "user", key = "name", value = "Tousif", kind = "first_person_statement", user_quote = "My name is Tousif" });
        h.Current.Emit(new ToolCallEvent([new FunctionCall("t1", MemoryTools.Save, args)]));
        h.Current.Emit(new TurnCompleteEvent()); // Gemini ends the function-call turn first
        await Wait.Until(() => h.Current.ToolResponses.Count == 1, h.Flush);
        await h.Flush();
        Assert.Equal(ActivityState.Waiting, h.Controller.Status.Activity);
        Assert.Equal(ConnectionState.Connected, h.Controller.Status.Connection); // an update made by the model does not force a reconnect

        h.Current.Emit(new OutputTranscriptEvent("Nice to meet you, Tousif!"));
        h.Current.Emit(new AudioEvent(new byte[4800]));
        h.Current.Emit(new TurnCompleteEvent());
        await Wait.Until(() => h.Captions.Any(c => c.Final && c.Text.Contains("Nice to meet you")), h.Flush);
        Assert.Equal(ConnectionState.Connected, h.Controller.Status.Connection);
        Assert.Equal("Tousif", h.Memory.Store.GetProfileValue(ProfileKeys.Name));
    }

    [Fact]
    public async Task Deleting_memory_refreshes_the_live_session_context()
    {
        await using var h = new ControllerHarness();
        h.Memory.SaveUser("college", "MIT", "I study at MIT");
        h.Controller.SendText("hi");
        await Wait.Until(() => h.Transports.Count == 1 && h.Current.Connected, h.Flush);
        Assert.Contains("MIT", h.Current.Config!.SystemInstruction);
        h.Current.Emit(new TurnCompleteEvent());
        await Wait.Until(() => h.Controller.Status.Activity == ActivityState.Idle, h.Flush);

        h.Memory.Service.ForgetTopic("college"); // e.g. from the Memory window
        await Wait.Until(() => h.Controller.Status.Connection == ConnectionState.Disconnected, h.Flush);

        h.Controller.SendText("what do you know about me?");
        await Wait.Until(() => h.Transports.Count == 2 && h.Current.Connected, h.Flush);
        Assert.DoesNotContain("MIT", h.Current.Config!.SystemInstruction);
        Assert.Null(h.Current.Config.ResumptionHandle);
    }

    [Fact]
    public async Task Simulated_transport_runs_the_memory_flow_and_labels_itself()
    {
        await using var h = new ControllerHarness(new AppSettings { SimulatedMode = true });
        var sim = new List<SimulatedLiveTransport>();
        await using var controller = new ConversationController(new ConversationDependencies
        {
            Settings = () => h.Memory.Settings,
            Memory = h.Memory.Service,
            TransportFactory = _ => { var s = new SimulatedLiveTransport(); sim.Add(s); return s; },
            HasCredentials = () => false,
            MicrophoneFactory = () => h.Mic,
            SpeakerFactory = () => h.Speaker,
            Playback = new PlaybackBuffer(TimeSpan.FromSeconds(30)),
        });
        var captions = new List<Caption>();
        controller.CaptionReceived += c => { lock (captions) captions.Add(c); };

        controller.SendText("My name is Tousif");
        await Wait.Until(() => h.Memory.Store.GetProfileValue(ProfileKeys.Name) == "Tousif", controller.FlushAsync);
        controller.SendText("What is my name?");
        await Wait.Until(() => { lock (captions) return captions.Any(c => c.Final && c.Text.Contains("(simulated) Your name is Tousif")); }, controller.FlushAsync);
    }
}
