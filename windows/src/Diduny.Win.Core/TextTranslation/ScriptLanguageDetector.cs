namespace Diduny.Win.Core.TextTranslation;

// Port of: TextTranslationViewModel.detectLanguageCode (Diduny/Features/TextTranslation/TextTranslationView.swift).
// The Mac uses NLLanguageRecognizer; Windows has no equal built-in, so spec 02 section 3.3 gives this rule.
/// <summary>
/// A small script-based detector for the Translate window: it counts letters per script, then letters unique to one
/// language of that script. Cyrillic: uk (іїєґ), ru (ыэъё), be (ў), sr (ђћџљњј). Latin: pl (ąćęłńśźż), de (äöüß),
/// es (ñ), cs (ěřů), tr (ğış); plain ASCII Latin is en. Greek, Hebrew, Thai, Hangul, Kana and Han map to their one
/// cloud language. A tie, no letters or an unknown script give null ("Unknown").
/// OPEN-QUESTION (spec 02 section 3.3): CLD3 through a native DLL would match the Mac better; this rule until Roman decides.
/// </summary>
public static class ScriptLanguageDetector
{
    private static readonly (string Code, string Letters)[] CyrillicUnique =
    [
        ("uk", "іїєґ"),
        ("ru", "ыэъё"),
        ("be", "ў"),
        ("sr", "ђћџљњј"),
    ];

    private static readonly (string Code, string Letters)[] LatinUnique =
    [
        ("pl", "ąćęłńśźż"),
        ("de", "äöüß"),
        ("es", "ñ"),
        ("cs", "ěřů"),
        ("tr", "ğış"),
    ];

    private enum Script
    {
        Other,
        Latin,
        Cyrillic,
        Greek,
        Hebrew,
        Thai,
        Hangul,
        Kana,
        Han,
    }

    /// <summary>The cloud language code of <paramref name="text"/>, or null when it is not known.</summary>
    public static string? Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var counts = new Dictionary<Script, int>();
        foreach (var c in text)
        {
            if (char.IsLetter(c) && ScriptOf(c) is var script and not Script.Other)
            {
                counts[script] = counts.GetValueOrDefault(script) + 1;
            }
        }

        if (counts.Count == 0)
        {
            return null;
        }

        // Kana marks Japanese even when Han letters outnumber it.
        if (counts.ContainsKey(Script.Kana))
        {
            return "ja";
        }

        var top = counts.MaxBy(p => p.Value);
        if (counts.Count(p => p.Value == top.Value) > 1)
        {
            return null;
        }

        var lower = text.ToLowerInvariant();
        return top.Key switch
        {
            Script.Cyrillic => ByUniqueLetters(lower, CyrillicUnique, fallback: null),
            Script.Latin => ByUniqueLetters(lower, LatinUnique, fallback: lower.Any(c => char.IsLetter(c) && c > '\u007F') ? null : "en"),
            Script.Greek => "el",
            Script.Hebrew => "he",
            Script.Thai => "th",
            Script.Hangul => "ko",
            Script.Han => "zh",
            _ => null,
        };
    }

    private static string? ByUniqueLetters(string lower, (string Code, string Letters)[] table, string? fallback)
    {
        var scores = table.Select(e => (e.Code, Score: lower.Count(e.Letters.Contains))).Where(s => s.Score > 0).ToList();
        if (scores.Count == 0)
        {
            return fallback;
        }

        var best = scores.Max(s => s.Score);
        var leaders = scores.Where(s => s.Score == best).ToList();
        return leaders.Count == 1 ? leaders[0].Code : null;
    }

    private static Script ScriptOf(char c) => c switch
    {
        (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= 'À' and <= 'ɏ') or (>= 'Ḁ' and <= 'ỿ') => Script.Latin,
        >= 'Ѐ' and <= 'ԯ' => Script.Cyrillic,
        >= 'Ͱ' and <= 'Ͽ' => Script.Greek,
        >= '֐' and <= '׿' => Script.Hebrew,
        >= '฀' and <= '๿' => Script.Thai,
        (>= '가' and <= '힯') or (>= 'ᄀ' and <= 'ᇿ') or (>= '㄰' and <= '㆏') => Script.Hangul,
        (>= '぀' and <= 'ヿ') or (>= 'ㇰ' and <= 'ㇿ') => Script.Kana,
        (>= '一' and <= '鿿') or (>= '㐀' and <= '䶿') => Script.Han,
        _ => Script.Other,
    };
}
