using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Memory;

public abstract record LocalIntent;
public sealed record AskNameIntent : LocalIntent;
public sealed record AskMemoriesIntent : LocalIntent;
public sealed record SetNameIntent(string Name) : LocalIntent;
public sealed record SetPreferredNameIntent(string Name) : LocalIntent;
public sealed record SetResponseLengthIntent(string Length) : LocalIntent;
public sealed record RememberNoteIntent(string Note) : LocalIntent;
public sealed record ForgetNameIntent : LocalIntent;
public sealed record ForgetTopicIntent(string Topic) : LocalIntent;
public sealed record ClearAllIntent : LocalIntent;

/// <summary>
/// Narrow, high-precision rules for memory commands. Used for offline answers, simulated mode, and as a fallback
/// extractor when the model did not call a memory tool for a turn. Anything ambiguous returns null.
/// </summary>
public static partial class LocalMemoryCommands
{
    private const string NamePattern = @"(?<n>[\p{L}][\p{L}'’\-\.]*(?:\s+[\p{L}][\p{L}'’\-\.]*){0,2})";

    private static readonly HashSet<string> NotNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "back", "later", "tomorrow", "tonight", "today", "when", "whenever", "if", "at", "on", "in", "a", "an", "the", "maybe",
        "sometime", "anytime", "soon", "now", "again", "crazy", "old", "please", "up", "out", "once", "after", "before", "about",
        "ok", "okay", "sir", "madam", "whatever", "anything", "something", "nothing", "not", "never", "by", "what", "who",
        "spelled", "spelt",
    };

    private static readonly HashSet<string> NameTrailers = new(StringComparer.OrdinalIgnoreCase)
    {
        "and", "but", "from", "now", "please", "instead", "actually", "by", "thanks", "thank", "ok", "okay", "so", "because",
        "though", "too", "then", "if", "not", "anymore", "going", "forward", "on",
    };

    [GeneratedRegex(@"\b(what(?:'s|’s| is)\s+my\s+name|do you (?:know|remember) (?:my name|who i am)|who am i|what do you call me|what should you call me|how should you address me)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AskName();

    [GeneratedRegex(@"\b(what do you (?:know|remember) about me|what have you remembered|what do you remember|what have you saved|what do you have saved)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AskMemories();

    [GeneratedRegex(@"\b(?:clear|delete|erase|wipe|forget|remove)\s+(?:all|everything)\b(?:\s+(?:of\s+)?(?:my|your|the)?\s*(?:memories|memory|you know|you remember|about me|i told you|saved))?", RegexOptions.IgnoreCase)]
    private static partial Regex ClearAll();

    [GeneratedRegex(@"\bforget\s+(?:my|the user's)\s+name\b", RegexOptions.IgnoreCase)]
    private static partial Regex ForgetName();

    [GeneratedRegex(@"\bforget\s+(?:what i (?:told|said to) you about|everything (?:i told you )?about|anything about|about|that i (?:told you about|mentioned))\s+(?<t>[^.!?]{2,60})", RegexOptions.IgnoreCase)]
    private static partial Regex ForgetTopic();

    [GeneratedRegex(@"\b(?:my name(?:'s|’s| is)|i(?:'m|’m| am) called|the name(?:'s|’s| is))\s+" + NamePattern, RegexOptions.IgnoreCase)]
    private static partial Regex SetName();

    [GeneratedRegex(@"\b(?:(?:please|just|you can|you may|you should|from now on,?)\s+)?call me\s+" + NamePattern + @"|\bi(?:'d|’d| would)? prefer (?:to be called|you call me|being called|you to call me)\s+" + NamePattern + @"|\baddress me as\s+" + NamePattern, RegexOptions.IgnoreCase)]
    private static partial Regex SetPreferred();

    [GeneratedRegex(@"\b(?:i (?:prefer|like|want|would like|'d like)|give me|keep (?:your |the )?(?:answers|responses|replies)|use)\s+(?<l>short|shorter|brief|briefer|concise|quick|long|longer|detailed|in-depth|medium)\b(?:\s+(?:answers|responses|replies))?", RegexOptions.IgnoreCase)]
    private static partial Regex ResponseLength();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:remember|note|keep in mind)\s+(?:that\s+)?(?<x>.{3,200}?)[.!]?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Remember();

    public static LocalIntent? Parse(string utterance)
    {
        var text = utterance.Trim();
        if (text.Length == 0 || text.Length > 400) return null;

        if (AskName().IsMatch(text)) return new AskNameIntent();
        if (AskMemories().IsMatch(text)) return new AskMemoriesIntent();
        if (ClearAll().IsMatch(text) && !StatementClassifier.Analyze(text).IsHypothetical) return new ClearAllIntent();
        if (ForgetName().IsMatch(text)) return new ForgetNameIntent();
        if (ForgetTopic().Match(text) is { Success: true } ft)
        {
            var topic = Regex.Replace(ft.Groups["t"].Value.Trim(), @"^(my|the|our)\s+", "", RegexOptions.IgnoreCase).Trim();
            if (topic.Length >= 2) return new ForgetTopicIntent(topic);
        }

        var analysis = StatementClassifier.Analyze(text);
        if (analysis.IsQuestion || analysis.IsHypothetical || analysis.IsReported) return null;

        if (Remember().Match(text) is { Success: true } rm)
        {
            var inner = rm.Groups["x"].Value.Trim();
            var nested = ParseStatement(inner);
            if (nested is not null) return nested;
            if (SecretDetector.LooksSensitive("note", inner, inner) || SecretDetector.LooksLikeInstruction(inner)) return null;
            return new RememberNoteIntent(inner);
        }
        return ParseStatement(text);
    }

    [GeneratedRegex(@"\b(?<which>my name|my preferred name|you should call me|call me)(?: is| it's| is spelled| it is)?\s+spel(?:led|t)\s+(?<s>(?:\p{L}[\s\-\.,]+){1,}\p{L})(?![\p{L}])", RegexOptions.IgnoreCase)]
    private static partial Regex Spelled();

    private static LocalIntent? ParseStatement(string text)
    {
        // "My name is spelled T-O-U-S-I-F": the reliable way to fix a speech-recognition spelling.
        if (Spelled().Match(text) is { Success: true } sp)
        {
            var letters = new string(sp.Groups["s"].Value.Where(char.IsLetter).ToArray());
            var spelledName = ToDisplayCase(letters.ToLowerInvariant());
            return sp.Groups["which"].Value.Contains("call", StringComparison.OrdinalIgnoreCase) || sp.Groups["which"].Value.Contains("preferred", StringComparison.OrdinalIgnoreCase)
                ? new SetPreferredNameIntent(spelledName)
                : new SetNameIntent(spelledName);
        }
        if (SetPreferred().Match(text) is { Success: true } pm && CleanName(FirstGroup(pm, "n"), text) is { } preferred)
            return new SetPreferredNameIntent(preferred);
        if (SetName().Match(text) is { Success: true } nm && CleanName(nm.Groups["n"].Value, text) is { } name)
            return new SetNameIntent(name);
        if (ResponseLength().Match(text) is { Success: true } rl)
            return new SetResponseLengthIntent(NormalizeLength(rl.Groups["l"].Value));
        return null;
    }

    private static string FirstGroup(Match m, string name)
    {
        foreach (Group g in m.Groups)
            if (g.Name == name && g.Success) return g.Value;
        return "";
    }

    /// <summary>Trims trailing filler and validates the candidate looks like a name used for the user.</summary>
    private static string? CleanName(string raw, string fullText)
    {
        var words = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        int cut = words.FindIndex(w => NameTrailers.Contains(w.Trim('.', ',', '!')));
        if (cut >= 0) words = words.Take(cut).ToList();
        words = words.Select(w => w.Trim('.', ',', '!', '?', '\'', '’')).Where(w => w.Length > 0).ToList();
        if (words.Count == 0 || NotNames.Contains(words[0])) return null;
        var candidate = string.Join(' ', words);
        if (!IsNameLike(candidate)) return null;
        if (StatementClassifier.ValueIsNegated(fullText, candidate) || StatementClassifier.ValueIsAboutOtherPerson(fullText, candidate)) return null;
        return ToDisplayCase(candidate);
    }

    public static bool IsNameLike(string value)
    {
        var v = value.Trim();
        if (v.Length is < 1 or > 60) return false;
        var words = v.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 4) return false;
        return words.All(w => w.All(c => char.IsLetter(c) || c is '\'' or '’' or '-' or '.')) && words.All(w => char.IsLetter(w[0]));
    }

    /// <summary>Capitalizes words that came in lower case (speech transcripts), keeping mixed-case input as typed.</summary>
    public static string ToDisplayCase(string value)
    {
        bool allUpper = value.Count(char.IsLetter) > 1 && value.Where(char.IsLetter).All(char.IsUpper);
        if (value.Any(char.IsUpper) && !allUpper) return value;
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value.ToLowerInvariant());
    }

    public static string NormalizeLength(string raw) => raw.ToLowerInvariant() switch
    {
        "short" or "shorter" or "brief" or "briefer" or "concise" or "quick" => "short",
        "long" or "longer" or "detailed" or "in-depth" => "long",
        "medium" => "medium",
        var other => other,
    };
}
