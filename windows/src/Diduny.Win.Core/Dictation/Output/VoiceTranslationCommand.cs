using System.Globalization;
using System.Text;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Dictation.Output;

// Port of: VoiceTranslationCommandPosition (Diduny/Core/Models/VoiceTranslationCommand.swift)
public enum VoiceTranslationCommandPosition
{
    StartAndEnd,
    EndOnly,

    /// <summary>The start and end, plus a command phrase between other words.</summary>
    Anywhere,
}

// Port of: VoiceTranslationCommandTargets (Diduny/Core/Models/VoiceTranslationCommand.swift)
public enum VoiceTranslationCommandTargets
{
    AnySupported,
    TranslationPairsOnly,
}

public enum VoiceTranslationCommandPlace
{
    Leading,
    Trailing,
    Middle,
}

// Port of: VoiceTranslationCommand (Diduny/Core/Models/VoiceTranslationCommand.swift)
/// <summary>
/// A spoken "translate into X" said as the first or last words of a dictation. Only the head and the tail of the text
/// are checked, except with <see cref="VoiceTranslationCommandPosition.Anywhere"/>: then a phrase that starts with a verb
/// ("translate into Polish") is also a command between other words, unless it follows "to" ("need to translate...").
/// </summary>
/// <param name="CommandText">The command words exactly as spoken.</param>
/// <param name="RemainingText">The dictation with the command words removed.</param>
public sealed record VoiceTranslationCommand(string TargetLanguage, string CommandText, string RemainingText, VoiceTranslationCommandPlace Position)
{
    private const int MaxCommandWords = 8;

    private static readonly HashSet<string> EnglishVerbs = NormalizedSet("translate", "return", "switch", "change", "convert", "put", "make", "turn", "write");

    private static readonly HashSet<string> EnglishFillers =
        [.. EnglishVerbs, .. NormalizedSet("it", "this", "that", "all", "everything", "back", "please", "now", "text")];

    private static readonly HashSet<string> MiddleVerbs =
    [
        .. EnglishVerbs,
        .. NormalizedSet("переклади", "перекладіть", "перекласти", "переведи", "перевести", "поверни", "поверніть", "повернути", "зроби", "зробіть", "напиши", "напишіть"),
    ];

    private static readonly HashSet<string> UkrainianFillers = NormalizedSet(
        "переклади", "перекладіть", "перекласти", "переклад", "переведи", "перевести", "поверни", "поверніть", "повернути", "зроби", "зробіть",
        "напиши", "напишіть", "це", "все", "усе", "текст", "назад", "мені", "будь", "ласка", "тепер", "а", "і", "й");

    private static readonly HashSet<string> ClosingWords = NormalizedSet("please", "language", "мовою", "мову", "мова", "будь", "ласка");

    public DictationOutput Output => DictationOutput.Translation(TargetLanguage);

    public static VoiceTranslationCommand? Detect(string text, VoiceTranslationCommandPosition position, IReadOnlySet<string> languages)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(languages);
        var words = Word.Split(text);
        if (words.Count == 0 || languages.Count == 0)
        {
            return null;
        }

        var trailing = LongestMatch(words, languages, trailing: true);
        var leading = position != VoiceTranslationCommandPosition.EndOnly ? LongestMatch(words, languages, trailing: false) : null;

        // The end wins when both match; both are removed from the text.
        if (trailing is { } end)
        {
            var remaining = text[..end.Start];
            if (leading is { } head && head.End <= end.Start)
            {
                remaining = DropLeadingCut(text[head.End..end.Start]);
            }

            return new VoiceTranslationCommand(end.Language, text[end.Start..end.End], DropTrailingCut(remaining), VoiceTranslationCommandPlace.Trailing);
        }

        if (leading is { } start)
        {
            return new VoiceTranslationCommand(start.Language, text[start.Start..start.End], DropLeadingCut(text[start.End..]).Trim(), VoiceTranslationCommandPlace.Leading);
        }

        if (position == VoiceTranslationCommandPosition.Anywhere && MiddleMatch(words, languages) is { } middle)
        {
            var before = text[..middle.Start].Trim();
            var after = DropLeadingCut(text[middle.End..]);
            return new VoiceTranslationCommand(
                middle.Language,
                text[middle.Start..middle.End],
                string.Join(' ', new[] { before, after }.Where(part => part.Length > 0)),
                VoiceTranslationCommandPlace.Middle);
        }

