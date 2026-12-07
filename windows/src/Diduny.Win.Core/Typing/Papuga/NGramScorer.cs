using System.Text;
using Diduny.Win.Core.Typing.Papuga.Spelling;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: LanguageScorer (Packages/PapugaKit/Sources/PapugaKit/Core/LanguageScorer.swift)
/// <summary>How well <c>text</c> reads as <c>languageCode</c>: a ranking score in 0...1, not a probability.</summary>
public interface ILanguageScorer
{
    double Score(string text, string languageCode);
}

// Port of: NGramScorer (Packages/PapugaKit/Sources/PapugaKit/Core/NGramScorer.swift); spec 13 section 4.1.
/// <summary>
/// A compact local word and character model per language, from the bundled frequency lists (en, uk). Known word:
/// <c>min(1, 0.9 + log10(1 + count) / 60)</c>. Unknown word: geometric mean of add-0.1 smoothed character trigram
/// probabilities, times 2, capped at 0.4, so an unseen word never outranks an attested one. Text: NFC, lowercase,
/// split on whitespace, punctuation trimmed per word, the mean of the word scores.
/// </summary>
public sealed class NGramScorer : ILanguageScorer
{
    private static readonly Lazy<IReadOnlyDictionary<string, Model>> Models = new(LoadModels);

    /// <summary>Warm once at startup, before the hook accepts words (off the UI thread: about a second).</summary>
    public static void Prepare() => _ = Models.Value;

    public double Score(string text, string languageCode)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(languageCode))
        {
            return 0;
        }

        if (!Models.Value.TryGetValue(languageCode, out var model))
        {
            // OPEN-QUESTION Q73: the Mac falls back to AppleNLScorer for languages without a model; Windows scores 0,
            // so a fix into such a language needs a dictionary-verified word (spec 13 section 4.5).
            return 0;
        }

        var words = text.Normalize(NormalizationForm.FormC).ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return 0;
        }

        return words.Sum(word => model.Score(TrimPunctuation(word))) / words.Length;
    }

    /// <summary>Swift <c>trimmingCharacters(in: .punctuationCharacters)</c>: Unicode category P on both ends.</summary>
    private static string TrimPunctuation(string word)
    {
        var start = 0;
        var end = word.Length;
        while (start < end && IsPunctuationAt(word, start, out var width))
        {
            start += width;
        }

        while (end > start && IsPunctuationBefore(word, end, out var width))
        {
            end -= width;
        }

        return word[start..end];
    }

    private static bool IsPunctuationAt(string text, int index, out int width)
    {
        var ok = Rune.TryGetRuneAt(text, index, out var rune);
        width = ok ? rune.Utf16SequenceLength : 1;
        return ok && Rune.IsPunctuation(rune);
    }

    private static bool IsPunctuationBefore(string text, int end, out int width)
    {
        width = end >= 2 && char.IsSurrogatePair(text[end - 2], text[end - 1]) ? 2 : 1;
        return IsPunctuationAt(text, end - width, out _);
    }

    private static Dictionary<string, Model> LoadModels()
    {
        var models = new Dictionary<string, Model>(StringComparer.Ordinal);
        foreach (var language in new[] { "en", "uk" })
        {
            var words = DictionaryBuilder.LoadBundledBase(language);
            if (words.Count > 0)
            {
                models[language] = new Model(words);
            }
        }

        return models;
    }

    /// <summary>Port of: NGramScorer.Model. Internal for tests.</summary>
    internal sealed class Model
    {
        private readonly Dictionary<string, int> words = new(StringComparer.Ordinal);
        private readonly Dictionary<string, double> contexts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, double> triples = new(StringComparer.Ordinal);
        private readonly HashSet<string> alphabet = new(StringComparer.Ordinal);

        public Model(IEnumerable<(string Word, int Count)> entries)
        {
            foreach (var (raw, count) in entries)
            {
                var word = raw.Normalize(NormalizationForm.FormC).ToLowerInvariant();
                words[word] = words.GetValueOrDefault(word) + count;
                var weight = Math.Log(1 + (double)count);
                var characters = Graphemes.Split("^^" + word + "$");
                alphabet.UnionWith(characters);
                for (var end = 2; end < characters.Length; end++)
                {
                    var context = characters[end - 2] + characters[end - 1];
                    var triple = context + characters[end];
                    contexts[context] = contexts.GetValueOrDefault(context) + weight;
                    triples[triple] = triples.GetValueOrDefault(triple) + weight;
                }
            }
        }

        public double Score(string word)
        {
            if (words.TryGetValue(word, out var count))
            {
                return Math.Min(1, 0.9 + (Math.Log10(1 + (double)count) / 60));
            }

            var characters = Graphemes.Split("^^" + word + "$");
            var logLikelihood = 0.0;
            for (var end = 2; end < characters.Length; end++)
            {
                var context = characters[end - 2] + characters[end - 1];
                var triple = context + characters[end];
                var probability = (triples.GetValueOrDefault(triple) + 0.1)
                    / (contexts.GetValueOrDefault(context) + (0.1 * (alphabet.Count + 1)));
                logLikelihood += Math.Log(probability);
            }

            return Math.Min(0.4, Math.Exp(logLikelihood / Math.Max(1, characters.Length - 2)) * 2);
        }
    }
}
