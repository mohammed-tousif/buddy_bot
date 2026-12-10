using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Buddy.App.Interop;
using Buddy.App.Windows;
using Buddy.Audio;
using Buddy.Core.Audio;
using Buddy.Core.Common;
using Buddy.Core.Conversation;
using Buddy.Core.Gemini;
using Buddy.Core.Knowledge;
using Buddy.Core.Memory;
using Buddy.Core.Settings;
using Buddy.Core.Vision;

namespace Buddy.App;

/// <summary>
/// Composition root and owner of every long-lived object. Secondary windows are created on demand and released on
/// close. The pet window appears first; services initialize right after so the pet is visible immediately.
/// </summary>
internal sealed class AppHost : IDisposable
{
    private enum Cmd { ToggleVisible = 1, MuteMic, MuteSpeaker, HandsFree, Chat, Memory, Settings, Stop, Quit, TalkHint, SizeSmall, SizeMedium, SizeLarge, CaptureExclusion, LookOnce, LiveShare, MockInterview, ClickThrough }

    private readonly string[] _args;
    private readonly Stopwatch _startup = Stopwatch.StartNew();
    private readonly DispatcherTimer _saveDebounce;
    private readonly DispatcherTimer _displayDebounce;
    private SettingsStore _settingsStore = null!;
    private PetWindow _pet = null!;
    private SystemMessageWindow? _messages;
    private TrayIcon? _tray;
    private HotkeyService? _hotkey;
    private HudHotkeys? _hudHotkeys;
    private ChatWindow? _chat;
    private InterviewWindow? _interview;
    private ConversationController? _practice;
    private Task? _practiceEnding;
    private bool _windowsLocked;
    private SettingsWindow? _settingsWindow;
    private MemoryWindow? _memoryWindow;
    private bool _hasKey;
    private bool _quitting;
    private bool _disposed;
    private readonly Dispatcher _dispatcher = Application.Current.Dispatcher;

    public AppHost(string[] args)
    {
        _args = args;
        _saveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _saveDebounce.Tick += (_, _) => { _saveDebounce.Stop(); SaveSettingsNow(); };
        _displayDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _displayDebounce.Tick += (_, _) => { _displayDebounce.Stop(); _pet.EnsureVisiblePlacement(); };
    }

    public AppPaths Paths { get; private set; } = null!;
    public AppSettings Settings { get; private set; } = null!;
    public CredentialStore Credentials { get; } = new();
    public MemoryStore? Store { get; private set; }
    public MemoryService? Memory { get; private set; }
    public ConversationController? Controller { get; private set; }
    public PlaybackBuffer Playback { get; } = new(TimeSpan.FromSeconds(60));
    public bool HasKey => _hasKey;
    public bool IsPetVisible => _pet.IsVisible;
    public IAudioDeviceCatalog? Devices { get; private set; }
    internal ScreenService? Screen { get; private set; }
    public KnowledgeIndex? Knowledge { get; private set; }
    private CancellationTokenSource? _indexing;

    public void Start()
    {
        Paths = AppPaths.Default();
        Log.Init(Paths.LogDirectory);
        Log.Info($"Buddy {typeof(AppHost).Assembly.GetName().Version} starting (pid {Environment.ProcessId})");
        _settingsStore = new SettingsStore(Paths.SettingsFile);
        Settings = _settingsStore.Load();
        if (!Settings.GpuRendering && !_args.Contains("--gpu-render"))
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        ThemeManager.Apply();
        _pet = new PetWindow(this);
        _pet.ContentRendered += (_, _) =>
        {
            var sinceProcessStart = DateTime.Now - Process.GetCurrentProcess().StartTime;
            Log.Info($"Startup: pet rendered {sinceProcessStart.TotalMilliseconds:0} ms after process start ({_startup.ElapsedMilliseconds} ms in app code)");
        };
        _pet.Show();
        _dispatcher.BeginInvoke(InitializeServices, DispatcherPriority.Background);
    }

