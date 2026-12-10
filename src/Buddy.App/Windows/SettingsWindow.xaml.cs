using System.Windows;
using Buddy.App.Interop;
using Buddy.Core.Audio;
using Buddy.Core.Settings;

namespace Buddy.App.Windows;

public partial class SettingsWindow : Window
{
    private static readonly string[] Voices = ["Kore", "Puck", "Charon", "Fenrir", "Aoede", "Leda", "Orus", "Zephyr"];
    private static readonly AudioDevice DefaultDevice = new("", "System default", true);
    private readonly AppHost _host;
    private bool _scaleSaved;

    internal SettingsWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        ThemeManager.Attach(this);
        Nav.SelectionChanged += (_, _) => ShowPage((Nav.SelectedItem as System.Windows.Controls.ListBoxItem)?.Tag as string ?? "General");
        Load(host.Settings);
        SaveButton.Click += (_, _) => Save();
        CloseButton.Click += (_, _) => Close();
        SaveKeyButton.Click += (_, _) => SaveKey();
        RemoveKeyButton.Click += (_, _) => RemoveKey();
        TestButton.Click += async (_, _) =>
        {
            TestButton.IsEnabled = false;
            TestResult.Text = "Connecting…";
            try { TestResult.Text = await _host.TestConnectionAsync(KeyBox.Password, ModelBox.Text.Trim()); }
            finally { TestButton.IsEnabled = true; }
        };
        ScaleSlider.ValueChanged += (_, e) =>
        {
            ScaleText.Text = $"{e.NewValue:0}%";
            if (IsLoaded) _host.PreviewPetScale(e.NewValue / 100.0);
        };
        Closed += (_, _) => { if (!_scaleSaved) _host.PreviewPetScale(_host.Settings.PetScale); };
        BrowseFolderButton.Click += async (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the folder Buddy may search" };
            if (dialog.ShowDialog(this) != true) return;
            FolderBox.Text = dialog.FolderName;
            _host.Settings.KnowledgeFolder = dialog.FolderName;
            _host.ScheduleSave();
            await ReindexAsync();
        };
        ClearFolderButton.Click += (_, _) =>
        {
            FolderBox.Text = "";
            _host.Settings.KnowledgeFolder = null;
            _host.ScheduleSave();
            _host.ClearKnowledge();
            _host.Controller?.ApplySettings();
            UpdateKnowledgeStatus("Folder removed and index deleted.");
        };
        ReindexButton.Click += async (_, _) => await ReindexAsync();
        ClearIndexButton.Click += (_, _) => { _host.ClearKnowledge(); UpdateKnowledgeStatus("Index deleted."); };
        CaptionsBox.Checked += (_, _) => UserCaptionsBox.IsEnabled = true;
        CaptionsBox.Unchecked += (_, _) => UserCaptionsBox.IsEnabled = false;
    }

    private void Load(AppSettings s)
    {
        UpdateKeyStatus();
        ModelBox.Text = s.Model;
        VoiceBox.ItemsSource = Voices;
        VoiceBox.Text = s.Voice;
        SimulatedBox.IsChecked = s.SimulatedMode;
        NameBox.Text = s.CompanionName;
        PersonalityBox.Text = s.Personality;
        PttRadio.IsChecked = !s.IsHandsFree;
        HandsFreeRadio.IsChecked = s.IsHandsFree;
        HotkeyBox.Text = s.PushToTalkHotkey;
        IdleBox.Text = s.IdleDisconnectSeconds.ToString();
        CaptionsBox.IsChecked = s.ShowCaptions;
        CaptureSystemAudioBox.IsChecked = s.CaptureSystemAudio;
        UserCaptionsBox.IsChecked = s.ShowUserCaptions;
        UserCaptionsBox.IsEnabled = s.ShowCaptions;
        AutoMemoryBox.IsChecked = s.AutoSaveMemories;
        RecentContextBox.IsChecked = s.PersistRecentContext;
        HistoryBox.IsChecked = s.KeepConversationHistory;
        BudgetBox.Text = s.MemoryTokenBudget.ToString();
        AutoStartBox.IsChecked = s.LaunchAtSignIn;
        GpuBox.IsChecked = s.GpuRendering;
        ScaleSlider.Value = Math.Round(AppSettings.ClampScale(s.PetScale) * 100);
        ScaleText.Text = $"{ScaleSlider.Value:0}%";
        CaptureBox.IsChecked = s.ContentProtection;
        ScreenToolBox.IsChecked = s.AllowScreenTool;
        BlockPwBox.IsChecked = s.BlockPasswordManagers;
        BlockBankBox.IsChecked = s.BlockBanking;
        LiveMinutesBox.Text = s.LiveShareMinutes.ToString();
        FolderBox.Text = s.KnowledgeFolder ?? "";
        CapBox.Text = s.KnowledgeCapMB.ToString();
        UpdateKnowledgeStatus();

        try
        {
            var devices = _host.GetDevices();
            InputBox.ItemsSource = new[] { DefaultDevice }.Concat(devices.CaptureDevices()).ToList();
            OutputBox.ItemsSource = new[] { DefaultDevice }.Concat(devices.RenderDevices()).ToList();
        }
        catch (Exception ex)
        {
            Buddy.Core.Common.Log.Error("Device enumeration failed", ex);
            InputBox.ItemsSource = OutputBox.ItemsSource = new[] { DefaultDevice };
        }
        InputBox.SelectedItem = ((IEnumerable<AudioDevice>)InputBox.ItemsSource).FirstOrDefault(d => d.Id == (s.InputDeviceId ?? "")) ?? DefaultDevice;
        OutputBox.SelectedItem = ((IEnumerable<AudioDevice>)OutputBox.ItemsSource).FirstOrDefault(d => d.Id == (s.OutputDeviceId ?? "")) ?? DefaultDevice;

        if (_host.Store is { } store)
        {
            var usage = store.UsageSince(DateTimeOffset.UtcNow.AddDays(-1));
            string Line(string kind, string label) => usage.TryGetValue(kind, out var u) ? $"{label}: {u.Events} events, {u.Tokens:N0} tokens reported" : $"{label}: none";
            UsageText.Text = string.Join("\n", Line("live", "Conversation usage messages"), Line("memory_tool", "Memory tool calls (included in conversation tokens)"),
                Line("summary_local", "Summaries (local, no model cost)")) + "\nToken counts are Gemini's own usage reports; this is not a bill.";
        }
        PathsText.Text = $"Data folder: {_host.Paths.Root}";
    }

    public void ShowPage(string page)
    {
        var navItem = Nav.Items.OfType<System.Windows.Controls.ListBoxItem>().FirstOrDefault(i => (string)i.Tag == page);
        if (navItem is not null && !ReferenceEquals(Nav.SelectedItem, navItem)) { Nav.SelectedItem = navItem; return; } // re-enters via SelectionChanged
        foreach (var (name, panel) in new[] { ("General", PageGeneral), ("Conversation", PageConversation), ("Screen", PageScreen),
                     ("Knowledge", PageKnowledge), ("Memory", PageMemory), ("Appearance", PageAppearance), ("Usage", PageUsage) })
            panel.Visibility = name == page ? Visibility.Visible : Visibility.Collapsed;
        Scroller.ScrollToTop();
    }

    private async Task ReindexAsync()
    {
        if (string.IsNullOrEmpty(_host.Settings.KnowledgeFolder)) { UpdateKnowledgeStatus("Choose a folder first."); return; }
        if (int.TryParse(CapBox.Text, out var cap)) _host.Settings.KnowledgeCapMB = Math.Clamp(cap, 1, 2048);
        ReindexButton.IsEnabled = false;
        KnowledgeStatus.Text = "Indexing…";
        try
        {
            var r = await _host.ReindexKnowledgeAsync(m => KnowledgeStatus.Text = m);
            UpdateKnowledgeStatus(r is null ? null :
                $"Done: {r.Added} added, {r.Updated} updated, {r.Removed} removed, {r.Unchanged} unchanged, {r.Skipped} skipped." + (r.CapReached ? " Size cap reached — some files were not indexed." : ""));
        }
        finally { ReindexButton.IsEnabled = true; }
    }

    private void UpdateKnowledgeStatus(string? headline = null)
    {
        var stats = _host.Knowledge?.Stats();
        var line = stats is null || stats.Files == 0
            ? "Nothing indexed."
            : $"{stats.Files} file(s), {stats.TextBytes / 1024.0 / 1024.0:0.0} MB of text" +
              (stats.LastIndexed is { } t ? $", indexed {t.ToLocalTime():g}" : "");
        KnowledgeStatus.Text = headline is null ? line : headline + "\n" + line;
    }

    private void UpdateKeyStatus() =>
        KeyStatus.Text = _host.HasKey ? "An API key is saved. Paste a new one to replace it." : "No API key saved yet. Paste your Gemini API key below.";

    private void SaveKey()
    {
        var key = KeyBox.Password.Trim();
        if (key.Length < 20) { TestResult.Text = "That doesn't look like a complete API key."; return; }
        try
        {
            _host.SaveKey(key);
            KeyBox.Clear();
            TestResult.Text = "Key saved. Use Test connection to verify it.";
        }
        catch (Exception ex) { TestResult.Text = $"Could not save the key: {ex.Message}"; }
        UpdateKeyStatus();
    }

    private void RemoveKey()
    {
        if (MessageBox.Show(this, "Remove the saved Gemini API key?", "Buddy", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { _host.RemoveKey(); TestResult.Text = "Key removed."; }
        catch (Exception ex) { TestResult.Text = $"Could not remove the key: {ex.Message}"; }
        UpdateKeyStatus();
    }

    private void Save()
    {
        var s = _host.Settings.Clone();
        var hotkey = HotkeyBox.Text.Trim();
        if (!HotkeyService.TryParse(hotkey, out var modifiers, out var key))
        {
            MessageBox.Show(this, "The hotkey needs at least one modifier and one key, e.g. Ctrl+Alt+B.", "Buddy");
            return;
        }
        if (HudHotkeys.IsReserved(modifiers, key))
        {
            MessageBox.Show(this, "Ctrl+Shift+H and Ctrl+Shift+L are used by the floating HUD. Choose a different talk hotkey.", "Buddy");
            return;
        }
        s.Model = string.IsNullOrWhiteSpace(ModelBox.Text) ? s.Model : ModelBox.Text.Trim();
        s.Voice = string.IsNullOrWhiteSpace(VoiceBox.Text) ? s.Voice : VoiceBox.Text.Trim();
        s.SimulatedMode = SimulatedBox.IsChecked == true;
        s.CompanionName = string.IsNullOrWhiteSpace(NameBox.Text) ? "Buddy" : NameBox.Text.Trim();
        s.Personality = PersonalityBox.Text.Trim();
        s.Mode = HandsFreeRadio.IsChecked == true ? ConversationMode.HandsFree : ConversationMode.PushToTalk;
        s.PushToTalkHotkey = hotkey;
        s.IdleDisconnectSeconds = int.TryParse(IdleBox.Text, out var idle) ? Math.Clamp(idle, 10, 3600) : s.IdleDisconnectSeconds;
        s.ShowCaptions = CaptionsBox.IsChecked == true;
        s.CaptureSystemAudio = CaptureSystemAudioBox.IsChecked == true;
        s.ShowUserCaptions = UserCaptionsBox.IsChecked == true;
        s.AutoSaveMemories = AutoMemoryBox.IsChecked == true;
        s.PersistRecentContext = RecentContextBox.IsChecked == true;
        s.KeepConversationHistory = HistoryBox.IsChecked == true;
        s.MemoryTokenBudget = int.TryParse(BudgetBox.Text, out var budget) ? Math.Clamp(budget, 100, 4000) : s.MemoryTokenBudget;
        s.LaunchAtSignIn = AutoStartBox.IsChecked == true;
        s.GpuRendering = GpuBox.IsChecked == true;
        s.PetScale = AppSettings.ClampScale(ScaleSlider.Value / 100.0);
        s.ContentProtection = CaptureBox.IsChecked == true;
        s.AllowScreenTool = ScreenToolBox.IsChecked == true;
        s.BlockPasswordManagers = BlockPwBox.IsChecked == true;
        s.BlockBanking = BlockBankBox.IsChecked == true;
        s.LiveShareMinutes = int.TryParse(LiveMinutesBox.Text, out var liveMin) ? Math.Clamp(liveMin, 1, 120) : s.LiveShareMinutes;
        s.KnowledgeCapMB = int.TryParse(CapBox.Text, out var capMb) ? Math.Clamp(capMb, 1, 2048) : s.KnowledgeCapMB;
        _scaleSaved = true;
        s.InputDeviceId = InputBox.SelectedItem is AudioDevice { Id.Length: > 0 } inDev ? inDev.Id : null;
        s.OutputDeviceId = OutputBox.SelectedItem is AudioDevice { Id.Length: > 0 } outDev ? outDev.Id : null;
        if (!s.PersistRecentContext && _host.Store is { } store) store.ClearTurns();
        if (!s.KeepConversationHistory && _host.Settings.KeepConversationHistory && _host.Store is { } st2) st2.ClearHistory();
        _host.ApplySettings(s);
        SavedText.Text = "Saved ✓";
    }
}
