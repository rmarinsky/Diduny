namespace Diduny.Win.Core.Typing.Papuga.Spelling;

// Port of: BufferedToken.normalizedCore and BufferedToken.provisionalEdgePunctuation
// (Packages/PapugaKit/Sources/PapugaKit/Core/BufferedToken.swift)
/// <summary>
/// The core of a token: trimmed of whitespace, then of the provisional edge punctuation on both ends. S1 needs it for
/// the learned vocabulary (DictionaryBuilder, LearnedVocabulary); the full BufferedToken port (S2) uses the same set.
/// </summary>
public static class TokenNormalization
{
    /// <summary>The punctuation that may sit on the edges of a token (one grapheme each).</summary>
    public static IReadOnlySet<string> ProvisionalEdgePunctuation { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        ",", ".", ";", ":", "?", "!", "…",
        "(", ")", "[", "]", "{", "}", "<", ">",
        "\"", "'", "`", "‘", "’", "“", "”", "«", "»", "‹", "›",
    };

    public static string NormalizedCore(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var characters = Graphemes.Split(text.Trim());
        var start = 0;
        while (start < characters.Length && ProvisionalEdgePunctuation.Contains(characters[start]))
        {
            start++;
        }

        var end = characters.Length;
        while (end > start && ProvisionalEdgePunctuation.Contains(characters[end - 1]))
        {
            end--;
        }

        return string.Concat(characters[start..end]);
    }
}