    private void InitializeServices()
    {
        if (_quitting) return;
        try
        {
            _hasKey = !string.IsNullOrEmpty(SafeReadKey());
            Store = new MemoryStore(Paths.DatabaseFile);
            Memory = new MemoryService(Store, () => Settings);
            Screen = new ScreenService(() => Settings, _dispatcher);
            Knowledge = new KnowledgeIndex(Path.Combine(Paths.Root, "knowledge.db"));
            Controller = new ConversationController(new ConversationDependencies
            {
                Screen = Screen,
                Knowledge = Knowledge,
                Settings = () => Settings,
                Memory = Memory,
                TransportFactory = s => s.SimulatedMode ? new SimulatedLiveTransport() : new GeminiLiveTransport(SafeReadKey),
                HasCredentials = () => _hasKey,
                MicrophoneFactory = () => new WasapiMicrophone(),
                AudioLoopbackFactory = () => new AudioLoopback(),
                SpeakerFactory = () => new WasapiSpeaker(Playback),
                Playback = Playback,
            });
            Controller.StatusChanged += s => PostToUi(() => OnStatus(s));
            Controller.CaptionReceived += c => PostToUi(() => OnCaption(c));
            Controller.Notice += n => PostToUi(() => _pet.ShowNotice(n));
            Screen.Changed += () => Controller?.RefreshScreenState();
            Screen.AutoStopped += () =>
            {
                if (!_quitting) _pet.ShowNotice("I stopped watching your screen (time limit reached).");
            };
            if (!string.IsNullOrEmpty(Settings.KnowledgeFolder)) _ = ReindexKnowledgeAsync(null);
            _pet.UpdateStatus(Controller.Status);

            _messages = new SystemMessageWindow();
            _tray = new TrayIcon(_messages, Path.Combine(AppContext.BaseDirectory, "Assets", "buddy.ico"));
            _tray.LeftClick += ToggleVisible;
            _tray.MenuRequested += () => ShowMenu(_messages.Handle);
            _messages.DisplayChanged += () => { _displayDebounce.Stop(); _displayDebounce.Start(); };
            _messages.ThemeChanged += ThemeManager.Apply;
            _messages.SessionLockChanged += locked =>
            {
                _windowsLocked = locked;
                Controller?.SetSessionLocked(locked || _practice is not null);
                _practice?.SetSessionLocked(locked);
                _interview?.SetWindowsLocked(locked);
                _pet.SetRenderingPaused(locked);
            };
            _hudHotkeys = new HudHotkeys(_messages, ToggleVisible, _pet.ToggleClickThrough);
            _hotkey = new HotkeyService(_messages);
            _hotkey.Pressed += OnHotkeyPressed;
            _hotkey.Released += () => Controller?.PushToTalkUp();
            RegisterHotkey();
            AutoStart.Apply(Settings.LaunchAtSignIn);
            UpdateTooltip(Controller.Status);

            if (Settings.SimulatedMode) _pet.ShowNotice("SIMULATED mode: replies are scripted, not Gemini.", TimeSpan.FromSeconds(6));
            else if (!_hasKey) _pet.ShowNotice("Hi! I'm Buddy. Right-click me → Settings to add your Gemini API key.", TimeSpan.FromSeconds(10));
            Log.Info($"Services ready in {_startup.ElapsedMilliseconds} ms");
            if (_args.Contains("--settings")) OpenSettings();
            if (_args.Contains("--memory")) OpenMemory();
            if (_args.Contains("--mock-interview")) OpenInterview();
            if (_args.Contains("--perf-text")) _ = PerfDriver.RunAsync(this, _args);
            if (Array.IndexOf(_args, "--render-ui") is var ru and >= 0 && ru + 1 < _args.Length)
                _ = UiPreview.RunAsync(this, _args[ru + 1]).ContinueWith(t =>
                {
                    if (t.Exception is { } ex) Log.Error("UI preview failed", ex.InnerException);
                    Application.Current.Dispatcher.BeginInvoke(() => _ = QuitAsync());
                }, TaskScheduler.FromCurrentSynchronizationContext());
            if (Array.IndexOf(_args, "--capture-selftest") is var st and >= 0 && st + 1 < _args.Length)
                _ = CaptureSelfTest.RunAsync(_args[st + 1]).ContinueWith(_ => Application.Current.Dispatcher.BeginInvoke(() => _ = QuitAsync()));
        }
        catch (Exception ex)
        {
            Log.Error("Initialization failed", ex);
            _pet.ShowNotice("Something went wrong starting up. See the log in %LOCALAPPDATA%\\BuddyBot\\logs.", TimeSpan.FromSeconds(15));
        }
    }

