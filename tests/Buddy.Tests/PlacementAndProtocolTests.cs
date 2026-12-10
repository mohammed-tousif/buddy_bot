using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Buddy.Core.Common;
using Buddy.Core.Conversation;
using Buddy.Core.Desktop;
using Buddy.Core.Gemini;
using Buddy.Core.Memory;

namespace Buddy.Tests;

public class PlacementTests
{
    private static readonly MonitorDesc Primary = new(@"\\.\DISPLAY1", new(0, 0, 1920, 1080), new(0, 0, 1920, 1032), true, 1.0);
    private static readonly MonitorDesc LeftHiDpi = new(@"\\.\DISPLAY2", new(-2560, -200, 2560, 1440), new(-2560, -200, 2560, 1392), false, 1.5);

    [Fact]
    public void Default_position_is_near_the_right_edge_inside_the_work_area()
    {
        var r = Placement.Resolve([Primary], null, 200, 260);
        Assert.Equal(1920 - 200 - 12, r.Left);
        Assert.InRange(r.Top, 0, 1032 - 260);
        Assert.True(r.Bottom <= 1032);
    }

    [Fact]
    public void Saved_position_on_negative_coordinate_high_dpi_monitor_round_trips()
    {
        var monitors = new[] { Primary, LeftHiDpi };
        var window = new PixelRect(-2000, 300, 300, 390); // 200x260 DIP at 150%
        var saved = Placement.Capture(monitors, window);
        Assert.Equal(LeftHiDpi.Id, saved.MonitorId);

        var restored = Placement.Resolve(monitors, saved, 200, 260);
        Assert.Equal(window, restored);
    }

    [Fact]
    public void Removed_monitor_restores_pet_to_a_visible_location()
    {
        var saved = Placement.Capture([Primary, LeftHiDpi], new PixelRect(-2000, 300, 300, 390));
        var restored = Placement.Resolve([Primary], saved, 200, 260);
        Assert.True(Placement.IsMostlyVisible([Primary], restored));
        Assert.Equal(1920 - 200 - 12, restored.Left);
    }

    [Fact]
    public void Size_dot_and_capture_settings_persist_and_are_bounded()
    {
        using var dir = new TempDir();
        var store = new Buddy.Core.Settings.SettingsStore(dir.File("settings.json"));
        var fresh = store.Load();
        Assert.True(fresh.ContentProtection);
        Assert.False(fresh.Collapsed);
        Assert.Equal(1.0, fresh.PetScale);
        store.Save(new Buddy.Core.Settings.AppSettings { PetScale = 1.5, Collapsed = true, ContentProtection = false });
        var loaded = store.Load();
        Assert.Equal((1.5, true, false), (loaded.PetScale, loaded.Collapsed, loaded.ContentProtection));
        Assert.Equal(0.5, Buddy.Core.Settings.AppSettings.ClampScale(0.1));
        Assert.Equal(2.0, Buddy.Core.Settings.AppSettings.ClampScale(9));
        Assert.Equal(1.0, Buddy.Core.Settings.AppSettings.ClampScale(double.NaN));
    }

    [Theory]
    [InlineData("""{"ExcludeFromCapture":false}""", false)]
    [InlineData("""{"contentProtection":true,"ExcludeFromCapture":false}""", true)]
    [InlineData("""{"ExcludeFromCapture":true,"contentProtection":false}""", false)]
    public void Presenter_privacy_migrates_legacy_settings_and_prefers_the_current_key(string json, bool expected)
    {
        using var dir = new TempDir();
        var path = dir.File("settings.json");
        File.WriteAllText(path, json);
        var store = new Buddy.Core.Settings.SettingsStore(path);
        var settings = store.Load();
        Assert.Equal(expected, settings.ContentProtection);
        store.Save(settings);
        var saved = File.ReadAllText(path);
        Assert.Contains("\"contentProtection\"", saved);
        Assert.DoesNotContain("ExcludeFromCapture", saved);
    }

