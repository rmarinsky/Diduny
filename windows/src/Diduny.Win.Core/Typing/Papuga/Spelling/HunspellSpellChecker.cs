using System.Diagnostics;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Typing.Papuga.Data;
using WeCantSpell.Hunspell;

namespace Diduny.Win.Core.Typing.Papuga.Spelling;

// Replaces: SystemSpellCheckingClient (Packages/PapugaKit/Sources/PapugaKit/Engine/SystemSpellCheckingClient.swift) and
// AutoFixDecision.isCorrectlySpelled (Engine/AutoFixDecision+Engine.swift) for en and uk.
/// <summary>
/// The spelling authority for en and uk (spec 13 section 4.4, option A, Q72): the bundled LibreOffice Hunspell
/// dictionaries <c>en_US</c> and <c>uk_UA</c> (pinned, Dictionaries/NOTICE.md) through WeCantSpell.Hunspell. The same
/// result on every PC and on Linux CI. Each dictionary loads on first use (uk: about a second); call
/// <see cref="Prepare"/> off the UI thread at startup. Thread-safe.
/// </summary>
public sealed class HunspellSpellChecker : ISpellingAuthority
{
    private static readonly Dictionary<string, string> Files = new(StringComparer.Ordinal)
    {
        ["en"] = "en_US",
        ["uk"] = "uk_UA",
    };

    private readonly Dictionary<string, Lazy<WordList?>> lists;
    private readonly Lock memoLock = new();
    private (string Word, string Language, bool Correct)? lastCheck;

    public HunspellSpellChecker()
    {
        lists = Files.ToDictionary(
            pair => pair.Key,
            pair => new Lazy<WordList?>(() => Load(pair.Key, pair.Value), LazyThreadSafetyMode.ExecutionAndPublication),
            StringComparer.Ordinal);
    }

    /// <summary>One shared instance: the dictionaries are large (uk about 9 MB of text).</summary>
    public static HunspellSpellChecker Shared { get; } = new();

    /// <summary>Loads both dictionaries now.</summary>
    public void Prepare()
    {
        foreach (var list in lists.Values)
        {
            _ = list.Value;
        }
    }

    public bool Supports(string language) => lists.ContainsKey(ISpellingAuthority.BaseLanguage(language));

    // Port of: SystemSpellCheckingClient.isMisspelled = !AutoFixDecision.isCorrectlySpelled (one-entry memo as there).
    public bool IsMisspelled(string word, string language)
    {
        ArgumentNullException.ThrowIfNull(word);
        ArgumentNullException.ThrowIfNull(language);
        lock (memoLock)
        {
            if (lastCheck is { } memo && memo.Word == word && memo.Language == language)
            {
                return !memo.Correct;
            }
        }

        // NSSpellChecker.checkSpelling of an empty string finds nothing: correct.
        var correct = word.Length == 0 || (List(language) is { } list && list.Check(word));
        lock (memoLock)
        {
            lastCheck = (word, language, correct);
        }

        return !correct;
    }

    // Port of: SystemSpellCheckingClient.guesses (NSSpellChecker.guesses).
    public IReadOnlyList<string> Guesses(string word, string language)
    {
        ArgumentNullException.ThrowIfNull(word);
        return word.Length > 0 && List(language) is { } list ? [.. list.Suggest(word)] : [];
    }

    private WordList? List(string language) =>
        lists.TryGetValue(ISpellingAuthority.BaseLanguage(language), out var list) ? list.Value : null;

    private static WordList? Load(string language, string file)
    {
        var watch = Stopwatch.StartNew();
        using var dictionary = PapugaResources.Open($"Hunspell.{file}.dic");
        using var affix = PapugaResources.Open($"Hunspell.{file}.aff");
        if (dictionary is null || affix is null)
        {
            Log.Input.Warning($"Hunspell {Log.Public(language)}: dictionary not embedded");
            return null;
        }

        var list = WordList.CreateFromStreams(dictionary, affix);
        Log.Input.Info($"Hunspell {Log.Public(language)}: loaded in {watch.ElapsedMilliseconds} ms");
        return list;
    }
}