        return null;
    }

    /// <summary>Folds case and diacritics, and the typographic apostrophes, like the Swift <c>LanguageNames.normalized</c>.</summary>
    public static string Normalized(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        var builder = new StringBuilder(word.Length);
        foreach (var c in word.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC).Replace('’', '\'').Replace('ʼ', '\'');
    }

    /// <summary>Punctuation that joined the command to the dictation goes with it.</summary>
    private static string DropLeadingCut(string text)
    {
        var index = 0;
        while (index < text.Length && (char.IsWhiteSpace(text[index]) || char.IsPunctuation(text[index])))
        {
            index++;
        }

        return text[index..];
    }

    private static string DropTrailingCut(string text)
    {
        var end = text.Length;
        while (end > 0 && (char.IsWhiteSpace(text[end - 1]) || ",;:-–—".Contains(text[end - 1], StringComparison.Ordinal)))
        {
            end--;
        }

        return text[..end];
    }

    private static Match? LongestMatch(List<Word> words, IReadOnlySet<string> languages, bool trailing)
    {
        var count = Math.Min(MaxCommandWords, words.Count);

        // Longest first, so "translate it into Spanish" wins over "Spanish".
        for (var length = count; length >= 1; length--)
        {
            var window = trailing ? words.GetRange(words.Count - length, length) : words.GetRange(0, length);
            if (LanguageOfCommand(window.Select(w => w.Key).ToList()) is { } language && languages.Contains(language))
            {
                return new Match(language, window[0].Start, window[^1].End);
            }
        }

        return null;
    }

    /// <summary>The longest command strictly between the first and the last word that starts with a verb.</summary>
    private static Match? MiddleMatch(List<Word> words, IReadOnlySet<string> languages)
    {
        if (words.Count <= 2)
        {
            return null;
        }

        for (var start = 1; start < words.Count - 1; start++)
        {
            if (!MiddleVerbs.Contains(words[start].Key) || words[start - 1].Key == "to")
            {
                continue;
            }

            var longest = Math.Min(MaxCommandWords, words.Count - 1 - start);
            for (var length = longest; length >= 2; length--)
            {
                var window = words.GetRange(start, length);
                if (LanguageOfCommand(window.Select(w => w.Key).ToList()) is { } language && languages.Contains(language))
                {
                    return new Match(language, words[start].Start, window[^1].End);
                }
            }
        }

        return null;
    }

    /// <summary>The target language when the words form a whole command, else null.</summary>
    private static string? LanguageOfCommand(List<string> words)
    {
        while (words.Count > 0 && ClosingWords.Contains(words[^1]))
        {
            words.RemoveAt(words.Count - 1);
        }

        for (var nameLength = Math.Min(3, words.Count); nameLength >= 1; nameLength--)
        {
            var name = string.Join(' ', words.Skip(words.Count - nameLength));
            if (!LanguageNames.Forms.TryGetValue(name, out var form))
            {
                continue;
            }

            var lead = words.Take(words.Count - nameLength).ToList();
            if (lead.Count > 0 && lead[^1] == "the")
            {
                lead.RemoveAt(lead.Count - 1);
            }

            if (IsValidLead(lead, form))
            {
                return form.Code;
            }
        }

        return null;
    }

    private static bool IsValidLead(List<string> lead, LanguageNames.Form form)
    {
        if (lead.Count == 0)
        {
            // A bare language name is a command only as "українською".
            return form.Instrumental;
        }

        var preposition = lead[^1];
        var rest = lead.Take(lead.Count - 1).ToList();
        return preposition switch
        {
            "in" => !form.Instrumental && rest.All(EnglishFillers.Contains),
            "to" or "into" => !form.Instrumental && rest.Count > 0 && rest.All(EnglishFillers.Contains) && rest.Any(EnglishVerbs.Contains),
            "на" => !form.Instrumental && rest.All(UkrainianFillers.Contains),
            _ => form.Instrumental && lead.All(UkrainianFillers.Contains),
        };
    }

    private static HashSet<string> NormalizedSet(params string[] words) => [.. words.Select(Normalized)];

    private readonly record struct Match(string Language, int Start, int End);

    private readonly record struct Word(string Key, int Start, int End)
    {
        public static List<Word> Split(string text)
        {
            var words = new List<Word>();
            int? start = null;
            for (var index = 0; index < text.Length; index++)
            {
                var part = IsPart(text[index]);
                if (part && start is null)
                {
                    start = index;
                }
                else if (!part && start is { } wordStart)
                {
                    words.Add(Make(text, wordStart, index));
                    start = null;
                }
            }

            if (start is { } last)
            {
                words.Add(Make(text, last, text.Length));
            }

            return words;
        }

        private static Word Make(string text, int start, int end) => new(Normalized(text[start..end]), start, end);

        private static bool IsPart(char c) =>
            char.IsLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
            || "'’ʼ-".Contains(c, StringComparison.Ordinal);
    }
}

