using System.Buffers.Binary;
using System.Diagnostics;
using Buddy.Audio;
using Buddy.Core.Audio;
using Buddy.Core.Common;
using Buddy.Core.Conversation;
using Buddy.Core.Gemini;
using Buddy.Core.Memory;
using Buddy.Core.Settings;

namespace Buddy.LiveCheck;

/// <summary>
/// buddy-livecheck audio            real microphone/speaker self-test (no network)
/// buddy-livecheck live &lt;wavDir&gt;    end-to-end Gemini voice + memory scenario with synthesized speech
/// </summary>
internal static class Program
{
    private static int _failures;

    private static async Task<int> Main(string[] args)
    {
        var mode = args.FirstOrDefault() ?? "audio";
        var work = Path.Combine(Path.GetTempPath(), "buddy-livecheck", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(work);
        Log.Init(Path.Combine(work, "logs"));
        Console.WriteLine($"Work dir: {work}");
        try
        {
            if (mode == "audio") await AudioSelfTest();
            else if (mode == "live") await LiveScenario(args.ElementAtOrDefault(1) ?? "demo-audio", work, args.Contains("--speaker"), args.SkipWhile(a => a != "--model").Skip(1).FirstOrDefault());
            else if (mode == "handsfree") await HandsFreeScenario(args.ElementAtOrDefault(1) ?? "demo-audio", work);
            else if (mode == "vision-probe") await VisionProbe(args.ElementAtOrDefault(1) ?? "demo-audio");
            else if (mode == "vision") await VisionScenario(args.ElementAtOrDefault(1) ?? "demo-audio", work);
            else if (mode == "ask-image") await AskImage(args[1], args[2], args.ElementAtOrDefault(3));
            else { Console.WriteLine("usage: audio | live <wavDir> [--speaker] [--model id]"); return 2; }
        }
        catch (Exception ex)
        {
            Fail($"Unhandled: {ex.GetType().Name}: {Sanitizer.Clean(ex.Message)}");
        }
        Console.WriteLine(_failures == 0 ? "\nRESULT: PASS" : $"\nRESULT: FAIL ({_failures} check(s) failed)");
        Console.WriteLine($"Log: {Path.Combine(work, "logs", "buddy.log")}");
        return _failures == 0 ? 0 : 1;
    }

    // =========================== audio ===========================

    private static async Task AudioSelfTest()
    {
        Console.WriteLine("== Microphone capture (1.5 s, audio is analysed in memory and discarded) ==");
        int chunks = 0;
        float peakRms = 0;
        var pipeline = new CapturePipeline((c, rms) => { Interlocked.Increment(ref chunks); peakRms = Math.Max(peakRms, rms); });
        using var mic = new WasapiMicrophone();
        AudioFormatInfo? fmt = null;
        mic.DataAvailable += (data, f) => { fmt = f; pipeline.Process(data, f); };
        mic.Start(null, communicationsMode: false);
        await Task.Delay(1500);
        mic.Stop();
        int afterStop = chunks;
        await Task.Delay(300);
        Console.WriteLine($"device format: {fmt}; chunks(40 ms @16 kHz): {chunks}; peak RMS {peakRms:0.0000}");
        Check(chunks is >= 30 and <= 40, "capture delivers ~37 chunks per 1.5 s");
        Check(chunks == afterStop, "no audio is delivered after Stop() returns (mic mute guarantee)");

        Console.WriteLine("\n== Communications-mode capture (hands-free path) ==");
        int commsChunks = 0;
        var commsPipeline = new CapturePipeline((_, _) => Interlocked.Increment(ref commsChunks));
        mic.DataAvailable += (data, f) => commsPipeline.Process(data, f);
        mic.Start(null, communicationsMode: true);
        await Task.Delay(800);
        mic.Stop();
        Console.WriteLine($"comms chunks: {commsChunks}; Windows AEC control exposed: {mic.EchoCancellationControlAvailable}");
        Check(commsChunks > 10, "communications-mode capture works");

        Console.WriteLine("\n== Speaker playback (0.6 s soft tone), interruption and speaker mute ==");
        var buffer = new PlaybackBuffer(TimeSpan.FromSeconds(10));
        using var speaker = new WasapiSpeaker(buffer);
        buffer.Write(Tone(0.6, 440, 0.12));
        speaker.Start(null);
        var sw = Stopwatch.StartNew();
        while (!buffer.IsEmpty && sw.ElapsedMilliseconds < 3000) await Task.Delay(20);
        Console.WriteLine($"0.6 s of audio drained in {sw.ElapsedMilliseconds} ms");
        Check(buffer.IsEmpty && sw.ElapsedMilliseconds is > 450 and < 1500, "playback consumes audio in real time");

        buffer.Write(Tone(3.0, 523, 0.10));
        await Task.Delay(300);
        buffer.Clear();
        Check(buffer.IsEmpty, "interruption clears queued playback immediately");

        buffer.Muted = true;
        buffer.Write(Tone(0.5, 660, 0.12));
        sw.Restart();
        while (!buffer.IsEmpty && sw.ElapsedMilliseconds < 3000) await Task.Delay(20);
        Check(buffer.IsEmpty && buffer.Level == 0, "speaker mute keeps consuming but outputs silence");
        speaker.Stop();
        Check(!speaker.IsRunning, "speaker stops cleanly");
    }

    private static byte[] Tone(double seconds, double hz, double amp)
    {
        int n = (int)(seconds * 24000);
        var pcm = new byte[n * 2];
        for (int i = 0; i < n; i++)
        {
            double env = Math.Min(1, Math.Min(i, n - i) / 1200.0);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), (short)(Math.Sin(2 * Math.PI * hz * i / 24000) * amp * env * 32767));
        }
        return pcm;
    }

    // =========================== live ===========================

    private sealed class Session : IAsyncDisposable
    {
        public required MemoryStore Store;
        public required MemoryService Memory;
        public required ConversationController Controller;
        public required FileMicrophone Mic;
        public readonly List<Caption> Captions = new();
        public readonly List<string> Notices = new();
        public readonly List<PetStatus> Statuses = new();

        public async ValueTask DisposeAsync()
        {
            await Controller.DisposeAsync();
            Store.Dispose();
        }
    }

    private static async Task LiveScenario(string wavDir, string work, bool realSpeaker, string? model)
    {
        var key = new CredentialStore().Read();
        if (string.IsNullOrEmpty(key))
        {
            Fail("No Gemini API key in Windows Credential Manager. Save one in Buddy → Settings first.");
            return;
        }
        var settings = new AppSettings { IdleDisconnectSeconds = 120, ResponseTimeoutSeconds = 30 };
        if (model is not null) settings.Model = model;
        var db = Path.Combine(work, "memory.db");
        Console.WriteLine($"Model: {settings.Model}; database: {db}; speaker: {(realSpeaker ? "real" : "null (drained in real time)")}");

        var playback = new PlaybackBuffer(TimeSpan.FromSeconds(60));
        Session Open()
        {
            var store = new MemoryStore(db);
            var memory = new MemoryService(store, () => settings);
            var mic = new FileMicrophone();
            var controller = new ConversationController(new ConversationDependencies
            {
                Settings = () => settings,
                Memory = memory,
                TransportFactory = _ => new GeminiLiveTransport(() => key),
                HasCredentials = () => true,
                MicrophoneFactory = () => mic,
                SpeakerFactory = () => realSpeaker ? new WasapiSpeaker(playback) : new DrainSpeaker(playback),
                Playback = playback,
            });
            var s = new Session { Store = store, Memory = memory, Controller = controller, Mic = mic };
            controller.CaptionReceived += c => { lock (s.Captions) s.Captions.Add(c); };
            controller.Notice += n => { lock (s.Notices) s.Notices.Add(n); Console.WriteLine($"   [notice] {n}"); };
            controller.StatusChanged += st => { lock (s.Statuses) s.Statuses.Add(st); };
            return s;
        }

        var session = Open();
        try
        {
            Console.WriteLine("\n== 1. Voice: \"My name is Tousif.\" ==");
            await SpeakTurn(session, Path.Combine(wavDir, "01-my-name-is-tousif.wav"));
            var heardName = session.Store.GetProfileValue(ProfileKeys.Name);
            Check(heardName is not null, $"a name was stored from speech (recognized as \"{heardName}\")");
            if (heardName != "Tousif")
            {
                Console.WriteLine("\n== 1b. Speech recognition spelled it differently; typed correction: \"My name is spelled T-O-U-S-I-F.\" ==");
                await TypeTurn(session, "My name is spelled T-O-U-S-I-F.");
            }
            Check(session.Store.GetProfileValue(ProfileKeys.Name) == "Tousif", "name stored as Tousif");

            Console.WriteLine("\n== 2. Restart the application (new store, controller, connection) ==");
            await session.DisposeAsync();
            session = Open();
            Check(session.Store.GetProfileValue(ProfileKeys.Name) == "Tousif", "name present after restart (from SQLite)");

            Console.WriteLine("\n== 3. Voice: \"What is my name?\" ==");
            var r3 = await SpeakTurn(session, Path.Combine(wavDir, "02-what-is-my-name.wav"));
            Check(r3.Reply.Contains("Tousif", StringComparison.OrdinalIgnoreCase), "spoken answer uses the remembered name");

            Console.WriteLine("\n== 4. Voice: \"Actually, call me Mohammed.\" ==");
            await SpeakTurn(session, Path.Combine(wavDir, "03-call-me-mohammed.wav"));
            Check(session.Store.GetProfileValue(ProfileKeys.PreferredName)?.StartsWith("Moham", StringComparison.Ordinal) == true,
                $"preferred name updated (recognized as \"{session.Store.GetProfileValue(ProfileKeys.PreferredName)}\")");
            Check(session.Store.GetProfileValue(ProfileKeys.Name) == "Tousif", "legal name still Tousif");

            Console.WriteLine("\n== 5. Typed: \"My friend's name is Rahul.\" ==");
            await TypeTurn(session, "My friend's name is Rahul.");
            Check(session.Store.GetProfileValue(ProfileKeys.Name) == "Tousif", "friend's name did not overwrite mine");

            Console.WriteLine("\n== 6. Voice: \"Forget my name.\" ==");
            await SpeakTurn(session, Path.Combine(wavDir, "04-forget-my-name.wav"));
            Check(session.Store.GetProfileValue(ProfileKeys.Name) is null && session.Store.GetProfileValue(ProfileKeys.PreferredName) is null, "name and preferred name deleted");

            Console.WriteLine("\n== 7. Restart, then voice: \"What is my name?\" ==");
            await session.DisposeAsync();
            session = Open();
            var r7 = await SpeakTurn(session, Path.Combine(wavDir, "02-what-is-my-name.wav"));
            Check(!r7.Reply.Contains("Tousif", StringComparison.OrdinalIgnoreCase) && !r7.Reply.Contains("Mohammed", StringComparison.OrdinalIgnoreCase),
                "deleted name does not come back after restart");

            Console.WriteLine("\n== Usage reported by Gemini ==");
            foreach (var (kind, u) in session.Store.UsageSince(DateTimeOffset.UtcNow.AddHours(-1)))
                Console.WriteLine($"   {kind}: {u.Events} events, {u.Tokens} tokens");
        }
        finally
        {
            await session.DisposeAsync();
        }
    }

    /// <summary>Hands-free: no push-to-talk. Local VAD opens the connection on speech; Gemini's automatic VAD ends the turn.</summary>
    private static async Task HandsFreeScenario(string wavDir, string work)
    {
        var key = new CredentialStore().Read();
        if (string.IsNullOrEmpty(key)) { Fail("No API key saved."); return; }
        var settings = new AppSettings { Mode = ConversationMode.HandsFree, IdleDisconnectSeconds = 20 };
        var store = new MemoryStore(Path.Combine(work, "memory-hf.db"));
        var memory = new MemoryService(store, () => settings);
        memory.SaveFromUi(Subjects.User, ProfileKeys.Name, "Tousif");
        var playback = new PlaybackBuffer(TimeSpan.FromSeconds(60));
        var mic = new FileMicrophone();
        mic.Next(Path.Combine(wavDir, "02-what-is-my-name.wav"), startDelayMs: 1500);
        var connects = 0;
        await using var controller = new ConversationController(new ConversationDependencies
        {
            Settings = () => settings,
            Memory = memory,
            TransportFactory = _ => { Interlocked.Increment(ref connects); return new GeminiLiveTransport(() => key); },
            HasCredentials = () => true,
            MicrophoneFactory = () => mic,
            SpeakerFactory = () => new DrainSpeaker(playback),
            Playback = playback,
        });
        var captions = new List<Caption>();
        controller.CaptionReceived += c => { lock (captions) captions.Add(c); };
        Console.WriteLine("\n== Hands-free: 1.5 s of silence, then \"What is my name?\" with no button press ==");
        await Task.Delay(1000);
        Check(connects == 0 && controller.Status.Mic == MicState.Capturing, "listening locally while silent; no Gemini connection yet");
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(100);
            bool done;
            lock (captions) done = captions.Any(c => c.Role == "assistant" && c.Final);
            if (done) break;
        }
        string reply;
        lock (captions) reply = captions.LastOrDefault(c => c.Role == "assistant")?.Text ?? "";
        string heard;
        lock (captions) heard = captions.LastOrDefault(c => c.Role == "user")?.Text ?? "";
        Console.WriteLine($"   heard: \"{heard}\"\n   reply: \"{reply}\"");
        Check(connects == 1, "speech opened exactly one connection");
        Check(reply.Contains("Tousif", StringComparison.OrdinalIgnoreCase), "hands-free answer uses memory");
        controller.SetMicMuted(true);
        await controller.FlushAsync();
        Check(controller.Status.Mic == MicState.Off, "muting stops hands-free capture");
        store.Dispose();
    }

    /// <summary>
    /// Raw-protocol probe: how a screen frame must be sent so Gemini Live actually uses it with a typed question, a
    /// push-to-talk question, and a model-initiated "look at the screen" tool call.
    /// </summary>
    private static async Task VisionProbe(string dir)
    {
        var key = new CredentialStore().Read();
        if (string.IsNullOrEmpty(key)) { Fail("No API key saved."); return; }
        var image = await File.ReadAllBytesAsync(Path.Combine(dir, "screen-pineapple.jpg"));
        Console.WriteLine($"Test image: {image.Length / 1024} KB JPEG containing \"The secret word is PINEAPPLE\"");
        const string lookTool = """
            [{"functionDeclarations":[{"name":"look_at_screen","description":"Capture the user's screen so you can see it. Call this whenever the user asks about something on their screen.","parameters":{"type":"OBJECT","properties":{}}}]}]
            """;

        var b64 = Convert.ToBase64String(image);
        async Task<string> Run(string label, bool allInput, string tools, Func<GeminiLiveTransport, Task> send, bool answerTool = false, Func<GeminiLiveTransport, ToolCallEvent, Task>? onTool = null)
        {
            await using var t = new GeminiLiveTransport(() => key);
            await t.ConnectAsync(new LiveSessionConfig("gemini-3.8-live", "You are a helpful assistant. Answer in one short sentence.", "Kore", true, tools, null, allInput), CancellationToken.None);
            var sw = Stopwatch.StartNew();
            await send(t);
            var reply = new System.Text.StringBuilder();
            bool toolCalled = false;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await foreach (var ev in t.Events.ReadAllAsync(cts.Token))
                {
                    if (ev is OutputTranscriptEvent o) reply.Append(o.Text);
                    if (ev is ToolCallEvent tc && onTool is not null) { toolCalled = true; await onTool(t, tc); }
                    else if (ev is ToolCallEvent tc2 && answerTool)
                    {
                        toolCalled = true;
                        await t.SendVideoFrameAsync(image, "image/jpeg", CancellationToken.None);
                        await t.SendToolResponseAsync(tc2.Calls.Select(c => new FunctionResponse(c.Id, c.Name, new { status = "captured", note = "The screenshot was just sent to you as an image. Describe what you see." })).ToList(), CancellationToken.None);
                    }
                    if (ev is TurnCompleteEvent && reply.Length > 0) break;
                    if (ev is ClosedEvent c) { reply.Append($"[closed: {c.Error?.Message}]"); break; }
                }
            }
            catch (OperationCanceledException) { reply.Append("[timeout]"); }
            Console.WriteLine($"   {label}: \"{reply.ToString().Trim()}\" ({sw.ElapsedMilliseconds} ms{(toolCalled ? ", tool called" : "")})");
            return reply.ToString();
        }

        Console.WriteLine("\n== A. Frame, then typed question ==");
        var a1 = await Run("all-input coverage ", true, "", async t =>
        {
            await t.SendVideoFrameAsync(image, "image/jpeg", CancellationToken.None);
            await t.SendTextAsync("What is the secret word written in the image I just shared? Reply with the word.", CancellationToken.None);
        });
        Check(a1.Contains("PINEAPPLE", StringComparison.OrdinalIgnoreCase), "typed question sees the frame");

        Console.WriteLine("\n== B. Push-to-talk: activityStart, frame, spoken question, activityEnd ==");
        var (fmt, pcm) = ReadPcm16(Path.Combine(dir, "05-what-is-on-my-screen.wav"));
        var b = await Run("push-to-talk       ", true, "", async t =>
        {
            await t.SendActivityStartAsync(CancellationToken.None);
            await t.SendVideoFrameAsync(image, "image/jpeg", CancellationToken.None);
            for (int off = 0; off < pcm.Length; off += 1280)
                await t.SendAudioAsync(pcm.AsMemory(off, Math.Min(1280, pcm.Length - off)), CancellationToken.None);
            await t.SendAudioAsync(new byte[16000], CancellationToken.None);
            await t.SendActivityEndAsync(CancellationToken.None);
        });
        Check(b.Contains("PINEAPPLE", StringComparison.OrdinalIgnoreCase), "spoken push-to-talk question sees the frame");

        Console.WriteLine("\n== C. Model asks to look (tool call), frame sent before the tool response ==");
        var c = await Run("tool look_at_screen", true, lookTool, t => t.SendTextAsync("Look at my screen and tell me the secret word.", CancellationToken.None).AsTask(), answerTool: true);
        Check(c.Contains("PINEAPPLE", StringComparison.OrdinalIgnoreCase), "frame sent during a tool call is used");

        Console.WriteLine("\n== Alternatives ==");
        var a2 = await Run("typed inside activity", true, "", async t =>
        {
            await t.SendActivityStartAsync(CancellationToken.None);
            await t.SendVideoFrameAsync(image, "image/jpeg", CancellationToken.None);
            await t.SendTextAsync("What is the secret word written in the image I just shared? Reply with the word.", CancellationToken.None);
            await t.SendActivityEndAsync(CancellationToken.None);
        });
        Console.WriteLine($"   -> {(a2.Contains("PINEAPPLE", StringComparison.OrdinalIgnoreCase) ? "WORKS" : "no")}");

        var a3 = await Run("clientContent image+text", true, "", t => t.SendRawJsonAsync(System.Text.Encoding.UTF8.GetBytes(
            $$$"""{"clientContent":{"turns":[{"role":"user","parts":[{"inlineData":{"mimeType":"image/jpeg","data":"{{{b64}}}"}},{"text":"What is the secret word written in this image? Reply with the word."}]}],"turnComplete":true}}"""), CancellationToken.None).AsTask());
        Console.WriteLine($"   -> {(a3.Contains("PINEAPPLE", StringComparison.OrdinalIgnoreCase) ? "WORKS" : "no")}");

        var c2 = await Run("tool response with image part", true, lookTool, t => t.SendTextAsync("Look at my screen and tell me the secret word.", CancellationToken.None).AsTask(),
            onTool: (t, tc) => t.SendRawJsonAsync(System.Text.Encoding.UTF8.GetBytes(
                $$$"""{"toolResponse":{"functionResponses":[{"id":"{{{tc.Calls[0].Id}}}","name":"look_at_screen","response":{"status":"captured"},"parts":[{"inlineData":{"mimeType":"image/jpeg","data":"{{{b64}}}"}}]}]}}"""), CancellationToken.None).AsTask());
        Console.WriteLine($"   -> {(c2.Contains("PINEAPPLE", StringComparison.OrdinalIgnoreCase) ? "WORKS" : "no")}");

        var c3 = await Run("tool: activity-wrapped frame, then response", true, lookTool, t => t.SendTextAsync("Look at my screen and tell me the secret word.", CancellationToken.None).AsTask(),
            onTool: async (t, tc) =>
            {
                await t.SendToolResponseAsync([new FunctionResponse(tc.Calls[0].Id, tc.Calls[0].Name, new { status = "captured", note = "The screenshot follows as an image." })], CancellationToken.None);
                await t.SendActivityStartAsync(CancellationToken.None);
                await t.SendVideoFrameAsync(image, "image/jpeg", CancellationToken.None);
                await t.SendTextAsync("Here is my screen.", CancellationToken.None);
                await t.SendActivityEndAsync(CancellationToken.None);
            });
        Console.WriteLine($"   -> {(c3.Contains("PINEAPPLE", StringComparison.OrdinalIgnoreCase) ? "WORKS" : "no")}");
    }

    /// <summary>Screen + knowledge features end to end through the real controller and real Gemini.</summary>
    private static async Task VisionScenario(string dir, string work)
    {
        var key = new CredentialStore().Read();
        if (string.IsNullOrEmpty(key)) { Fail("No API key saved."); return; }
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(dir, "screen-pineapple.jpg"));
        var frame = new Buddy.Core.Vision.ScreenFrame(jpeg, 1280, 720, "Notes - Notepad", new byte[144], DateTimeOffset.UtcNow);
        var screen = new ScriptedScreen(frame);

        var notes = Path.Combine(work, "my-notes");
        Directory.CreateDirectory(notes);
        await File.WriteAllTextAsync(Path.Combine(notes, "home-network.md"), "# Home network\nMy wifi router is a Netgear model ZX-4471. Admin page is at 192.168.1.1.\n");
        await File.WriteAllTextAsync(Path.Combine(notes, "groceries.txt"), "Buy milk, eggs and coffee.");
        var knowledge = new Buddy.Core.Knowledge.KnowledgeIndex(Path.Combine(work, "knowledge.db"));
        knowledge.Index(notes, 10 * 1024 * 1024);

        var settings = new AppSettings { KnowledgeFolder = notes, ResponseTimeoutSeconds = 40 };
        var store = new MemoryStore(Path.Combine(work, "memory-vision.db"));
        var memory = new MemoryService(store, () => settings);
        var playback = new PlaybackBuffer(TimeSpan.FromSeconds(60));
        var mic = new FileMicrophone();
        var controller = new ConversationController(new ConversationDependencies
        {
            Settings = () => settings,
            Memory = memory,
            TransportFactory = _ => new GeminiLiveTransport(() => key),
            HasCredentials = () => true,
            MicrophoneFactory = () => mic,
            SpeakerFactory = () => new DrainSpeaker(playback),
            Playback = playback,
            Screen = screen,
            Knowledge = knowledge,
        });
        var s = new Session { Store = store, Memory = memory, Controller = controller, Mic = mic };
        controller.CaptionReceived += c => { lock (s.Captions) s.Captions.Add(c); };
        controller.StatusChanged += st => { lock (s.Statuses) s.Statuses.Add(st); };
        try
        {
            Console.WriteLine("\n== 1. 📷 attached, then spoken \"What word is written on my screen?\" ==");
            controller.AttachScreenFrame(frame);
            var r1 = await SpeakTurn(s, Path.Combine(dir, "05-what-is-on-my-screen.wav"));
            Check(r1.Reply.Contains("pineapple", StringComparison.OrdinalIgnoreCase), "spoken question answered from the attached screenshot");

            Console.WriteLine("\n== 2. 📷 attached, then typed \"What order number do you see?\" ==");
            controller.AttachScreenFrame(frame);
            var r2 = await TypeTurn(s, "What order number do you see on my screen?");
            Check(r2.Reply.Contains("4471"), "typed question answered from the attached screenshot");

            Console.WriteLine("\n== 3. Typed \"Look at my screen — what's the secret word?\" (Gemini asks to look; user picks a window) ==");
            screen.Next = Buddy.Core.Vision.CaptureResult.Ok(frame);
            var r3 = await TypeTurn(s, "Can you look at my screen and tell me what the secret word is?");
            Check(screen.Picks == 1, "Gemini called look_at_screen and the picker was shown");
            Check(r3.Reply.Contains("pineapple", StringComparison.OrdinalIgnoreCase), "answer uses the image returned in the tool result");

            Console.WriteLine("\n== 4. Same request, but the user cancels the picker ==");
            screen.Next = Buddy.Core.Vision.CaptureResult.Cancelled();
            var r4 = await TypeTurn(s, "Look at my screen again and read me the heading at the top.");
            Check(!r4.Reply.Contains("Shopping", StringComparison.OrdinalIgnoreCase) && !r4.Reply.Contains("Notepad", StringComparison.OrdinalIgnoreCase),
                "after a cancel, Buddy does not invent screen content");

            Console.WriteLine("\n== 5. Knowledge folder: \"What is my wifi router model, according to my notes?\" ==");
            var r5 = await TypeTurn(s, "What is my wifi router model, according to my notes?");
            Check(r5.Reply.Contains("4471"), "answer comes from the knowledge folder");

            Console.WriteLine("\n== Usage reported by Gemini ==");
            foreach (var line in File.ReadAllLines(Path.Combine(work, "logs", "buddy.log")).Where(l => l.Contains("Usage report") || l.Contains("look_at_screen") || l.Contains("search_knowledge")))
                Console.WriteLine("   " + line[24..]);
        }
        finally
        {
            await controller.DisposeAsync();
            store.Dispose();
            knowledge.Dispose();
        }
    }

    /// <summary>Sends one image file + question the way Buddy sends a typed question with a screenshot.</summary>
    private static async Task AskImage(string file, string question, string? expect)
    {
        var key = new CredentialStore().Read() ?? throw new InvalidOperationException("No API key saved.");
        await using var t = new GeminiLiveTransport(() => key);
        await t.ConnectAsync(new LiveSessionConfig("gemini-3.8-live", "Answer in one short sentence.", "Kore", true, "", null), CancellationToken.None);
        await t.SendTextWithImageAsync(question, await File.ReadAllBytesAsync(file), "image/jpeg", CancellationToken.None);
        var reply = new System.Text.StringBuilder();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await foreach (var ev in t.Events.ReadAllAsync(cts.Token))
        {
            if (ev is OutputTranscriptEvent o) reply.Append(o.Text);
            if (ev is TurnCompleteEvent or ClosedEvent) break;
        }
        Console.WriteLine($"   {Path.GetFileName(file)}: \"{reply.ToString().Trim()}\"");
        if (expect is not null) Check(reply.ToString().Contains(expect, StringComparison.OrdinalIgnoreCase), $"Gemini read \"{expect}\" from the real capture");
    }

    private sealed class ScriptedScreen(Buddy.Core.Vision.ScreenFrame frame) : Buddy.Core.Vision.IScreenSource
    {
        public Buddy.Core.Vision.CaptureResult Next { get; set; } = Buddy.Core.Vision.CaptureResult.Ok(frame);
        public int Picks;
        public Task<Buddy.Core.Vision.CaptureResult> PickAndCaptureAsync(string reason, CancellationToken ct)
        {
            Picks++;
            Console.WriteLine($"   [picker shown; reason: \"{reason}\"]");
            return Task.FromResult(Next);
        }
        public Buddy.Core.Vision.CaptureResult CaptureShared() => Buddy.Core.Vision.CaptureResult.Ok(frame);
        public bool IsLiveSharing => false;
        public string? LiveShareLabel => null;
        public void StopLiveShare() { }
    }

    private static (AudioFormatInfo, byte[]) ReadPcm16(string path)
    {
        var bytes = File.ReadAllBytes(path);
        int pos = 12;
        while (pos + 8 <= bytes.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            int size = BitConverter.ToInt32(bytes, pos + 4);
            if (id == "data") return (new AudioFormatInfo(16000, 1, 16, false), bytes.AsSpan(pos + 8, size).ToArray());
            pos += 8 + size + (size & 1);
        }
        throw new InvalidDataException(path);
    }

    private sealed record TurnResult(string Heard, string Reply, long FirstAudioMs);

    private static async Task<TurnResult> SpeakTurn(Session s, string wav)
    {
        if (!File.Exists(wav)) throw new FileNotFoundException("Missing demo audio; run scripts/make-demo-audio.ps1", wav);
        int captionStart, statusStart;
        lock (s.Captions) captionStart = s.Captions.Count;
        lock (s.Statuses) statusStart = s.Statuses.Count;
        s.Mic.Next(wav);
        s.Controller.PushToTalkDown();
        await s.Mic.WaitFinishedAsync(TimeSpan.FromSeconds(20));
        await Task.Delay(250);
        s.Controller.PushToTalkUp();
        var released = Stopwatch.StartNew();
        return await WaitForReply(s, captionStart, statusStart, released);
    }

    private static async Task<TurnResult> TypeTurn(Session s, string text)
    {
        int captionStart, statusStart;
        lock (s.Captions) captionStart = s.Captions.Count;
        lock (s.Statuses) statusStart = s.Statuses.Count;
        s.Controller.SendText(text);
        return await WaitForReply(s, captionStart, statusStart, Stopwatch.StartNew());
    }

    private static async Task<TurnResult> WaitForReply(Session s, int captionStart, int statusStart, Stopwatch since)
    {
        long firstAudio = -1;
        var deadline = Stopwatch.StartNew();
        bool sawActivity = false;
        while (deadline.Elapsed < TimeSpan.FromSeconds(45))
        {
            await Task.Delay(50);
            List<PetStatus> statuses;
            lock (s.Statuses) statuses = s.Statuses.Skip(statusStart).ToList();
            if (firstAudio < 0 && statuses.Any(x => x.Activity == ActivityState.Speaking)) firstAudio = since.ElapsedMilliseconds;
            sawActivity |= statuses.Any(x => x.Activity is ActivityState.Waiting or ActivityState.Speaking);
            bool finalReply;
            lock (s.Captions) finalReply = s.Captions.Skip(captionStart).Any(c => c.Role == "assistant" && c.Final);
            if (sawActivity && finalReply && s.Controller.Status.Activity == ActivityState.Idle) break;
        }
        List<Caption> captions;
        lock (s.Captions) captions = s.Captions.Skip(captionStart).ToList();
        var heard = captions.LastOrDefault(c => c.Role == "user")?.Text ?? "";
        var reply = captions.LastOrDefault(c => c.Role == "assistant")?.Text ?? "";
        Console.WriteLine($"   heard:  \"{heard}\"");
        Console.WriteLine($"   reply:  \"{reply}\"");
        Console.WriteLine($"   first audio {firstAudio} ms after release; profile now: {string.Join(", ", s.Store.GetProfile().Select(p => $"{p.Key}={p.Value.Value}"))}");
        Check(reply.Length > 0, "received a reply from Gemini");
        return new TurnResult(heard, reply, firstAudio);
    }

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"   [{(ok ? "PASS" : "FAIL")}] {what}");
        if (!ok) _failures++;
    }

    private static void Fail(string message)
    {
        Console.WriteLine($"   [FAIL] {message}");
        _failures++;
    }
}

