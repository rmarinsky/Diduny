namespace Diduny.Win.Core.Languages;

// Spec 02 section 3.3 (Windows rule, proposed). The Mac uses NLLanguageRecognizer limited to the pair's two languages
// (InplaceTranslationService.direction, Diduny/Features/InplaceTranslation/InplaceTranslationService.swift); Windows has
// no built-in equal, so this counts letters per script and, for two languages in the same script, letters unique to each.
// OPEN-QUESTION spec 02 §3.3: the script rule is the proposed default; CLD3 through a native DLL is the alternative.
/// <summary>Picks which of two languages a text is in, from its letters. Never sees more than the text it is given.</summary>
public static class ScriptLanguageDetector
{
    private enum Script
    {
        Latin,
        Cyrillic,
        Other,
    }

    private static readonly HashSet<string> CyrillicLanguages = new(StringComparer.Ordinal) { "be", "bg", "kk", "mk", "ru", "sr", "uk" };

    private static readonly HashSet<string> NonLatinLanguages = new(StringComparer.Ordinal)
    {
        "ar", "bn", "el", "fa", "gu", "he", "hi", "ja", "kn", "ko", "ml", "mr", "pa", "ta", "te", "th", "ur", "zh",
    };

    /// <summary>Lowercase letters that mark a language against others in its script (spec 02 §3.3 lists uk, ru, pl, de).</summary>
    private static readonly Dictionary<string, string> MarkerLetters = new(StringComparer.Ordinal)
    {
        ["uk"] = "іїєґ",
        ["ru"] = "ыэъё",
        ["be"] = "ўіыэё",
        ["pl"] = "ąćęłńóśźż",
        ["de"] = "äöüß",
        ["fr"] = "àâæçèéêëîïôœùûÿ",
        ["es"] = "áéíñóúü¿¡",
        ["it"] = "àèéìíîòóùú",
        ["pt"] = "ãõáâàçéêíóôú",
        ["cs"] = "áčďéěíňóřšťúůýž",
    };

    /// <summary>
    /// <paramref name="languageA"/> or <paramref name="languageB"/> (normalized codes), or null when the letters do not
    /// decide (the caller then takes A as the source). Different scripts: the script with more letters wins. Same
    /// script: the language with more of its own marker letters wins; with no markers at all, a language that has no
    /// marker letters (English) wins over one that has them.
    /// </summary>
    public static string? Detect(string text, string languageA, string languageB)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(languageA);
        ArgumentNullException.ThrowIfNull(languageB);
        var scriptA = ScriptOf(languageA);
        var scriptB = ScriptOf(languageB);
        if (scriptA != scriptB)
        {
            int countA = 0, countB = 0;
            foreach (var c in text)
            {
                if (!char.IsLetter(c))
                {
                    continue;
                }

                var script = ScriptOfLetter(c);
                countA += script == scriptA ? 1 : 0;
                countB += script == scriptB ? 1 : 0;
            }

            return Winner(countA, countB, languageA, languageB);
        }

        var markersA = MarkerLetters.GetValueOrDefault(languageA, string.Empty);
        var markersB = MarkerLetters.GetValueOrDefault(languageB, string.Empty);
        int scoreA = 0, scoreB = 0;
        foreach (var c in text.ToLowerInvariant())
        {
            var inA = markersA.Contains(c, StringComparison.Ordinal);
            var inB = markersB.Contains(c, StringComparison.Ordinal);
            scoreA += inA && !inB ? 1 : 0;
            scoreB += inB && !inA ? 1 : 0;
        }

        if (scoreA == 0 && scoreB == 0)
        {
            // OPEN-QUESTION spec 02 §3.3: a refinement of "tie → source A", so an English text in a (pl, en) pair
            // goes to Polish. A text with no marker letters reads as the language that has none.
            if (markersA.Length == 0 && markersB.Length > 0)
            {
                return languageA;
            }

            if (markersB.Length == 0 && markersA.Length > 0)
            {
                return languageB;
            }
        }

        return Winner(scoreA, scoreB, languageA, languageB);
    }

    // Port of: InplaceTranslationService.direction(for:pair:) (Diduny/Features/InplaceTranslation/InplaceTranslationService.swift)
    /// <summary>Text in one pair language goes to the other; an undecided text goes from A to B.</summary>
    public static (string Source, string Target) Direction(string text, TranslationLanguagePair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        var source = Detect(text, pair.LanguageA, pair.LanguageB) ?? pair.LanguageA;
        return (source, pair.Opposite(source) ?? pair.LanguageB);
    }

    private static string? Winner(int a, int b, string languageA, string languageB) =>
        a > b ? languageA : b > a ? languageB : null;

    private static Script ScriptOf(string language) =>
        CyrillicLanguages.Contains(language) ? Script.Cyrillic : NonLatinLanguages.Contains(language) ? Script.Other : Script.Latin;

    private static Script ScriptOfLetter(char c) => c switch
    {
        (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= 'À' and <= 'ɏ') or (>= 'Ḁ' and <= 'ỿ') => Script.Latin,
        (>= 'Ѐ' and <= 'ԯ') => Script.Cyrillic,
        _ => Script.Other,
    };
}
