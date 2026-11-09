using Buddy.Core.Gemini;

namespace Buddy.Core.Conversation;

public enum MicState { Off, Capturing }
public enum ConnectionState { Disconnected, Connecting, Connected, Reconnecting, Error }
public enum ActivityState { Idle, Listening, Waiting, Speaking }
public enum PetAnimation { Idle, Listening, Waiting, Speaking, Sleeping, Muted, Offline }

/// <summary>
/// Snapshot of independent state dimensions. Microphone, speaker, connection and activity are kept separate so
/// combinations such as "speaking while the microphone is muted and the connection is reconnecting" are representable.
/// </summary>
public sealed record PetStatus(
    MicState Mic,
    bool MicMuted,
    bool SpeakerMuted,
    ConnectionState Connection,
    ActivityState Activity,
    LiveError? LastError,
    bool HandsFree,
    bool Simulated,
    bool Hidden,
    DateTimeOffset LastInteraction,
    bool ScreenAttached = false,
    bool LiveSharing = false)
{
    public static readonly TimeSpan SleepAfter = TimeSpan.FromMinutes(5);

    public static PetStatus Initial(bool micMuted, bool speakerMuted, bool handsFree, bool simulated) =>
        new(MicState.Off, micMuted, speakerMuted, ConnectionState.Disconnected, ActivityState.Idle, null, handsFree, simulated, false, DateTimeOffset.UtcNow);
}

public static class PetStateDeriver
{
    /// <summary>Picks the single animation to show; badges (mic/speaker muted, offline) are shown separately.</summary>
    public static PetAnimation Derive(PetStatus s, DateTimeOffset now)
    {
        switch (s.Activity)
        {
            case ActivityState.Speaking: return PetAnimation.Speaking;
            case ActivityState.Listening: return PetAnimation.Listening;
            case ActivityState.Waiting: return PetAnimation.Waiting;
        }
        if (s.Connection is ConnectionState.Connecting or ConnectionState.Reconnecting) return PetAnimation.Waiting;
        if (s.Connection == ConnectionState.Error) return PetAnimation.Offline;
        if (s.MicMuted && !s.HandsFree) return now - s.LastInteraction > PetStatus.SleepAfter ? PetAnimation.Sleeping : PetAnimation.Muted;
        if (s.MicMuted) return PetAnimation.Muted;
        if (s.HandsFree && s.Mic == MicState.Capturing) return PetAnimation.Idle;
        return now - s.LastInteraction > PetStatus.SleepAfter ? PetAnimation.Sleeping : PetAnimation.Idle;
    }

    public static string Describe(PetStatus s)
    {
        var parts = new List<string>
        {
            s.Activity switch
            {
                ActivityState.Listening => "listening",
                ActivityState.Waiting => "thinking",
                ActivityState.Speaking => "speaking",
                _ => "idle",
            },
        };
        if (s.MicMuted) parts.Add("mic muted");
        if (s.SpeakerMuted) parts.Add("speaker muted");
        if (s.Connection == ConnectionState.Error) parts.Add("offline");
        else if (s.Connection is ConnectionState.Connecting or ConnectionState.Reconnecting) parts.Add("connecting");
        else if (s.Connection == ConnectionState.Connected) parts.Add("connected");
        if (s.HandsFree) parts.Add("hands-free");
        if (s.LiveSharing) parts.Add("SHARING SCREEN");
        else if (s.ScreenAttached) parts.Add("screenshot attached");
        if (s.Simulated) parts.Add("SIMULATED");
        return string.Join(", ", parts);
    }
}

public sealed record Caption(string Role, string Text, bool Final);
