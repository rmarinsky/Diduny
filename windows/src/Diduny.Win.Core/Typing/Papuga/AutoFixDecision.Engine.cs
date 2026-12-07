using Diduny.Win.Core.Typing.Papuga.Spelling;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: SpellingTypoGuardAssessment (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixDecision+Engine.swift)
public sealed record SpellingTypoGuardAssessment(bool ShouldSuppressAutoReplace, string? Suggestion, int? EditDistance);

// Port of: LayoutReplacementGate (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixDecision+Engine.swift)
/// <summary>What to do with a layout candidate once the dictionary has had its say.</summary>
public enum LayoutReplacementGate
{
    /// <summary>The target is dictionary-attested. Continue to scoring.</summary>
    Allow,

    /// <summary>Plausible, but nothing can verify it: suggest, never silently mutate.</summary>
    RequireProposal,

    /// <summary>A dictionary says the target is not a word. Fail closed.</summary>
    Suppress,
}

// Port of: extension AutoFixDecision (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixDecision+Engine.swift).
// Windows: NSSpellChecker becomes <see cref="SystemSpelling"/> (the host sets S1's checker); TIS language lookup becomes
// the LANGID of the layout id.
public static partial class AutoFixDecision
{
    /// <summary>Languages <see cref="LanguageHintForLayoutId"/> can name.</summary>
    public static readonly IReadOnlyList<string> SupportedSpellingLanguages = ["uk", "ru", "pl", "de", "fr", "es", "it", "tr", "ar", "he", "en"];

    private static readonly HashSet<string> CommonEnglishPhraseWords =
    [
        "a", "an", "and", "are", "as", "at", "be", "but", "can", "do",
        "for", "from", "have", "i", "if", "in", "is", "it", "my", "not",
        "of", "on", "or", "our", "that", "the", "this", "to", "we", "what",
        "when", "with", "you", "your",
    ];

    private static readonly char[] SpellcheckEdgePunctuation = ['.', ',', ';', ':', '!', '?', '(', ')', '[', ']', '{', '}', '<', '>', '"', '\'', '`', '“', '”', '‘', '’'];

    /// <summary>Primary language id (LANGID low 10 bits) → ISO 639-1, for <see cref="LanguageHintForLayoutId"/>.</summary>
    private static readonly Dictionary<int, string> PrimaryLanguages = new()
    {
        [0x01] = "ar",
        [0x05] = "cs",
        [0x06] = "da",
        [0x07] = "de",
        [0x08] = "el",
        [0x09] = "en",
        [0x0A] = "es",
        [0x0B] = "fi",
        [0x0C] = "fr",
        [0x0D] = "he",
        [0x0E] = "hu",
        [0x10] = "it",
        [0x11] = "ja",
        [0x12] = "ko",
        [0x13] = "nl",
        [0x14] = "nb",
        [0x15] = "pl",
        [0x16] = "pt",
        [0x18] = "ro",
        [0x19] = "ru",
        [0x1A] = "hr",
        [0x1B] = "sk",
        [0x1D] = "sv",
        [0x1F] = "tr",
        [0x22] = "uk",
        [0x23] = "be",
        [0x24] = "sl",
        [0x25] = "et",
        [0x26] = "lv",
        [0x27] = "lt",
        [0x37] = "ka",
        [0x3F] = "kk",
        [0x02] = "bg",
        [0x04] = "zh",
    };

    private static (string Word, string Language, bool Result)? lastSpellCheck;

    /// <summary>
    /// The system spelling authority (Mac <c>NSSpellChecker.shared</c>): the default of <see cref="IsCorrectlySpelled"/>
    /// and of the typo guard's suggestions. The host sets S1's HybridSpellChecker. Null: every word reads misspelled
    /// and has no guesses (no automatic suppression from an absent dictionary).
    /// </summary>
    public static ISpellCheckingClient? SystemSpelling { get; set; } = HunspellSpellChecker.Shared;

    /// <summary>Preserves fail-closed for a rejected target while a word-like target in a language without a
    /// dictionary becomes a proposal.</summary>
    public static LayoutReplacementGate LayoutReplacementGateFor(MappedSpellingStatus mappedSpellingStatus, bool candidateIsWordLike) =>
        mappedSpellingStatus switch
        {
            MappedSpellingStatus.Correct => LayoutReplacementGate.Allow,
            MappedSpellingStatus.Misspelled => LayoutReplacementGate.Suppress,
            _ => candidateIsWordLike ? LayoutReplacementGate.RequireProposal : LayoutReplacementGate.Suppress,
        };