    [Fact]
    public void Scaled_pet_sizes_resolve_inside_the_work_area()
    {
        var r = Placement.Resolve([Primary], null, 210 * 2.0, 300 * 2.0);
        Assert.Equal((420, 600), (r.Width, r.Height));
        Assert.True(r.Right <= Primary.WorkArea.Right && r.Bottom <= Primary.WorkArea.Bottom && r.Top >= 0);
    }

    [Fact]
    public void Off_screen_rectangles_are_detected_and_clamped()
    {
        var off = new PixelRect(5000, 5000, 200, 260);
        Assert.False(Placement.IsMostlyVisible([Primary], off));
        var clamped = Placement.Clamp(off, Primary.WorkArea);
        Assert.Equal(new PixelRect(1720, 772, 200, 260), clamped);
    }
}

public class ProtocolTests
{
    private static LiveSessionConfig Config(string? handle = null) =>
        new("gemini-3.8-live", "You are Buddy.", "Kore", ManualActivity: true, MemoryTools.DeclarationsJson, handle);

    [Fact]
    public void Setup_message_matches_live_api_shape_and_contains_no_credentials()
    {
        var json = Encoding.UTF8.GetString(LiveMessageWriter.Setup(Config("h1")));
        using var doc = JsonDocument.Parse(json);
        var setup = doc.RootElement.GetProperty("setup");
        Assert.Equal("models/gemini-3.8-live", setup.GetProperty("model").GetString());
        Assert.Equal("AUDIO", setup.GetProperty("generationConfig").GetProperty("responseModalities")[0].GetString());
        Assert.True(setup.GetProperty("realtimeInputConfig").GetProperty("automaticActivityDetection").GetProperty("disabled").GetBoolean());
        Assert.Equal("h1", setup.GetProperty("sessionResumption").GetProperty("handle").GetString());
        Assert.True(setup.TryGetProperty("contextWindowCompression", out _));
        Assert.Equal(3, setup.GetProperty("tools")[0].GetProperty("functionDeclarations").GetArrayLength());
        Assert.DoesNotContain("key=", json);
    }

    [Fact]
    public void Audio_message_is_base64_pcm_at_16k()
    {
        var json = Encoding.UTF8.GetString(LiveMessageWriter.Audio(new byte[] { 1, 2, 3, 4 }));
        Assert.Contains("\"mimeType\":\"audio/pcm;rate=16000\"", json);
        Assert.Contains("\"data\":\"AQIDBA==\"", json);
    }

    [Fact]
    public void Server_messages_parse_into_events()
    {
        var audio = Convert.ToBase64String(new byte[] { 9, 9 });
        var msg = $$$"""
            {"serverContent":{"modelTurn":{"parts":[{"inlineData":{"mimeType":"audio/pcm;rate=24000","data":"{{{audio}}}"}}]},
              "outputTranscription":{"text":"Hi"},"inputTranscription":{"text":"hello"},"generationComplete":true,"turnComplete":true},
             "usageMetadata":{"promptTokenCount":10,"responseTokenCount":5,"totalTokenCount":15}}
            """;
        var events = LiveMessageParser.Parse(Encoding.UTF8.GetBytes(msg));
        Assert.Contains(events, e => e is AudioEvent a && a.Pcm24k.SequenceEqual(new byte[] { 9, 9 }));
        Assert.Contains(events, e => e is OutputTranscriptEvent { Text: "Hi" });
        Assert.Contains(events, e => e is InputTranscriptEvent { Text: "hello" });
        Assert.Contains(events, e => e is TurnCompleteEvent);
        Assert.Contains(events, e => e is UsageEvent { Usage.TotalTokens: 15 });

        var tool = LiveMessageParser.Parse("""{"toolCall":{"functionCalls":[{"id":"c1","name":"save_memory","args":{"key":"name"}}]}}"""u8);
        var call = Assert.IsType<ToolCallEvent>(Assert.Single(tool)).Calls[0];
        Assert.Equal(("c1", "save_memory", "name"), (call.Id, call.Name, call.Args.GetProperty("key").GetString()));

        Assert.Equal(TimeSpan.FromSeconds(12.5), Assert.IsType<GoAwayEvent>(LiveMessageParser.Parse("""{"goAway":{"timeLeft":"12.5s"}}"""u8)[0]).TimeLeft);
        var resume = Assert.IsType<ResumptionUpdateEvent>(LiveMessageParser.Parse("""{"sessionResumptionUpdate":{"newHandle":"abc","resumable":true}}"""u8)[0]);
        Assert.Equal(("abc", true), (resume.Handle, resume.Resumable));
        Assert.Contains(LiveMessageParser.Parse("""{"serverContent":{"interrupted":true}}"""u8), e => e is InterruptedEvent);
    }

