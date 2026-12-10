using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Buddy.Core.Audio;
using Buddy.Core.Conversation;
using Buddy.Core.Gemini;
using Buddy.Core.Knowledge;
using Buddy.Core.Settings;
using Buddy.Core.Vision;

namespace Buddy.Tests;

public sealed class FakeScreenSource : IScreenSource
{
    public CaptureResult NextPick { get; set; } = CaptureResult.Ok(Frame(10));
    public Func<CaptureResult> Shared { get; set; } = () => CaptureResult.Ok(Frame(10));
    public int Picks;
    public int SharedCaptures;
    public bool IsLiveSharing { get; set; }
    public string? LiveShareLabel => IsLiveSharing ? "Notepad" : null;

    public static ScreenFrame Frame(byte shade, int size = 2048) =>
        new(Enumerable.Repeat((byte)7, size).ToArray(), 1280, 720, "Notepad", Enumerable.Repeat(shade, 144).ToArray(), DateTimeOffset.UtcNow);

    public Task<CaptureResult> PickAndCaptureAsync(string reason, CancellationToken ct) { Interlocked.Increment(ref Picks); return Task.FromResult(NextPick); }
    public CaptureResult CaptureShared() { Interlocked.Increment(ref SharedCaptures); return Shared(); }
    public void StopLiveShare() => IsLiveSharing = false;
}

public class VisionTests
{
    [Theory]
    [InlineData("1Password", "1Password", "password manager")]
    [InlineData("KeePassXC", "Database.kdbx - KeePassXC", "password manager")]
    [InlineData("msedge", "Bitwarden Web Vault - Microsoft Edge", "password manager")]
    [InlineData("chrome", "HDFC NetBanking - Google Chrome", "banking or payment page")]
    [InlineData("chrome", "Checkout - Amazon - Google Chrome", "banking or payment page")]
    [InlineData("firefox", "PayPal: Summary", "banking or payment page")]
    [InlineData("Code", "README.md - buddy_bot - Visual Studio Code", null)]
    [InlineData("notepad", "Shopping list - Notepad", null)]
    public void Capture_policy_blocks_password_managers_and_banking(string process, string title, string? expected)
    {
        Assert.Equal(expected, new CapturePolicy().Check(process, title));
    }

    [Fact]
    public void Capture_policy_toggles_are_respected()
    {
        var off = new CapturePolicy { BlockPasswordManagers = false, BlockBanking = false };
        Assert.Null(off.Check("1Password", "1Password"));
        Assert.Null(off.Check("chrome", "HDFC NetBanking"));
    }

    [Fact]
    public void Unchanged_frames_are_skipped()
    {
        var d = new FrameChangeDetector();
        var a = Enumerable.Repeat((byte)100, 144).ToArray();
        Assert.True(d.HasChanged(a));
        Assert.False(d.HasChanged(a.Select(b => (byte)(b + 2)).ToArray()));  // noise
        Assert.True(d.HasChanged(a.Select(b => (byte)(b + 40)).ToArray()));  // real change
    }

    [Fact]
    public void Input_queue_keeps_only_the_newest_unsent_frame()
    {
        var q = new InputQueue(10);
        q.Enqueue(InputItem.Start);
        q.Enqueue(InputItem.Frame([1]));
        q.Enqueue(InputItem.Chunk([9, 9]));
        q.Enqueue(InputItem.Frame([2]));
        var kinds = new List<string>();
        while (q.TryDequeue(out var i)) kinds.Add(i.Kind == InputKind.Video ? $"v{i.Audio![0]}" : i.Kind.ToString());
        Assert.Equal(["ActivityStart", "Audio", "v2"], kinds);
    }

    [Fact]
    public void Frame_messages_match_the_verified_live_api_shapes()
    {
        var video = JsonDocument.Parse(LiveMessageWriter.Video(new byte[] { 1, 2, 3 }, "image/jpeg")).RootElement.GetProperty("realtimeInput").GetProperty("video");
        Assert.Equal("image/jpeg", video.GetProperty("mimeType").GetString());

        var typed = JsonDocument.Parse(LiveMessageWriter.TextWithImage("what is this?", new byte[] { 1 }, "image/jpeg")).RootElement.GetProperty("clientContent");
        Assert.True(typed.GetProperty("turnComplete").GetBoolean());
        var parts = typed.GetProperty("turns")[0].GetProperty("parts");
        Assert.Equal("image/jpeg", parts[0].GetProperty("inlineData").GetProperty("mimeType").GetString());
        Assert.Equal("what is this?", parts[1].GetProperty("text").GetString());

        var tool = JsonDocument.Parse(LiveMessageWriter.ToolResponse([new FunctionResponse("t1", "look_at_screen", new { status = "captured" }, [5, 6], "image/jpeg")]))
            .RootElement.GetProperty("toolResponse").GetProperty("functionResponses")[0];
        Assert.Equal("BQY=", tool.GetProperty("parts")[0].GetProperty("inlineData").GetProperty("data").GetString());

        var setup = Encoding.UTF8.GetString(LiveMessageWriter.Setup(new LiveSessionConfig("m", "s", "Kore", true, "", null)));
        Assert.Contains("\"turnCoverage\":\"TURN_INCLUDES_ALL_INPUT\"", setup);
    }