    public static bool ShouldSuppressLayoutReplacement(MappedSpellingStatus mappedSpellingStatus, bool candidateIsWordLike = false) =>
        LayoutReplacementGateFor(mappedSpellingStatus, candidateIsWordLike) == LayoutReplacementGate.Suppress;

    public static string? CompoundLayoutSpellingSuggestion(
        string mapped,
        string targetLanguage,
        Func<string, string, bool> isMisspelled,
        Func<string, string, IReadOnlyList<string>> guesses)
    {
        if (!isMisspelled(mapped, targetLanguage))
        {
            return null;
        }

        foreach (var suggestion in guesses(mapped, targetLanguage).Take(3))
        {
            var trimmed = suggestion.Trim();
            if (trimmed.Length != 0
                && !Graphemes.Of(trimmed).Any(Graphemes.IsWhitespace)
                && !Graphemes.EqualsIgnoringCase(trimmed, mapped)
                && WordPlausibility.IsWordLike(trimmed))
            {
                return trimmed;
            }
        }

        return null;
    }

    /// <summary>How long after a replacement a delete still reads as taking it back.</summary>
    public static bool IsImplicitUndoWindow(double elapsed) => elapsed is >= 0 and <= 6;

    public static bool ShouldBypassLayoutIncidentGrace(double scoreCandidate, bool hasVerifiedLayoutWord = false) =>
        hasVerifiedLayoutWord || scoreCandidate >= 0.995;

    public static bool ShouldSuggestPhraseLayoutMistake(string original, string candidate, string targetLanguage, double scoreCandidate)
    {
        var originalWords = Words(original);
        var candidateWords = Words(candidate).Select(w => w.ToLowerInvariant()).ToList();
        if (!string.Equals(targetLanguage, "en", StringComparison.OrdinalIgnoreCase)
            || originalWords.Count < 3
            || candidateWords.Count < 3
            || scoreCandidate < 0.70
            || !IsCrossScriptConversion(original, candidate)
            || !ContainsCyrillicLetter(original)
            || !ContainsLatinLetter(candidate))
        {
            return false;
        }

        var commonHits = candidateWords.Count(CommonEnglishPhraseWords.Contains);
        var hasMeaningfulWord = candidateWords.Any(w => Graphemes.Count(w) >= 5);
        return commonHits >= 2 && hasMeaningfulWord;
    }

    public static bool ShouldSuggestSingleTokenLayoutMistake(string original, string candidate, string targetLanguage, double scoreCandidate)
    {
        if (Graphemes.Count(original) < 3
            || Graphemes.Count(candidate) < 3
            || scoreCandidate < 0.64
            || !IsCrossScriptConversion(original, candidate))
        {
            return false;
        }

        var normalizedLanguage = targetLanguage.ToLowerInvariant();
        if (normalizedLanguage is "uk" or "ru")
        {
            return ContainsCyrillicLetter(candidate) && !ContainsLatinLetter(candidate);
        }

        return ContainsLatinLetter(candidate) && !ContainsCyrillicLetter(candidate);
    }

    public static bool ShouldSuppressPhraseAutoReplace(
        string original,
        string candidate,
        string sourceLanguage,
        string targetLanguage,
        IReadOnlyList<string> allowlist,
        Func<string, string, bool>? isKnownCorrect = null)
    {
        var source = sourceLanguage.ToLowerInvariant();
        var target = targetLanguage.ToLowerInvariant();
        if (source != "en" || target is not ("uk" or "ru") || !IsCrossScriptConversion(original, candidate))
        {
            return false;
        }

        var originalWords = Words(original);
        if (originalWords.Count < 3)
        {
            return false;
        }

        var spellcheck = isKnownCorrect ?? IsCorrectlySpelled;
        return originalWords.All(word =>
            IsInAllowlist(word, allowlist)
            || ProtectedLexiconStore.Shared.IsProtectedSource(word)
            || AutoFixTokenClassifier.IsIntentionalMixedLanguageToken(word)
            || spellcheck(word, source));
    }