    [Theory]
    [InlineData("API key not valid. Please pass a valid API key.", LiveErrorKind.InvalidCredentials)]
    [InlineData("models/gemini-x is not found for API version v1beta", LiveErrorKind.ModelUnavailable)]
    [InlineData("You exceeded your current quota", LiveErrorKind.Quota)]
    [InlineData("RESOURCE_EXHAUSTED", LiveErrorKind.Quota)]
    public void Server_errors_map_to_actionable_kinds(string text, LiveErrorKind kind)
    {
        Assert.Equal(kind, LiveErrors.FromClose(WebSocketCloseStatus.PolicyViolation, text).Kind);
    }

    [Fact]
    public void Http_failures_and_permanence_are_classified()
    {
        Assert.Equal(LiveErrorKind.InvalidCredentials, LiveErrors.FromHttpStatus(403, "forbidden").Kind);
        Assert.Equal(LiveErrorKind.Quota, LiveErrors.FromHttpStatus(429, "slow down").Kind);
        Assert.True(new LiveError(LiveErrorKind.InvalidCredentials, "").IsPermanent);
        Assert.False(new LiveError(LiveErrorKind.Network, "").IsPermanent);
    }

    [Fact]
    public void Logs_never_contain_api_keys()
    {
        var line = Sanitizer.Clean("connect wss://host/ws?key=AIzaSyA1234567890abcdefghijklmnopqrstu&alt=1 failed; key AIzaSyB99999999999999999999999999999");
        Assert.DoesNotContain("AIzaSyA", line);
        Assert.DoesNotContain("AIzaSyB", line);
        Assert.Contains("key=***", line);
    }

    [Fact]
    public void Reconnect_backoff_grows_and_is_bounded()
    {
        var p = new ReconnectPolicy(maxAttempts: 4, baseSeconds: 0.5, maxSeconds: 3);
        var delays = Enumerable.Range(0, 4).Select(_ => p.NextDelay().TotalSeconds).ToArray();
        Assert.Equal([0.5, 1, 2, 3], delays);
        Assert.False(p.CanRetry);
        p.Reset();
        Assert.True(p.CanRetry);
    }

    [Fact]
    public void Pet_animation_keeps_states_distinct()
    {
        var now = DateTimeOffset.UtcNow;
        var s = PetStatus.Initial(micMuted: true, speakerMuted: true, handsFree: false, simulated: false) with { LastInteraction = now };
        Assert.Equal(PetAnimation.Muted, PetStateDeriver.Derive(s, now));
        Assert.Equal(PetAnimation.Speaking, PetStateDeriver.Derive(s with { Activity = ActivityState.Speaking }, now));
        Assert.Equal(PetAnimation.Offline, PetStateDeriver.Derive(s with { MicMuted = false, Connection = ConnectionState.Error }, now));
        Assert.Equal(PetAnimation.Waiting, PetStateDeriver.Derive(s with { Connection = ConnectionState.Reconnecting }, now));
        Assert.Equal(PetAnimation.Sleeping, PetStateDeriver.Derive(s with { MicMuted = false }, now + TimeSpan.FromMinutes(10)));
        var desc = PetStateDeriver.Describe(s with { Activity = ActivityState.Speaking, Connection = ConnectionState.Reconnecting });
        Assert.Contains("speaking", desc);
        Assert.Contains("mic muted", desc);
        Assert.Contains("speaker muted", desc);
        Assert.Contains("connecting", desc);
    }
}