// Port of: LanguageNames (Diduny/Core/Models/VoiceTranslationCommand.swift)
/// <summary>Spoken names of every cloud language: English, its own name and Ukrainian (plus the Ukrainian "на ...у" and
/// "...ою" forms). The Mac reads the names from <c>Locale</c>; Windows keeps them in this table (the English and
/// Ukrainian names are the app's <c>Lang_*</c> strings, the own names are .NET <c>CultureInfo.NativeName</c>).</summary>
internal static class LanguageNames
{
    private static readonly (string Code, string English, string Native, string Ukrainian)[] Names =
    [
        ("af", "Afrikaans", "Afrikaans", "африкаанс"),
        ("sq", "Albanian", "shqip", "албанська"),
        ("ar", "Arabic", "العربية", "арабська"),
        ("az", "Azerbaijani", "azərbaycan", "азербайджанська"),
        ("eu", "Basque", "euskara", "баскська"),
        ("be", "Belarusian", "беларуская", "білоруська"),
        ("bn", "Bengali", "বাংলা", "бенгальська"),
        ("bs", "Bosnian", "bosanski", "боснійська"),
        ("bg", "Bulgarian", "български", "болгарська"),
        ("ca", "Catalan", "català", "каталонська"),
        ("zh", "Chinese", "中文", "китайська"),
        ("hr", "Croatian", "hrvatski", "хорватська"),
        ("cs", "Czech", "čeština", "чеська"),
        ("da", "Danish", "dansk", "данська"),
        ("nl", "Dutch", "Nederlands", "нідерландська"),
        ("en", "English", "English", "англійська"),
        ("et", "Estonian", "eesti", "естонська"),
        ("fi", "Finnish", "suomi", "фінська"),
        ("fr", "French", "français", "французька"),
        ("gl", "Galician", "galego", "галісійська"),
        ("de", "German", "Deutsch", "німецька"),
        ("el", "Greek", "Ελληνικά", "грецька"),
        ("gu", "Gujarati", "ગુજરાતી", "гуджараті"),
        ("he", "Hebrew", "עברית", "іврит"),
        ("hi", "Hindi", "हिन्दी", "гінді"),
        ("hu", "Hungarian", "magyar", "угорська"),
        ("id", "Indonesian", "Indonesia", "індонезійська"),
        ("it", "Italian", "italiano", "італійська"),
        ("ja", "Japanese", "日本語", "японська"),
        ("kn", "Kannada", "ಕನ್ನಡ", "каннада"),
        ("kk", "Kazakh", "қазақ тілі", "казахська"),
        ("ko", "Korean", "한국어", "корейська"),
        ("lv", "Latvian", "latviešu", "латиська"),
        ("lt", "Lithuanian", "lietuvių", "литовська"),
        ("mk", "Macedonian", "македонски", "македонська"),
        ("ms", "Malay", "Melayu", "малайська"),
        ("ml", "Malayalam", "മലയാളം", "малаялам"),
        ("mr", "Marathi", "मराठी", "маратхі"),
        ("no", "Norwegian", "norsk", "норвезька"),
        ("fa", "Persian", "فارسی", "перська"),
        ("pl", "Polish", "polski", "польська"),
        ("pt", "Portuguese", "português", "португальська"),
        ("pa", "Punjabi", "ਪੰਜਾਬੀ", "панджабі"),
        ("ro", "Romanian", "română", "румунська"),
        ("ru", "Russian", "русский", "російська"),
        ("sr", "Serbian", "српски", "сербська"),
        ("sk", "Slovak", "slovenčina", "словацька"),
        ("sl", "Slovenian", "slovenščina", "словенська"),
        ("es", "Spanish", "español", "іспанська"),
        ("sw", "Swahili", "Kiswahili", "суахілі"),
        ("sv", "Swedish", "svenska", "шведська"),
        ("tl", "Tagalog", "Tagalog", "тагальська"),
        ("ta", "Tamil", "தமிழ்", "тамільська"),
        ("te", "Telugu", "తెలుగు", "телугу"),
        ("th", "Thai", "ไทย", "тайська"),
        ("tr", "Turkish", "Türkçe", "турецька"),
        ("uk", "Ukrainian", "українська", "українська"),
        ("ur", "Urdu", "اردو", "урду"),
        ("vi", "Vietnamese", "Tiếng Việt", "вʼєтнамська"),
        ("cy", "Welsh", "Cymraeg", "валлійська"),
    ];

    public static readonly IReadOnlyDictionary<string, Form> Forms = Build();

    private static Dictionary<string, Form> Build()
    {
        var forms = new Dictionary<string, Form>(StringComparer.Ordinal);
        foreach (var (code, english, native, ukrainian) in Names)
        {
            if (!SupportedLanguage.CloudLanguageCodes.Contains(code))
            {
                continue;
            }

            forms[VoiceTranslationCommand.Normalized(english)] = new Form(code, false);
            forms[VoiceTranslationCommand.Normalized(native)] = new Form(code, false);

            // "іспанська" → "іспанську" after "на", "іспанською" on its own.
            var name = VoiceTranslationCommand.Normalized(ukrainian);
            forms[name] = new Form(code, false);
            if (name.EndsWith('а'))
            {
                var stem = name[..^1];
                forms[stem + "у"] = new Form(code, false);
                forms[stem + "ою"] = new Form(code, true);
            }
        }

        return forms;
    }

    /// <param name="Instrumental">"українською" (else the plain name).</param>
    internal readonly record struct Form(string Code, bool Instrumental);
}