/// <summary>Plays a 16-bit PCM WAV file as if it were a microphone, in real time, then silence until stopped.</summary>
internal sealed class FileMicrophone : IMicrophone
{
    private string? _next;
    private CancellationTokenSource? _cts;
    private TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _gate = new();
    private bool _running;

    public bool IsCapturing => _running;
    public event RawAudioHandler? DataAvailable;
    public event Action<Exception?>? Faulted;

    private int _startDelayMs;

    public void Next(string wav, int startDelayMs = 0)
    {
        _next = wav;
        _startDelayMs = startDelayMs;
        _finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public Task WaitFinishedAsync(TimeSpan timeout) => _finished.Task.WaitAsync(timeout);

    public void Start(string? deviceId, bool communicationsMode)
    {
        Stop();
        var (format, speech) = ReadWav(_next ?? throw new InvalidOperationException("no file queued"));
        var pcm = new byte[format.SampleRate * format.BlockAlign * _startDelayMs / 1000 / format.BlockAlign * format.BlockAlign + speech.Length];
        speech.CopyTo(pcm, pcm.Length - speech.Length);
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _running = true;
        var finished = _finished;
        _ = Task.Run(async () =>
        {
            int block = format.SampleRate / 50 * format.BlockAlign; // 20 ms
            var silence = new byte[block];
            var clock = Stopwatch.StartNew();
            long sent = 0;
            try
            {
                for (int off = 0; ; off += block)
                {
                    var data = off < pcm.Length ? pcm.AsSpan(off, Math.Min(block, pcm.Length - off)).ToArray() : silence;
                    if (off >= pcm.Length) finished.TrySetResult();
                    lock (_gate) { if (ct.IsCancellationRequested) return; DataAvailable?.Invoke(data, format); }
                    sent += 20;
                    var wait = sent - clock.ElapsedMilliseconds;
                    if (wait > 0) await Task.Delay((int)wait, ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                finished.TrySetException(ex);
                Faulted?.Invoke(ex);
            }
        });
    }

    public void Stop()
    {
        lock (_gate) { _cts?.Cancel(); _running = false; }
    }

    public void Dispose() => Stop();

    private static (AudioFormatInfo, byte[]) ReadWav(string path)
    {
        var bytes = File.ReadAllBytes(path);
        int pos = 12, rate = 16000, channels = 1, bits = 16;
        while (pos + 8 <= bytes.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            int size = BitConverter.ToInt32(bytes, pos + 4);
            if (id == "fmt ")
            {
                channels = BitConverter.ToInt16(bytes, pos + 10);
                rate = BitConverter.ToInt32(bytes, pos + 12);
                bits = BitConverter.ToInt16(bytes, pos + 22);
            }
            else if (id == "data")
                return (new AudioFormatInfo(rate, channels, bits, false), bytes.AsSpan(pos + 8, Math.Min(size, bytes.Length - pos - 8)).ToArray());
            pos += 8 + size + (size & 1);
        }
        throw new InvalidDataException("no data chunk in " + path);
    }
}

/// <summary>Consumes playback in real time without making sound (for unattended runs).</summary>
internal sealed class DrainSpeaker(PlaybackBuffer buffer) : ISpeaker
{
    private CancellationTokenSource? _cts;
    public bool IsRunning { get; private set; }
    public event Action<Exception?>? Faulted;

    public void Start(string? deviceId)
    {
        if (IsRunning) return;
        IsRunning = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            var chunk = new byte[PlaybackBuffer.BytesFor(TimeSpan.FromMilliseconds(20))];
            try { while (true) { buffer.Read(chunk); await Task.Delay(20, ct); } }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Faulted?.Invoke(ex); }
        });
    }

    public void Stop() { _cts?.Cancel(); IsRunning = false; }
    public void Dispose() => Stop();
}