    [Fact]
    public void Tool_catalog_adds_screen_and_knowledge_tools_only_when_enabled()
    {
        static List<string> Names(string json) => JsonDocument.Parse(json).RootElement[0].GetProperty("functionDeclarations")
            .EnumerateArray().Select(d => d.GetProperty("name").GetString()!).ToList();
        Assert.Equal(["save_memory", "forget_memory", "recall_memory"], Names(ToolCatalog.Build(false, false)));
        Assert.Contains("look_at_screen", Names(ToolCatalog.Build(true, false)));
        Assert.Contains("search_knowledge", Names(ToolCatalog.Build(false, true)));
    }
}

public class ScreenControllerTests
{
    private static async Task<(ControllerHarness H, FakeScreenSource S, ConversationController C)> Create(AppSettings? settings = null)
    {
        var h = new ControllerHarness(settings);
        var s = new FakeScreenSource();
        var c = new ConversationController(new ConversationDependencies
        {
            Settings = () => h.Memory.Settings,
            Memory = h.Memory.Service,
            TransportFactory = _ => { var t = h.NextTransport(); lock (h.Transports) h.Transports.Add(t); return t; },
            HasCredentials = () => true,
            MicrophoneFactory = () => h.Mic,
            SpeakerFactory = () => h.Speaker,
            Playback = h.Playback,
            Time = h.Time,
            Screen = s,
        });
        await c.FlushAsync();
        return (h, s, c);
    }

    [Fact]
    public async Task Attached_screenshot_goes_inside_the_push_to_talk_turn_once()
    {
        var (h, _, c) = await Create();
        await using var _h = h;
        await using var _c = c;
        c.AttachScreenFrame(FakeScreenSource.Frame(10));
        await c.FlushAsync();
        Assert.True(c.Status.ScreenAttached);

        c.PushToTalkDown();
        await Wait.Until(() => h.Transports.Count == 1 && h.Current.Connected && h.Current.VideoFrames == 1, c.FlushAsync);
        Assert.Equal(1, h.Current.ActivityStarts);
        Assert.False(c.Status.ScreenAttached); // one-shot
        h.Mic.Feed(10);
        c.PushToTalkUp();
        await c.FlushAsync();
        Assert.Equal(1, h.Current.VideoFrames);
    }

    [Fact]
    public async Task Typed_question_sends_text_and_screenshot_together()
    {
        var (h, _, c) = await Create();
        await using var _h = h;
        await using var _c = c;
        c.AttachScreenFrame(FakeScreenSource.Frame(10));
        c.SendText("what does this error mean?");
        await Wait.Until(() => h.Transports.Count == 1 && h.Current.TextsWithImage.Count == 1, c.FlushAsync);
        Assert.Empty(h.Current.Texts);
        Assert.Equal(0, h.Current.VideoFrames);
    }

    [Fact]
    public async Task A_screenshot_turn_is_followed_by_a_fresh_session_so_old_images_are_not_reused()
    {
        var (h, _, c) = await Create();
        await using var _h = h;
        await using var _c = c;
        c.AttachScreenFrame(FakeScreenSource.Frame(10));
        c.SendText("what is this?");
        await Wait.Until(() => h.Transports.Count == 1 && h.Current.TextsWithImage.Count == 1, c.FlushAsync);
        h.Current.Emit(new OutputTranscriptEvent("It's a shopping list."));
        h.Current.Emit(new TurnCompleteEvent());
        await Wait.Until(() => h.Current.Closed, async () => { await c.TickForTestAsync(); });

        c.SendText("and now?");
        await Wait.Until(() => h.Transports.Count == 2 && h.Current.Texts.Count == 1, c.FlushAsync);
        Assert.Null(h.Current.Config!.ResumptionHandle);
        Assert.Contains("shopping list", h.Current.Config.SystemInstruction); // conversation text carries over, the image does not
    }

    [Fact]
    public async Task Look_at_screen_tool_returns_the_image_inside_the_tool_result()
    {
        var (h, s, c) = await Create();
        await using var _h = h;
        await using var _c = c;
        c.SendText("hi");
        await Wait.Until(() => h.Transports.Count == 1 && h.Current.Texts.Count == 1, c.FlushAsync);
        Assert.Contains("look_at_screen", h.Current.Config!.ToolsJson);

        var args = JsonSerializer.SerializeToElement(new { reason = "to read the error" });
        h.Current.Emit(new ToolCallEvent([new FunctionCall("s1", "look_at_screen", args)]));
        await Wait.Until(() => h.Current.ToolResponses.Count == 1, c.FlushAsync);
        Assert.Equal(1, s.Picks);
        Assert.NotNull(h.Current.ToolResponses[0].Image);

        s.NextPick = CaptureResult.Cancelled();
        h.Current.Emit(new ToolCallEvent([new FunctionCall("s2", "look_at_screen", args)]));
        await Wait.Until(() => h.Current.ToolResponses.Count == 2, c.FlushAsync);
        Assert.Null(h.Current.ToolResponses[1].Image);
        Assert.Contains("cancelled", JsonSerializer.Serialize(h.Current.ToolResponses[1].Response));
    }

