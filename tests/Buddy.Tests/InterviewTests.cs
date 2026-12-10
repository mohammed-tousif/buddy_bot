using Buddy.Core.Audio;
using Buddy.Core.Conversation;
using Buddy.Core.Gemini;
using Buddy.Core.Memory;
using Buddy.Core.Settings;

namespace Buddy.Tests;

public sealed class InterviewTests
{
    private static readonly MockInterview Options = new("Java developer", InterviewFormat.Technical, "Design a backend.");

    [Fact]
    public void Quiet_pause_has_to_reach_five_seconds_after_the_last_speech()
    {
        var vad = new EnergyVad(hangoverMs: MockInterview.SilenceMilliseconds, onsetChunks: 3);
        var audio = new byte[CapturePipeline.ChunkSamples * 2];
        var silenceChunks = MockInterview.SilenceMilliseconds / CapturePipeline.ChunkMilliseconds;

        vad.Feed(audio, .1f, 1);
        vad.Feed(audio, 0, 1);
        Assert.False(vad.InSpeech);
        for (int i = 0; i < 3; i++) vad.Feed(audio, .1f, 1);
        Assert.True(vad.InSpeech);
        for (int i = 0; i < silenceChunks - 1; i++) Assert.False(vad.Feed(audio, 0, 1).SpeechEnded);
        Assert.False(vad.Feed(audio, .1f, 1).SpeechEnded);
        for (int i = 0; i < silenceChunks - 1; i++) Assert.False(vad.Feed(audio, 0, 1).SpeechEnded);
        Assert.True(vad.Feed(audio, 0, 1).SpeechEnded);
    }

    [Fact]
    public async Task Voice_waits_for_speech_and_submits_only_after_the_silence_threshold()
    {
        await using var h = new ControllerHarness(interview: Options);
        h.Controller.PushToTalkDown();
        await h.Flush();
        h.Mic.Feed(chunks: 30, silent: true);
        await h.Flush();
        Assert.Empty(h.Transports);
        Assert.True(h.Mic.IsCapturing);

        await StartSpeaking(h);
        h.Mic.Feed(chunks: 100, silent: true);
        await h.Flush();
        Assert.True(h.Mic.IsCapturing);
        Assert.Equal(0, h.Current.ActivityEnds);

        h.Mic.Feed(chunks: 30, silent: true);
        await Wait.Until(() => h.Current.ActivityEnds == 1, h.Flush);
        Assert.False(h.Mic.IsCapturing);
        Assert.Equal(ActivityState.Waiting, h.Controller.Status.Activity);
    }

    [Fact]
    public async Task No_speech_for_thirty_seconds_closes_the_mic_without_a_request()
    {
        await using var h = new ControllerHarness(interview: Options);
        h.Controller.PushToTalkDown();
        await h.Flush();
        h.Time.Advance(TimeSpan.FromSeconds(30));
        await h.Controller.TickForTestAsync();
        await h.Flush();

        Assert.False(h.Mic.IsCapturing);
        Assert.Empty(h.Transports);
        Assert.Equal(ActivityState.Idle, h.Controller.Status.Activity);
    }

    [Fact]
    public async Task Dropped_voice_turn_does_not_send_a_partial_retry()
    {
        await using var h = new ControllerHarness(interview: Options);
        h.Controller.PushToTalkDown();
        await h.Flush();
        await StartSpeaking(h);

        h.Current.Emit(new ClosedEvent(new LiveError(LiveErrorKind.Network, "test disconnect")));
        await Wait.Until(() => h.Controller.Status.Connection == ConnectionState.Disconnected, h.Flush);
        Assert.False(h.Mic.IsCapturing);
        Assert.Equal(ActivityState.Idle, h.Controller.Status.Activity);
        Assert.Single(h.Transports);

        h.Controller.SendText("A new attempt.");
        await Wait.Until(() => h.Transports.Count == 2 && h.Current.Texts.Contains("A new attempt."), h.Flush);
        Assert.Equal(0, h.Current.ActivityStarts);
    }

    [Fact]
    public async Task Disconnecting_the_mic_before_speech_does_not_submit_a_turn()
    {
        await using var h = new ControllerHarness(interview: Options);
        await AskOpening(h);
        await FinishReply(h);

        var connection = h.Current;
        h.Controller.PushToTalkDown();
        await h.Flush();
        h.Mic.Fail();
        await h.Flush();

        Assert.Equal(ActivityState.Idle, h.Controller.Status.Activity);
        Assert.False(h.Mic.IsCapturing);
        Assert.Equal(0, connection.ActivityStarts);
        Assert.Equal(0, connection.ActivityEnds);
    }

