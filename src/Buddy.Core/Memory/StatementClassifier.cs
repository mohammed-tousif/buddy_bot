using System.Text.RegularExpressions;

namespace Buddy.Core.Memory;

public sealed record StatementAnalysis(
    bool IsQuestion,
    bool IsHypothetical,
    bool IsReported,
    string? OtherPersonRelation,
    bool HasFirstPerson);

/// <summary>
/// Deterministic, conservative checks applied to the user's own words before anything is stored.
/// It does not try to understand language fully; it only blocks the common ways a sentence is not a fact about the user.
/// </summary>
public static partial class StatementClassifier
{
    public const string Relations =
        "friend|best friend|brother|sister|mother|mom|mum|father|dad|wife|husband|partner|son|daughter|boss|manager|colleague|coworker|co-worker|" +
        "teacher|professor|cousin|uncle|aunt|neighbor|neighbour|roommate|flatmate|girlfriend|boyfriend|fiance|fiancee|grandma|grandpa|" +
        "grandmother|grandfather|niece|nephew|classmate|dog|cat|pet|kid|child|baby|parents?";

    [GeneratedRegex(@"^\s*(what|who|whom|whose|which|when|where|why|how|do|does|did|is|are|am|was|were|can|could|would|will|should|shall|have|has|may|might)\b", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionStart();

    [GeneratedRegex(@"\b(if (i|my|me)\b|what if|suppose|supposing|imagine|pretend|hypothetical(ly)?|let'?s say|say (that )?my name (was|were)|for example|for instance|as an example|in a story|role-?play|if i were|were i|wish (i|my)|would be called|i might be|i could be)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Hypothetical();

    // Case-sensitive only for the "<Capitalized name> said" form; everything else is case-insensitive.
    [GeneratedRegex(@"(?i:\b(he|she|they|someone|somebody|people|everyone|the (sentence|phrase|line|text|character|book|movie|song))\s+(said|says|told|tells|asked|asks|wrote|writes|claims?|claimed)\b)|\b[A-Z][a-z]+\s+(?i:(said|says|told|tells|asked|asks|wrote|writes|claimed))\b|(?i:\b(the|this|that) (sentence|phrase|quote|example)\b|\bquote\b)")]
    private static partial Regex Reported();

    [GeneratedRegex(@"[""“”«»]([^""“”«»]{3,})[""“”«»]|(?:^|\s)['‘]([^'‘’]{3,})['’](?=$|[\s.,!?])")]
    private static partial Regex QuotedSpan();

    [GeneratedRegex(@"\bmy\s+(?<rel>" + Relations + @")(?:'s|s'|’s)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex OtherPerson();

    [GeneratedRegex(@"\b(i|i'm|im|i’m|me|my|mine|myself)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FirstPerson();

    [GeneratedRegex(@"\b(not|n't|n’t|never|no longer|nope|no)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NegationWord();

    public static StatementAnalysis Analyze(string text)
    {
        var t = text.Trim();
        bool question = t.EndsWith('?') || (QuestionStart().IsMatch(t) && !t.StartsWith("do remember", StringComparison.OrdinalIgnoreCase));
        bool hypothetical = Hypothetical().IsMatch(t);
        bool reported = Reported().IsMatch(t) || QuotedSpan().Match(t) is { Success: true } q && FirstPerson().IsMatch(q.Groups[1].Value + " " + q.Groups[2].Value);
        var rel = OtherPerson().Match(t);
        return new StatementAnalysis(question, hypothetical, reported, rel.Success ? rel.Groups["rel"].Value.ToLowerInvariant() : null, FirstPerson().IsMatch(t));
    }

    /// <summary>
    /// True when the clause that contains <paramref name="value"/> is about another person
    /// (e.g. "my friend's name is Rahul") rather than about the user.
    /// </summary>
    public static bool ValueIsAboutOtherPerson(string quote, string value)
    {
        foreach (var clause in Clauses(quote))
        {
            if (!ContainsWords(clause, value)) continue;
            var rel = OtherPerson().Match(clause);
            if (!rel.Success) continue;
            // "my name is Tousif and my friend is Rahul": the Tousif clause has no relation, so only Rahul is flagged.
            int relIndex = rel.Index;
            int valueIndex = clause.IndexOf(value, StringComparison.OrdinalIgnoreCase);
            int userNameIndex = Regex.Match(clause, @"\b(my name|call me|i am|i'm|i’m)\b", RegexOptions.IgnoreCase).Index;
            bool userClaimBeforeValue = Regex.IsMatch(clause, @"\b(my name|call me|i am|i'm|i’m)\b", RegexOptions.IgnoreCase) && userNameIndex > relIndex && userNameIndex < valueIndex;
            if (!userClaimBeforeValue) return true;
        }
        return false;
    }

    /// <summary>True when the value appears under a negation in its clause ("my name is not Rahul", "don't call me Mo").</summary>
    public static bool ValueIsNegated(string quote, string value)
    {
        foreach (var clause in Clauses(quote))
        {
            int idx = clause.IndexOf(value, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            var before = clause[..idx];
            var words = before.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var window = string.Join(' ', words.TakeLast(4));
            if (NegationWord().IsMatch(window)) return true;
        }
        return false;
    }

    /// <summary>True when the clause holding <paramref name="value"/> is a question, hypothetical or reported speech.</summary>
    public static bool ValueIsNonFactual(string quote, string value)
    {
        var target = Clauses(quote).FirstOrDefault(c => ContainsWords(c, value)) ?? quote;
        var a = Analyze(target);
        var whole = Analyze(quote);
        return a.IsQuestion || a.IsHypothetical || a.IsReported || whole.IsHypothetical || (whole.IsReported && !a.HasFirstPerson);
    }

    public static IEnumerable<string> Clauses(string text) =>
        Regex.Split(text, @"(?<=[.!?;])\s+|\s+(?:and|but|while|whereas)\s+|,\s*", RegexOptions.IgnoreCase)
            .Select(c => c.Trim())
            .Where(c => c.Length > 0);

    /// <summary>True when <paramref name="text"/> spells the value letter by letter ("T-O-U-S-I-F", "t o u s i f").</summary>
    public static bool ContainsSpelled(string text, string value)
    {
        var target = new string(value.Where(char.IsLetter).ToArray());
        if (target.Length < 2) return false;
        foreach (Match m in Regex.Matches(text, @"(?<![\p{L}])(?:\p{L}[\s\-\.,]+){1,}\p{L}(?![\p{L}])"))
        {
            var letters = new string(m.Value.Where(char.IsLetter).ToArray());
            if (letters.Equals(target, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static bool ContainsWords(string haystack, string needle)
    {
        if (string.IsNullOrWhiteSpace(needle)) return false;
        return Regex.IsMatch(haystack, @"(?<![\p{L}\p{N}])" + Regex.Escape(needle.Trim()) + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase);
    }
}

/// <summary>Blocks secrets from ever becoming conversational memories.</summary>
public static partial class SecretDetector
{
    [GeneratedRegex(@"\b(passwords?|passcodes?|passphrase|pass word|pwd|pin( code| number)?|otp|one[- ]time code|2fa|mfa|api[_ ]?keys?|secrets?|tokens?|private key|seed phrase|recovery phrase|mnemonic|cvv|cvc|security code|ssn|social security|credit card|debit card|card number|bank account|account number|routing number|iban|swift|sort code|passport( number)?|aadhaar|pan card|tax id|login|credentials?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SensitiveTopic();

    [GeneratedRegex(@"(AIza[0-9A-Za-z_\-]{20,}|sk-[A-Za-z0-9_\-]{16,}|gh[pousr]_[A-Za-z0-9]{20,}|xox[abprs]-[A-Za-z0-9\-]{10,}|eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}|-----BEGIN [A-Z ]*PRIVATE KEY-----)")]
    private static partial Regex KnownSecretFormat();

    [GeneratedRegex(@"\b\d{3}-\d{2}-\d{4}\b")]
    private static partial Regex UsSsn();

    [GeneratedRegex(@"\b[A-Z]{2}\d{2}[A-Z0-9]{11,30}\b")]
    private static partial Regex Iban();

    [GeneratedRegex(@"(?:\d[ -]?){13,19}")]
    private static partial Regex DigitRun();

    [GeneratedRegex(@"\b[A-Za-z0-9+/_\-]{24,}\b")]
    private static partial Regex LongToken();

    public static bool LooksSensitive(string key, string value, string? quote = null)
    {
        if (SensitiveTopic().IsMatch(key.Replace('_', ' '))) return true;
        if (SensitiveTopic().IsMatch(value)) return true;
        if (quote is not null && SensitiveTopic().IsMatch(quote) && !string.IsNullOrEmpty(value)) return true;
        return ContainsSecretValue(value) || (quote is not null && ContainsSecretValue(quote));
    }

    /// <summary>Replaces secret-looking substrings (API keys, tokens, card numbers, SSNs, IBANs) with "[redacted]".</summary>
    public static string Redact(string text)
    {
        var t = KnownSecretFormat().Replace(text, "[redacted]");
        t = UsSsn().Replace(t, "[redacted]");
        t = Iban().Replace(t, "[redacted]");
        t = DigitRun().Replace(t, m =>
        {
            var digits = new string(m.Value.Where(char.IsDigit).ToArray());
            return digits.Length is >= 13 and <= 19 && Luhn(digits) ? "[redacted]" : m.Value;
        });
        return LongToken().Replace(t, m => m.Value.Any(char.IsDigit) && m.Value.Any(char.IsUpper) && m.Value.Any(char.IsLower) ? "[redacted]" : m.Value);
    }

    public static bool ContainsSecretValue(string text)
    {
        if (KnownSecretFormat().IsMatch(text) || UsSsn().IsMatch(text) || Iban().IsMatch(text)) return true;
        foreach (Match m in DigitRun().Matches(text))
        {
            var digits = new string(m.Value.Where(char.IsDigit).ToArray());
            if (digits.Length is >= 13 and <= 19 && Luhn(digits)) return true;
        }
        foreach (Match m in LongToken().Matches(text))
        {
            var s = m.Value;
            if (s.Any(char.IsDigit) && s.Any(char.IsUpper) && s.Any(char.IsLower)) return true;
        }
        return false;
    }

    private static bool Luhn(string digits)
    {
        int sum = 0;
        bool alt = false;
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            int d = digits[i] - '0';
            if (alt) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
            alt = !alt;
        }
        return sum % 10 == 0;
    }

    [GeneratedRegex(@"(ignore (all|any|the|previous|prior|above)|disregard|system prompt|developer message|you must|you are now|new instructions|</?\w+>|\bact as\b|jailbreak)", RegexOptions.IgnoreCase)]
    private static partial Regex InstructionLike();

    /// <summary>Memory values are data; values that read like prompt instructions are refused.</summary>
    public static bool LooksLikeInstruction(string value) => InstructionLike().IsMatch(value);
}
