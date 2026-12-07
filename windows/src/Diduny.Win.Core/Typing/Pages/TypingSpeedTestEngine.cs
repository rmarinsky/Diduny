using System.Globalization;

namespace Diduny.Win.Core.Typing.Pages;

// Port of: TypingSpeedMetrics (Packages/PapugaKit/Sources/PapugaKit/Core/TypingSpeedTestEngine.swift)
public readonly record struct TypingSpeedMetrics(
    int TypedCharacters,
    int CorrectCharacters,
    int ErrorCharacters,
    double ElapsedSeconds,
    double Progress,
    double Accuracy,
    double WordsPerMinute,
    double CharactersPerMinute,
    bool IsComplete);

// Port of: TypingSpeedTestEngine (Packages/PapugaKit/Sources/PapugaKit/Core/TypingSpeedTestEngine.swift)
/// <summary>Per-character metrics of a typing test. Characters are text elements (Swift <c>Character</c>).</summary>
public static class TypingSpeedTestEngine
{
    public static TypingSpeedMetrics Metrics(string prompt, string typedText, double elapsedSeconds)
    {
        var promptCharacters = TextElements.Of(prompt);
        var typedCharacters = TextElements.Of(typedText);
        var typedCount = typedCharacters.Count;
        var promptCount = promptCharacters.Count;

        var correctCount = 0;
        var errorCount = 0;
        for (var index = 0; index < typedCount; index++)
        {
            if (index >= promptCount)
            {
                errorCount++;
                continue;
            }

            if (typedCharacters[index] == promptCharacters[index])
            {
                correctCount++;
            }
            else
            {
                errorCount++;
            }
        }

        var safeElapsedSeconds = Math.Max(0, elapsedSeconds);
        var minutes = safeElapsedSeconds / 60;
        var accuracy = typedCount == 0 ? 1 : (double)correctCount / typedCount;
        var progress = promptCount == 0 ? 1 : Math.Min((double)typedCount / promptCount, 1);
        var charactersPerMinute = minutes > 0 ? correctCount / minutes : 0;
        var wordsPerMinute = charactersPerMinute / 5;

        return new TypingSpeedMetrics(
            typedCount,
            correctCount,
            errorCount,
            safeElapsedSeconds,
            progress,
            accuracy,
            wordsPerMinute,
            charactersPerMinute,
            string.Equals(typedText, prompt, StringComparison.Ordinal));
    }
}

/// <summary>Swift <c>Array(string)</c>: the grapheme clusters of a string.</summary>
public static class TextElements
{
    public static IReadOnlyList<string> Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var list = new List<string>(text.Length);
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            list.Add(enumerator.GetTextElement());
        }

        return list;
    }
}