    [Fact]
    public async Task Live_sharing_sends_changed_frames_only_while_talking_and_stops_when_hidden()
    {
        var (h, s, c) = await Create();
        await using var _h = h;
        await using var _c = c;
        s.IsLiveSharing = true;
        byte shade = 10;
        s.Shared = () => CaptureResult.Ok(FakeScreenSource.Frame(shade));
        c.RefreshScreenState();

        c.PushToTalkDown();
        await Wait.Until(() => h.Transports.Count == 1 && h.Current.VideoFrames >= 1, c.FlushAsync);
        await Task.Delay(2300); // same picture for 2+ seconds → no extra frames
        Assert.Equal(1, h.Current.VideoFrames);
        shade = 120; // the screen changes
        await Wait.Until(() => h.Current.VideoFrames == 2, c.FlushAsync);
        h.Mic.Feed(10);
        c.PushToTalkUp();
        await c.FlushAsync();
        int captures = s.SharedCaptures;
        await Task.Delay(1500);
        Assert.InRange(s.SharedCaptures, captures, captures + 1); // capture loop ended with the turn

        c.SetHidden(true);
        await c.FlushAsync();
        Assert.False(s.IsLiveSharing);
    }
}

public class KnowledgeTests
{
    private static void Write(string dir, string rel, string text)
    {
        var path = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void WriteDocx(string path, string text)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
        w.Write($"""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:body></w:document>""");
    }

    [Fact]
    public void Indexes_only_allowed_files_redacts_secrets_and_searches_with_bounds()
    {
        using var dir = new TempDir();
        var docs = Path.Combine(dir.Path, "docs");
        Write(docs, "notes/trip.md", "# Trip\nWe fly to Lisbon on Friday. The hotel is near the river.");
        Write(docs, "todo.txt", "Remember to renew the passport photo. API key AIzaSyA1234567890abcdefghijklmnopqrstu should never leak.");
        Write(docs, ".env", "SECRET=topsecret Lisbon");
        Write(docs, "keys/server.pem", "-----BEGIN PRIVATE KEY----- Lisbon");
        Write(docs, "node_modules/lib/readme.md", "Lisbon dependency readme");
        Write(docs, "photo.png", "not text");
        WriteDocx(Path.Combine(docs, "plan.docx"), "Budget for Lisbon is 900 euros");

        using var index = new KnowledgeIndex(dir.File("knowledge.db"));
        var r = index.Index(docs, 10 * 1024 * 1024);
        Assert.Equal(3, r.Added);
        var hits = index.Search("Lisbon");
        Assert.Equal([Path.Combine("notes", "trip.md"), "plan.docx"], hits.Select(x => x.File).OrderBy(x => x).ToList());
        Assert.DoesNotContain(index.Search("API key").SelectMany(x => x.Excerpt.Split(' ')), w => w.StartsWith("AIza"));
        Assert.Empty(index.Search("weather forecast tomorrow"));
        Assert.All(index.Search("the", limit: 5), h => Assert.True(h.Excerpt.Length < 1000));
    }

    [Fact]
    public void Reindex_is_incremental_handles_deletes_and_respects_the_cap()
    {
        using var dir = new TempDir();
        var docs = Path.Combine(dir.Path, "docs");
        Write(docs, "a.txt", "alpha content");
        Write(docs, "b.txt", "bravo content");
        using var index = new KnowledgeIndex(dir.File("knowledge.db"));
        Assert.Equal(2, index.Index(docs, 1024 * 1024).Added);
        var again = index.Index(docs, 1024 * 1024);
        Assert.Equal((0, 2), (again.Added, again.Unchanged));

        File.Delete(Path.Combine(docs, "b.txt"));
        Assert.Equal(1, index.Index(docs, 1024 * 1024).Removed);
        Assert.Empty(index.Search("bravo"));

        Write(docs, "big.txt", new string('x', 5000) + " zulu");
        var capped = index.Index(docs, 2000);
        Assert.True(capped.CapReached);
        Assert.Empty(index.Search("zulu"));
        Assert.True(index.Stats().TextBytes <= 2000);
    }

    [Fact]
    public void Changing_or_clearing_the_folder_forgets_the_old_files()
    {
        using var dir = new TempDir();
        var one = Path.Combine(dir.Path, "one");
        var two = Path.Combine(dir.Path, "two");
        Write(one, "x.md", "kiwi");
        Write(two, "y.md", "mango");
        using var index = new KnowledgeIndex(dir.File("knowledge.db"));
        index.Index(one, 1 << 20);
        index.Index(two, 1 << 20);
        Assert.Empty(index.Search("kiwi"));
        Assert.Single(index.Search("mango"));
        index.Clear();
        Assert.False(index.HasContent);
    }
}