    private void PostToUi(Action work)
    {
        if (_dispatcher.HasShutdownStarted) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (!_quitting) work();
        });
    }

    private string? SafeReadKey()
    {
        try { return Credentials.Read(); }
        catch (Exception ex) { Log.Error("Credential read failed", ex); return null; }
    }

    // ---------------- visibility ----------------

    public void ShowPet()
    {
        if (_quitting) return;
        if (!_pet.IsVisible) _pet.Show();
        _pet.EnsureVisiblePlacement();
        _pet.SetRenderingPaused(_windowsLocked);
        Controller?.SetHidden(false);
    }

    public void HidePet()
    {
        if (_quitting) return;
        _pet.Hide();
        _pet.SetRenderingPaused(true);
        Controller?.SetHidden(true);
    }

    private void ToggleVisible()
    {
        if (_pet.IsVisible) HidePet();
        else ShowPet();
    }

    private void OnHotkeyPressed()
    {
        if (_quitting || _practice is not null) return;
        if (!_pet.IsVisible) ShowPet(); // an explicit key press is consent to show and listen
        Controller?.PushToTalkDown();
    }

    // ---------------- menu ----------------

    public void ShowMenu(IntPtr owner, bool fromHud = false)
    {
        if (_quitting) return;
        var s = Controller?.Status;
        string visibility = _pet.IsVisible ? "Hide Buddy" : "Show Buddy";
        visibility += _hudHotkeys?.VisibilityRegistered == true
            ? $" ({HudHotkeys.VisibilityGesture})" : $" ({HudHotkeys.VisibilityGesture} unavailable)";
        string clickThrough = "Click-through lock";
        clickThrough += _hudHotkeys?.ClickThroughRegistered == true
            ? $" ({HudHotkeys.ClickThroughGesture})" : $" ({HudHotkeys.ClickThroughGesture} unavailable)";
        string talkHint = Settings.IsHandsFree ? "Hands-free: just talk"
            : _hotkey?.CurrentGesture is { } gesture ? $"Hold {gesture} to talk" : "Use the talk button on Buddy";
        var items = new List<PopupMenu.Item>
        {
            new((int)Cmd.ToggleVisible, visibility),
            new((int)Cmd.ClickThrough, clickThrough, Checked: _pet.IsClickThrough),
            new((int)Cmd.TalkHint, talkHint, Enabled: false),
            PopupMenu.Item.Separator,
            new((int)Cmd.MuteMic, "Mute microphone", Checked: s?.MicMuted ?? Settings.MicMuted),
            new((int)Cmd.MuteSpeaker, "Mute speaker", Checked: s?.SpeakerMuted ?? Settings.SpeakerMuted),
            new((int)Cmd.HandsFree, "Hands-free conversation", Checked: Settings.IsHandsFree),
            new((int)Cmd.Stop, "Stop response", Enabled: s is { Activity: ActivityState.Speaking or ActivityState.Waiting }),
            PopupMenu.Item.Separator,
            new((int)Cmd.LookOnce, "Look at my screen (once)…"),
            new((int)Cmd.LiveShare, Screen?.IsLiveSharing == true ? $"Stop sharing screen" : "Share screen live while we talk…", Checked: Screen?.IsLiveSharing == true),
            PopupMenu.Item.Separator,
            new((int)Cmd.SizeSmall, "Size: small (75%)", Checked: Math.Abs(Settings.PetScale - 0.75) < 0.01),
            new((int)Cmd.SizeMedium, "Size: medium (100%)", Checked: Math.Abs(Settings.PetScale - 1.0) < 0.01),
            new((int)Cmd.SizeLarge, "Size: large (140%)", Checked: Math.Abs(Settings.PetScale - 1.4) < 0.01),
            new((int)Cmd.CaptureExclusion, "Presenter Privacy Mode", Checked: Settings.ContentProtection),
            PopupMenu.Item.Separator,
            new((int)Cmd.Chat, "Type / captions…", Enabled: _practice is null),
            new((int)Cmd.MockInterview, "Mock interview…"),
            new((int)Cmd.Memory, "Memory…"),
            new((int)Cmd.Settings, "Settings…"),
            PopupMenu.Item.Separator,
            new((int)Cmd.Quit, "Quit Buddy"),
        };
        if (fromHud) _pet.ShowHudMenu(items, ExecuteMenuCommand);
        else ExecuteMenuCommand(PopupMenu.Show(owner, items));
    }

    private void ExecuteMenuCommand(int command)
    {
        if (_quitting) return;
        switch ((Cmd)command)
        {
            case Cmd.ToggleVisible: ToggleVisible(); break;
            case Cmd.ClickThrough: _pet.ToggleClickThrough(); break;
            case Cmd.MuteMic: ToggleMic(); break;
            case Cmd.MuteSpeaker: ToggleSpeaker(); break;
            case Cmd.HandsFree: SetHandsFree(!Settings.IsHandsFree); break;
            case Cmd.Stop: Controller?.StopResponse(); break;
            case Cmd.SizeSmall: SetPetScale(0.75); break;
            case Cmd.SizeMedium: SetPetScale(1.0); break;
            case Cmd.SizeLarge: SetPetScale(1.4); break;
            case Cmd.CaptureExclusion: SetContentProtection(!Settings.ContentProtection); break;
            case Cmd.LookOnce: _ = LookAtScreenOnceAsync(); break;
            case Cmd.LiveShare: ToggleLiveShare(); break;
            case Cmd.Chat: OpenChat(); break;
            case Cmd.MockInterview: OpenInterview(); break;
            case Cmd.Memory: OpenMemory(); break;
            case Cmd.Settings: OpenSettings(); break;
            case Cmd.Quit: _ = QuitAsync(); break;
        }
    }

    // ---------------- screen ----------------

    /// <summary>Picker → one screenshot, attached to the user's next spoken or typed turn.</summary>
    public async Task LookAtScreenOnceAsync()
    {
        if (Screen is null || Controller is null || _practice is not null) return;
        var result = await Screen.PickAndCaptureAsync("", CancellationToken.None);
        if (_practice is not null) return;
        switch (result.Outcome)
        {
            case CaptureOutcome.Captured:
                Controller.AttachScreenFrame(result.Frame!);
                _pet.ShowNotice($"Got it — I'm looking at \"{Shorten(result.Frame!.SourceLabel)}\". Now ask me (hold {Settings.PushToTalkHotkey} or type).", TimeSpan.FromSeconds(8));
                break;
            case CaptureOutcome.Blocked:
                _pet.ShowNotice($"I won't look at that window ({result.Message}).");
                break;
            case CaptureOutcome.Failed or CaptureOutcome.TargetGone:
                _pet.ShowNotice("I couldn't capture that. Try another window or the entire screen.");
                break;
        }
    }

    public void ToggleLiveShare()
    {
        if (Screen is null || Controller is null || _practice is not null) return;
        if (Screen.IsLiveSharing)
        {
            Screen.StopLiveShare();
            _pet.ShowNotice("Stopped sharing your screen.");
            return;
        }
        var target = Screen.StartLiveShareInteractive();
        if (target is not null)
            _pet.ShowNotice($"Sharing \"{Shorten(target.Label)}\" while we talk (only while you speak, ≤1 frame/s). Stops after {Settings.LiveShareMinutes} min.", TimeSpan.FromSeconds(8));
    }

    internal Task PetPreviewAsync(string petPath, string ringPath) => _pet.RenderPreviewAsync(petPath, ringPath);

    private static string Shorten(string s) => s.Length > 40 ? s[..40] + "…" : s;

    // ---------------- knowledge ----------------

    /// <summary>(Re)indexes the knowledge folder in the background. Progress messages arrive on the UI thread.</summary>
    public async Task<IndexResult?> ReindexKnowledgeAsync(Action<string>? progress)
    {
        var folder = Settings.KnowledgeFolder;
        if (Knowledge is null || string.IsNullOrEmpty(folder)) return null;
        _indexing?.Cancel();
        var cts = _indexing = new CancellationTokenSource();
        var cap = Math.Clamp(Settings.KnowledgeCapMB, 1, 2048) * 1024L * 1024L;
        try
        {
            var reporter = progress is null ? null : new Progress<string>(m =>
            {
                if (!_quitting && !cts.IsCancellationRequested) progress(m);
            });
            var result = await Task.Run(() => Knowledge.Index(folder, cap, cts.Token, reporter), cts.Token);
            if (!_quitting) Controller?.ApplySettings(); // new tool availability applies from the next session
            return result;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Error("Knowledge indexing failed", ex);
            if (!_quitting) progress?.Invoke($"Indexing failed: {ex.Message}");
            return null;
        }
        finally
        {
            if (ReferenceEquals(_indexing, cts)) _indexing = null;
            cts.Dispose();
        }
    }

    public void ClearKnowledge()
    {
        _indexing?.Cancel();
        Knowledge?.Clear();
    }

    public void SetPetScale(double scale)
    {
        _pet.SetScale(scale, persist: true);
        ScheduleSave();
    }

    /// <summary>Live preview from the Settings slider; not persisted until Save.</summary>
    public void PreviewPetScale(double scale)
    {
        if (!_quitting) _pet.SetScale(scale, persist: false);
    }

    public void SetContentProtection(bool enabled)
    {
        Settings.ContentProtection = enabled;
        _pet.SetContentProtection(enabled, showFailure: true);
        ScheduleSave();
    }

    public void ToggleMic() => Controller?.SetMicMuted(!(Controller.Status.MicMuted));
    public void ToggleSpeaker() => Controller?.SetSpeakerMuted(!(Controller.Status.SpeakerMuted));

    public void SetHandsFree(bool on)
    {
        Settings.Mode = on ? ConversationMode.HandsFree : ConversationMode.PushToTalk;
        ScheduleSave();
        Controller?.ApplySettings();
        _pet.ShowNotice(on ? "Hands-free on: I'm listening while visible. Headphones recommended." : "Push-to-talk on.", TimeSpan.FromSeconds(4));
    }

    // ---------------- windows ----------------

    public void OpenChat()
    {
        if (Controller is null || _practice is not null) return;
        if (_chat is null)
        {
            _chat = new ChatWindow(this);
            _chat.Closed += (_, _) => _chat = null;
        }
        _chat.ShowNear(_pet);
    }

    private void OpenInterview()
    {
        if (Controller is null || _quitting) return;
        if (_interview is null)
        {
            var window = _interview = new InterviewWindow(this);
            window.SetWindowsLocked(_windowsLocked);
            window.Closed += (_, _) =>
            {
                _interview = null;
                _ = EndPracticeAsync();
            };
            window.Show();
        }
        if (_interview.WindowState == WindowState.Minimized) _interview.WindowState = WindowState.Normal;
        _interview.Activate();
    }

    internal async Task<ConversationController?> StartPracticeAsync(InterviewWindow owner, MockInterview interview, bool useNotes)
    {
        if (_practiceEnding is not null) await _practiceEnding;
        if (_quitting || _windowsLocked || _interview != owner || _practice is not null ||
            Controller is not { } companion || Memory is not { } memory) return null;

        var settings = Settings.Clone();
        settings.Mode = ConversationMode.PushToTalk;
        settings.ShowCaptions = true;
        settings.ShowUserCaptions = true;
        var playback = new PlaybackBuffer(TimeSpan.FromSeconds(30));

        _practice = new ConversationController(new ConversationDependencies
        {
            Interview = interview,
            Knowledge = useNotes ? Knowledge : null,
            Settings = () => settings,
            Memory = memory,
            TransportFactory = s => s.SimulatedMode ? new SimulatedLiveTransport(interview: true) : new GeminiLiveTransport(SafeReadKey),
            HasCredentials = () => _hasKey,
            MicrophoneFactory = () => new WasapiMicrophone(),
            SpeakerFactory = () => new WasapiSpeaker(playback),
            Playback = playback,
        });
        var practice = _practice;
        _chat?.Close();
        companion.SetSessionLocked(true);
        await companion.FlushAsync();
        return _interview == owner && _practice == practice ? practice : null;
    }

    internal Task EndPracticeAsync()
    {
        if (_practiceEnding is { IsCompleted: false }) return _practiceEnding;
        if (_practice is not { } practice) return Task.CompletedTask;
        return _practiceEnding = DisposePracticeAsync(practice);
    }

    private async Task DisposePracticeAsync(ConversationController practice)
    {
        try { await practice.DisposeAsync(); }
        catch (Exception ex) { Log.Error("Interview shutdown failed", ex); }
        finally
        {
            _practice = null;
            if (!_quitting) Controller?.SetSessionLocked(_windowsLocked);
        }
    }

    public void OpenSettings()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    public void OpenMemory()
    {
        if (Memory is null) return;
        if (_memoryWindow is null)
        {
            _memoryWindow = new MemoryWindow(this);
            _memoryWindow.Closed += (_, _) => _memoryWindow = null;
        }
        _memoryWindow.Show();
        _memoryWindow.Activate();
    }

    public IAudioDeviceCatalog GetDevices() => Devices ??= new WasapiDeviceCatalog();

    // ---------------- settings & credentials ----------------

    public void ApplySettings(AppSettings updated)
    {
        var placement = Settings.Placement;
        var collapsed = Settings.Collapsed;
        foreach (var prop in typeof(AppSettings).GetProperties().Where(p => p.CanWrite))
            prop.SetValue(Settings, prop.GetValue(updated));
        Settings.Placement = placement;
        Settings.Collapsed = collapsed;
        _pet.SetScale(Settings.PetScale, persist: true);
        _pet.SetContentProtection(Settings.ContentProtection, showFailure: true);
        SaveSettingsNow();
        RegisterHotkey();
        AutoStart.Apply(Settings.LaunchAtSignIn);
        Controller?.ApplySettings();
        if (Controller is not null)
        {
            Controller.SetMicMuted(Settings.MicMuted);
            Controller.SetSpeakerMuted(Settings.SpeakerMuted);
            _pet.UpdateStatus(Controller.Status);
        }
    }

    private void RegisterHotkey()
    {
        if (_hotkey is null) return;
        if (!_hotkey.Register(Settings.PushToTalkHotkey))
            _pet.ShowNotice($"Couldn't register {Settings.PushToTalkHotkey} (in use?). Hold the talk button on me instead, or pick another key in Settings.", TimeSpan.FromSeconds(8));
    }

    public void SaveKey(string key)
    {
        Credentials.Write(key);
        _hasKey = true;
        Log.Info("API key saved to Windows Credential Manager");
    }

    public void RemoveKey()
    {
        Credentials.Delete();
        _hasKey = false;
        Log.Info("API key removed");
    }

    /// <summary>Opens a real Live session with the given key and model, then closes it. Never logs the key.</summary>
    public async Task<string> TestConnectionAsync(string? candidateKey, string model)
    {
        var key = string.IsNullOrWhiteSpace(candidateKey) ? SafeReadKey() : candidateKey.Trim();
        if (string.IsNullOrEmpty(key)) return "No key to test.";
        await using var transport = new GeminiLiveTransport(() => key, TimeSpan.FromSeconds(12));
        var sw = Stopwatch.StartNew();
        try
        {
            await transport.ConnectAsync(new LiveSessionConfig(model, "Reply briefly.", Settings.Voice, true, "", null), CancellationToken.None);
            return $"Connected to {model} in {sw.ElapsedMilliseconds} ms. ✓";
        }
        catch (LiveException ex)
        {
            return $"{ex.Error.UserMessage} ({ex.Error.Kind}: {Sanitizer.Clean(ex.Error.Message)})";
        }
        finally
        {
            await transport.CloseAsync();
        }
    }

    public void ScheduleSave()
    {
        _saveDebounce.Stop();
        _saveDebounce.Start();
    }

    private void SaveSettingsNow()
    {
        try { _settingsStore.Save(Settings); }
        catch (Exception ex) { Log.Error("Saving settings failed", ex); }
    }

    // ---------------- controller events ----------------

    private void OnStatus(PetStatus s)
    {
        _pet.UpdateStatus(s);
        _chat?.UpdateStatus(s);
        UpdateTooltip(s);
        if (_savedMutes != (s.MicMuted, s.SpeakerMuted))
        {
            _savedMutes = (s.MicMuted, s.SpeakerMuted);
            Settings.MicMuted = s.MicMuted;
            Settings.SpeakerMuted = s.SpeakerMuted;
            ScheduleSave();
        }
    }

    private (bool, bool)? _savedMutes;

    private void UpdateTooltip(PetStatus s) =>
        _tray?.SetTooltip($"{Settings.CompanionName} — {PetStateDeriver.Describe(s)}");

    private void OnCaption(Caption c)
    {
        _pet.ShowCaption(c);
        _chat?.AddCaption(c);
    }

    // ---------------- shutdown ----------------

    public async Task QuitAsync()
    {
        if (_quitting) return;
        _quitting = true;
        Log.Info("Quitting");
        Screen?.StopLiveShare();
        _chat?.Close();
        _settingsWindow?.Close();
        _memoryWindow?.Close();
        _interview?.Close();
        _pet.CloseForReal();
        await EndPracticeAsync();
        if (Controller is not null)
        {
            try { await Controller.DisposeAsync(); } catch (Exception ex) { Log.Error("Controller shutdown", ex); }
            Controller = null;
        }
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _quitting = true;
        _saveDebounce.Stop();
        _displayDebounce.Stop();
        if (Settings is not null) SaveSettingsNow();
        _hotkey?.Dispose();
        _hudHotkeys?.Dispose();
        _tray?.Dispose();
        _messages?.Dispose();
        _indexing?.Cancel();
        ShutdownController(_practice);
        ShutdownController(Controller);
        Screen?.StopLiveShare();
        (Devices as IDisposable)?.Dispose();
        Knowledge?.Dispose();
        Store?.Dispose();
        Log.Info("Stopped");
    }

    // WPF can call OnExit during Windows session shutdown without passing through QuitAsync.
    private static void ShutdownController(ConversationController? controller)
    {
        if (controller is null) return;
        try { controller.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        catch (Exception ex) { Log.Error("Controller shutdown", ex); }
    }
}
