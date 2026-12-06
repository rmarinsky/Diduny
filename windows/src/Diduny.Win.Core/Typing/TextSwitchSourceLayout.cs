using System.Globalization;
using System.Text;

namespace Diduny.Win.Core.Typing;

// Port of: TextSwitchSourceLayout (Packages/PapugaKit/Sources/PapugaKit/Core/TextSwitchSourceLayout.swift)

/// <summary>From Papuga's <c>TextSwitchEngine.sourceLayout</c>: which layout selected text was typed in.</summary>
public static class TextSwitchSourceLayout
{
    /// <summary>
    /// The layout that can type the most letters of <paramref name="text"/>. The system layout wins ties, so
    /// same-script layouts and letterless text behave as before.
    /// </summary>
    /// <param name="canType">Can this character (one text element) be typed on this layout id.</param>
    public static string SourceLayout(
        string text,
        IReadOnlyList<string> layoutIds,
        string systemLayoutId,
        Func<string, string, bool> canType)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(layoutIds);
        ArgumentNullException.ThrowIfNull(canType);

        var letters = TextElements.Of(text).Where(TextElements.IsLetter).ToList();
        int Coverage(string id) => letters.Count(letter => canType(letter, id));

        var systemCoverage = Coverage(systemLayoutId);
        (string Id, int Coverage)? best = null;
        foreach (var id in layoutIds)
        {
            if (id == systemLayoutId)
            {
                continue;
            }

            // Swift max(by:) keeps the first of equal maxima.
            var coverage = Coverage(id);
            if (best is null || coverage > best.Value.Coverage)
            {
                best = (id, coverage);
            }
        }

        return best is { } found && found.Coverage > systemCoverage ? found.Id : systemLayoutId;
    }
}

/// <summary>Swift <c>Character</c> iteration: one grapheme cluster per element.</summary>
internal static class TextElements
{
    public static IEnumerable<string> Of(string text)
    {
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            yield return enumerator.GetTextElement();
        }
    }

    /// <summary>Swift <c>Character.isLetter</c>: the first scalar is a letter.</summary>
    public static bool IsLetter(string element) =>
        element.Length > 0 && Rune.TryGetRuneAt(element, 0, out var rune) && Rune.IsLetter(rune);
}
