using System.Text.Json;
using System.Text.Json.Serialization;
using Buddy.Core.Common;

namespace Buddy.Core.Settings;

public enum ConversationMode { PushToTalk, HandsFree }

/// <summary>Ordinary, non-secret settings persisted as JSON. The API key lives in Credential Manager instead.</summary>
public sealed class AppSettings
{
    // Gemini
    public string Model { get; set; } = "gemini-3.8-live";
    public string Voice { get; set; } = "Kore";
    public bool SimulatedMode { get; set; }

    // Companion
    public string CompanionName { get; set; } = "Buddy";
    public string Personality { get; set; } = "warm, curious, playful and concise";

    // Conversation
    public ConversationMode Mode { get; set; } = ConversationMode.PushToTalk;
    public string PushToTalkHotkey { get; set; } = "Ctrl+Alt+B";
    public bool MicMuted { get; set; }
    public bool SpeakerMuted { get; set; }
    public bool ShowCaptions { get; set; } = true;
    public bool ShowUserCaptions { get; set; } = true;
    public int IdleDisconnectSeconds { get; set; } = 60;
    public int ResponseTimeoutSeconds { get; set; } = 20;
    public string? InputDeviceId { get; set; }
    public string? OutputDeviceId { get; set; }
    public bool CaptureSystemAudio { get; set; }
    /// <summary>Hands-free only: how much louder speech must be while the pet is talking (echo gate).</summary>
    public double EchoGateFactor { get; set; } = 4.0;

    // Screen (every on-demand capture asks which window/screen; nothing is captured silently)
    /// <summary>Lets Gemini ask to look at the screen (the user still picks the window, or cancels).</summary>
    public bool AllowScreenTool { get; set; } = true;
    /// <summary>Live sharing stops automatically after this many minutes.</summary>
    public int LiveShareMinutes { get; set; } = 10;
    public bool BlockPasswordManagers { get; set; } = true;
    public bool BlockBanking { get; set; } = true;

    // Knowledge folder (indexed locally; only excerpts relevant to a question are sent)
    public string? KnowledgeFolder { get; set; }
    public int KnowledgeCapMB { get; set; } = 50;

    // Memory
    public bool AutoSaveMemories { get; set; } = true;
    public bool PersistRecentContext { get; set; } = true;
    public bool KeepConversationHistory { get; set; }
    public int MemoryTokenBudget { get; set; } = 400;

    // Desktop
    public bool LaunchAtSignIn { get; set; }
    /// <summary>
    /// Off by default: for a ~260×375 px window, WPF software rendering measured ~26 MB less private memory, no GPU
    /// memory and slightly lower CPU than the Direct3D path on the development machine. Applies at next start.
    /// </summary>
    public bool GpuRendering { get; set; }
    /// <summary>Pet size multiplier, 0.5–2.0.</summary>
    public double PetScale { get; set; } = 1.0;
    /// <summary>Shrunk to a small status dot (click it to expand).</summary>
    public bool Collapsed { get; set; }
    /// <summary>Keeps the pet out of screenshots, recordings and screen sharing (WDA_EXCLUDEFROMCAPTURE) while visible on screen.</summary>
    [JsonPropertyName("contentProtection")]
    public bool ContentProtection { get; set; } = true;

    public static double ClampScale(double scale) => double.IsFinite(scale) ? Math.Clamp(scale, 0.5, 2.0) : 1.0;
    public PetPlacementSetting? Placement { get; set; }

    [JsonIgnore] public bool IsHandsFree => Mode == ConversationMode.HandsFree;

    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, SettingsStore.Options), SettingsStore.Options)!;
}

public sealed class PetPlacementSetting
{
    public string? MonitorId { get; set; }
    public int MonitorLeft { get; set; }
    public int MonitorTop { get; set; }
    public int MonitorWidth { get; set; }
    public int MonitorHeight { get; set; }
    public double RelX { get; set; }
    public double RelY { get; set; }
}

public sealed class SettingsStore(string path)
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(path)) return new AppSettings();
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var settings = root.Deserialize<AppSettings>(Options) ?? new AppSettings();
            if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("contentProtection", out _) &&
                root.TryGetProperty("ExcludeFromCapture", out var legacy) &&
                legacy.ValueKind is JsonValueKind.True or JsonValueKind.False)
                settings.ContentProtection = legacy.GetBoolean();
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            Log.Warn($"Settings unreadable, using defaults ({ex.GetType().Name}).");
        }
        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
        File.Move(tmp, path, overwrite: true);
    }
}
