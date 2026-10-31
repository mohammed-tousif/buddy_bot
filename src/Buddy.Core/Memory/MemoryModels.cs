using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Buddy.Core.Memory;

/// <summary>Fixed keys for the structured profile layer. Anything else is a long-term fact.</summary>
public static class ProfileKeys
{
    public const string Name = "name";
    public const string PreferredName = "preferred_name";
    public const string Language = "preferred_language";
    public const string ResponseLength = "response_length";
    public const string CompanionName = "companion_name";
    public const string CompanionPersonality = "companion_personality";

    public static readonly IReadOnlySet<string> All = new HashSet<string>
    {
        Name, PreferredName, Language, ResponseLength, CompanionName, CompanionPersonality,
    };

    public static readonly IReadOnlySet<string> CompanionKeys = new HashSet<string> { CompanionName, CompanionPersonality };

    public static bool IsNameKey(string key) => key is Name or PreferredName;

    public static string Label(string key) => key switch
    {
        Name => "Name",
        PreferredName => "Preferred form of address",
        Language => "Preferred language",
        ResponseLength => "Preferred response length",
        CompanionName => "Companion name",
        CompanionPersonality => "Companion personality",
        _ => key.Replace('_', ' '),
    };
}

public static class MemorySources
{
    public const string UserStatement = "user_statement";
    public const string UserExplicit = "user_explicit_request";
    public const string UserCorrection = "user_correction";
    public const string SettingsUi = "settings_ui";
    public const string LocalRule = "local_rule";
}

public static class Subjects
{
    public const string User = "user";
    public static string Person(string who) => "person:" + MemoryText.NormalizeKey(who, 40);
    public static bool IsUser(string subject) => subject == User;
}

public sealed record ProfileEntry(string Key, string Value, string Source, DateTimeOffset UpdatedAt);

public sealed record MemoryFact(
    long Id,
    string Subject,
    string Key,
    string Value,
    string Category,
    string Source,
    string Status,
    double Confidence,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ExpiresAt);

public sealed record FactInput(
    string Subject,
    string Key,
    string Value,
    string Category,
    string Source,
    double Confidence = 1.0,
    DateTimeOffset? ExpiresAt = null);

public enum WriteOutcome { Created, Updated, Unchanged }

public sealed record FactWriteResult(WriteOutcome Outcome, long Id, IReadOnlyList<long> Superseded);

public sealed record ProfileWriteResult(WriteOutcome Outcome, string? PreviousValue);

public sealed record RecentTurn(string Role, string Text, DateTimeOffset At);

public static partial class MemoryText
{
    /// <summary>Keys that legitimately hold several values at once (no supersede on new value).</summary>
    public static readonly IReadOnlySet<string> MultiValuedKeys = new HashSet<string>
    {
        "interest", "interests", "hobby", "hobbies", "like", "likes", "dislike", "dislikes", "goal", "goals",
        "note", "notes", "friend", "friends", "skill", "skills", "favorite_thing", "project", "projects",
    };

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[^a-z0-9_]")]
    private static partial Regex NonKeyChars();

    public static string NormalizeValue(string value) =>
        Whitespace().Replace(value.Trim().ToLowerInvariant(), " ").TrimEnd('.', '!', '?', ',', ';');

    public static string NormalizeKey(string key, int maxLength = 40)
    {
        var k = NonKeyChars().Replace(Whitespace().Replace(key.Trim().ToLowerInvariant(), "_").Replace('-', '_'), "");
        while (k.Contains("__", StringComparison.Ordinal)) k = k.Replace("__", "_", StringComparison.Ordinal);
        k = k.Trim('_');
        return k.Length > maxLength ? k[..maxLength] : k;
    }

    /// <summary>Single-line, bounded, delimiter-safe text for injection into prompts as data.</summary>
    public static string ForPrompt(string value, int maxLength = 120)
    {
        var v = Whitespace().Replace(value, " ").Replace('<', '(').Replace('>', ')').Replace("\"", "'").Trim();
        return v.Length > maxLength ? v[..maxLength] + "…" : v;
    }

    public static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeValue(value))))[..24];

    public static int EstimateTokens(string text) => (text.Length + 3) / 4;
}