    /// <summary>
    /// Only whitespace keys end a word: Space (0x39), Enter (0x1C, numpad 0xE01C) and Tab (0x0F) by Windows scan code
    /// (Mac: kVK_Space, kVK_Return, kVK_Tab). Punctuation is layout-dependent and never a boundary.
    /// </summary>
    public static bool IsWordBoundary(ushort keyCode, string typedString) => keyCode is 0x39 or 0x1C or 0xE01C or 0x0F;

    /// <summary>No cache to clear on Windows (the language is computed from the id); kept for the call sites.</summary>
    public static void InvalidateLanguageHints()
    {
    }

    /// <summary>
    /// The language of a layout id: a KLID ("00020422") or an HKL as hex ("FFFFFFFFF0020422"); the LANGID is the low
    /// word. "" when unknown (Mac: first <c>kTISPropertyInputSourceLanguages</c> entry, region stripped).
    /// </summary>
    public static string LanguageHintForLayoutId(string layoutId)
    {
        if (!ulong.TryParse(layoutId, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            return string.Empty;
        }

        var primary = (int)(value & 0x3FF);
        return PrimaryLanguages.TryGetValue(primary, out var code) ? code : string.Empty;
    }

    /// <summary>True when the word is in the system spelling dictionary for the language (<see cref="SystemSpelling"/>).
    /// 1-entry memo for the repeated identical query at a word boundary.</summary>
    public static bool IsCorrectlySpelled(string word, string language)
    {
        if (lastSpellCheck is { } memo && memo.Word == word && memo.Language == language)
        {
            return memo.Result;
        }

        var result = SystemSpelling is { } checker && !checker.IsMisspelled(word, language);
        lastSpellCheck = (word, language, result);
        return result;
    }

    /// <summary>Prevents layout auto-fix from punishing normal spelling mistakes (<c>fster</c> → <c>faster</c>).</summary>
    public static SpellingTypoGuardAssessment SpellingTypoGuardAssessmentFor(
        string original,
        string candidate,
        string language,
        int minWordLength = 4,
        int maxEditDistance = 1,
        Func<string, string, bool>? isKnownCorrect = null,
        Func<string, string, IReadOnlyList<string>>? suggestions = null)
    {
        var word = NormalizedSpellcheckToken(original);
        var spellcheck = isKnownCorrect ?? IsCorrectlySpelled;
        if (Graphemes.Count(word) < minWordLength
            || maxEditDistance < 0
            || !ScriptMatches(language, word)
            || !IsCrossScriptConversion(word, candidate)
            || spellcheck(word, language))
        {
            return new SpellingTypoGuardAssessment(false, null, null);
        }

        var guesses = (suggestions ?? SpellingSuggestions)(word, language);
        (string Suggestion, int Distance)? best = null;
        foreach (var suggestion in guesses.Take(8))
        {
            var distance = SpellingEditDistance(word.ToLowerInvariant(), suggestion.ToLowerInvariant());
            if (best is null || distance < best.Value.Distance)
            {
                best = (suggestion, distance);
            }
        }

        if (best is not { } found || found.Distance > maxEditDistance)
        {
            return new SpellingTypoGuardAssessment(false, best?.Suggestion, best?.Distance);
        }

        return new SpellingTypoGuardAssessment(true, found.Suggestion, found.Distance);
    }

    private static IReadOnlyList<string> SpellingSuggestions(string word, string language) =>
        SystemSpelling?.Guesses(word, language) ?? [];

    private static string NormalizedSpellcheckToken(string token) => token.Trim().Trim(SpellcheckEdgePunctuation);

    /// <summary>Swift <c>text.split { !$0.isLetter }</c>.</summary>
    private static List<string> Words(string text)
    {
        var words = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (var element in Graphemes.Of(text))
        {
            if (Graphemes.IsLetter(element))
            {
                current.Append(element);
            }
            else if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return words;
    }

    private static bool ScriptMatches(string language, string word)
    {
        var hasLatin = ContainsLatinLetter(word);
        var hasCyrillic = ContainsCyrillicLetter(word);
        return language.ToLowerInvariant() is "uk" or "ru" ? hasCyrillic && !hasLatin : hasLatin && !hasCyrillic;
    }
}