    [Fact]
    public async Task A_stalled_partial_response_returns_to_idle()
    {
        await using var h = new ControllerHarness(interview: Options);
        await AskOpening(h);
        h.Current.Emit(new AudioEvent(new byte[640]));
        h.Current.Emit(new GenerationCompleteEvent());
        await Wait.Until(() => h.Controller.Status.Activity == ActivityState.Speaking, h.Flush);
        h.Playback.Clear();
        h.Time.Advance(TimeSpan.FromSeconds(21));
        await h.Controller.TickForTestAsync();
        await h.Flush();

        Assert.Equal(ActivityState.Idle, h.Controller.Status.Activity);
        Assert.Equal(ConnectionState.Disconnected, h.Controller.Status.Connection);
        Assert.Contains(h.Notices, notice => notice.Contains("Try again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reconnected_feedback_has_practice_context_and_no_companion_memory_tools()
    {
        await using var h = new ControllerHarness(interview: Options);
        await AskOpening(h);
        Assert.Empty(h.Current.Config!.ToolsJson);
        Assert.Contains("Java developer", h.Current.Config.SystemInstruction);
        await FinishReply(h);

        const string answer = "My name is Practice Candidate.";
        h.Controller.SendText(answer);
        await Wait.Until(() => h.Current.Texts.Contains(answer), h.Flush);
        await FinishReply(h);
        Assert.False(h.Memory.Store.GetProfile().ContainsKey(ProfileKeys.Name));

        h.Time.Advance(TimeSpan.FromSeconds(31));
        await h.Controller.TickForTestAsync();
        await Wait.Until(() => h.Controller.Status.Connection == ConnectionState.Disconnected, h.Flush);
        h.Controller.RequestInterviewDebrief();
        await Wait.Until(() => h.Transports.Count == 2 && h.Current.Texts.Contains(MockInterview.DebriefPrompt), h.Flush);
        Assert.Contains(answer, h.Current.Config!.SystemInstruction);
    }

    [Fact]
    public async Task Simulated_interview_allows_an_opening_answer_and_feedback_without_a_key()
    {
        using var memory = new MemoryFixture(new AppSettings { SimulatedMode = true });
        await using var controller = new ConversationController(new ConversationDependencies
        {
            Interview = Options,
            Settings = () => memory.Settings,
            Memory = memory.Service,
            HasCredentials = () => false,
            Playback = new PlaybackBuffer(TimeSpan.FromSeconds(2)),
            TransportFactory = _ => new SimulatedLiveTransport(interview: true),
            MicrophoneFactory = () => new FakeMicrophone(),
            SpeakerFactory = () => new FakeSpeaker(),
        });
        var replies = new System.Collections.Concurrent.ConcurrentQueue<string>();
        controller.CaptionReceived += caption =>
        {
            if (caption is { Role: "assistant", Final: true }) replies.Enqueue(caption.Text);
        };
        async Task ExpectReply(string text)
        {
            await Wait.Until(() => replies.Count == 1 && controller.Status.Activity == ActivityState.Idle, controller.FlushAsync);
            Assert.True(replies.TryDequeue(out var reply));
            Assert.Contains(text, reply);
        }

        controller.RequestInterviewQuestion();
        await ExpectReply("part you owned");
        controller.SendText("I built a Java service.");
        await ExpectReply("trade-off");
        controller.RequestInterviewDebrief();
        await ExpectReply("Practice complete");
    }

    private static async Task StartSpeaking(ControllerHarness h)
    {
        h.Mic.Feed(chunks: 10);
        await Wait.Until(() => h.Transports.Count > 0 && h.Current.ActivityStarts == 1, h.Flush);
    }

    private static Task AskOpening(ControllerHarness h)
    {
        h.Controller.RequestInterviewQuestion();
        return Wait.Until(() => h.Transports.Count > 0 && h.Current.Texts.Contains(MockInterview.OpenPrompt), h.Flush);
    }

    private static Task FinishReply(ControllerHarness h)
    {
        h.Current.Emit(new OutputTranscriptEvent("Tell me more about your project."));
        h.Current.Emit(new TurnCompleteEvent());
        return Wait.Until(() => h.Controller.Status.Activity == ActivityState.Idle, h.Flush);
    }
}
