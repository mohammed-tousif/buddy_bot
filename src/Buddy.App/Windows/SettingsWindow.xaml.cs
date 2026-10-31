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
        CaptureBox.IsChecked = s.ExcludeFromCapture;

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
        if (!HotkeyService.TryParse(hotkey, out _, out _))
        {
            MessageBox.Show(this, "The hotkey needs at least one modifier and one key, e.g. Ctrl+Alt+B.", "Buddy");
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
        s.ShowUserCaptions = UserCaptionsBox.IsChecked == true;
        s.AutoSaveMemories = AutoMemoryBox.IsChecked == true;
        s.PersistRecentContext = RecentContextBox.IsChecked == true;
        s.KeepConversationHistory = HistoryBox.IsChecked == true;
        s.MemoryTokenBudget = int.TryParse(BudgetBox.Text, out var budget) ? Math.Clamp(budget, 100, 4000) : s.MemoryTokenBudget;
        s.LaunchAtSignIn = AutoStartBox.IsChecked == true;
        s.GpuRendering = GpuBox.IsChecked == true;
        s.PetScale = AppSettings.ClampScale(ScaleSlider.Value / 100.0);
        s.ExcludeFromCapture = CaptureBox.IsChecked == true;
        _scaleSaved = true;
        s.InputDeviceId = InputBox.SelectedItem is AudioDevice { Id.Length: > 0 } inDev ? inDev.Id : null;
        s.OutputDeviceId = OutputBox.SelectedItem is AudioDevice { Id.Length: > 0 } outDev ? outDev.Id : null;
        if (!s.PersistRecentContext && _host.Store is { } store) store.ClearTurns();
        if (!s.KeepConversationHistory && _host.Settings.KeepConversationHistory && _host.Store is { } st2) st2.ClearHistory();
        _host.ApplySettings(s);
        SavedText.Text = "Saved ✓";
    }
}
