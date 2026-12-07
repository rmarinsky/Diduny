using System.Globalization;
using System.Text;

namespace Diduny.Win.Core.Typing.Papuga;

/// <summary>
/// Swift <c>String</c> as a collection of <c>Character</c> (grapheme clusters), for the ported PapugaKit code. Swift
/// <c>count</c>, <c>Array(word)</c>, <c>prefix</c> and <c>first</c> count graphemes, not UTF-16 units (spec 13
/// section 3.1).
/// </summary>
internal static class Graphemes
{
    /// <summary>Swift <c>Array(text)</c>.</summary>
    public static string[] Of(string text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        var result = new List<string>(text.Length);
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            result.Add(enumerator.GetTextElement());
        }

        return [.. result];
    }

    /// <summary>Swift <c>text.count</c>.</summary>
    public static int Count(string text) => text.Length == 0 ? 0 : new StringInfo(text).LengthInTextElements;

    /// <summary>Swift <c>String(text.prefix(count))</c>.</summary>
    public static string Prefix(string text, int count) => string.Concat(Of(text).Take(count));

    /// <summary>Swift <c>String(text.suffix(count))</c>.</summary>
    public static string Suffix(string text, int count)
    {
        var elements = Of(text);
        return string.Concat(elements.Skip(Math.Max(0, elements.Length - count)));
    }

    /// <summary>Swift <c>text.first</c>; null when empty.</summary>
    public static string? First(string text) => text.Length == 0 ? null : StringInfo.GetNextTextElement(text);

    /// <summary>Swift <c>text.last</c>; null when empty.</summary>
    public static string? Last(string text)
    {
        var elements = Of(text);
        return elements.Length == 0 ? null : elements[^1];
    }

    private static Rune FirstRune(string element) =>
        element.Length > 0 && Rune.TryGetRuneAt(element, 0, out var rune) ? rune : Rune.ReplacementChar;

    /// <summary>Swift <c>Character.isLetter</c>.</summary>
    public static bool IsLetter(string element) => element.Length > 0 && Rune.IsLetter(FirstRune(element));

    /// <summary>Swift <c>Character.isNumber</c>.</summary>
    public static bool IsNumber(string element) => element.Length > 0 && Rune.IsNumber(FirstRune(element));

    /// <summary>Swift <c>Character.isWhitespace</c>.</summary>
    public static bool IsWhitespace(string element) => element.Length > 0 && Rune.IsWhiteSpace(FirstRune(element));

    /// <summary>Swift <c>Character.isPunctuation</c>.</summary>
    public static bool IsPunctuation(string element) => element.Length > 0 && Rune.IsPunctuation(FirstRune(element));

    /// <summary>Swift <c>Character.isUppercase</c>.</summary>
    public static bool IsUppercase(string element) => element.Length > 0 && Rune.IsUpper(FirstRune(element));

    /// <summary>Swift <c>Character.isLowercase</c>.</summary>
    public static bool IsLowercase(string element) => element.Length > 0 && Rune.IsLower(FirstRune(element));

    /// <summary>Swift <c>lhs.caseInsensitiveCompare(rhs) == .orderedSame</c>.</summary>
    public static bool EqualsIgnoringCase(string lhs, string rhs) =>
        string.Equals(lhs, rhs, StringComparison.OrdinalIgnoreCase)
        || string.Equals(lhs.ToLowerInvariant(), rhs.ToLowerInvariant(), StringComparison.Ordinal);

    /// <summary>Swift <c>Array(string)</c> with a fast path for plain BMP text (S1 SymSpell).</summary>
    public static string[] Split(string text)
    {
        var simple = true;
        foreach (var character in text)
        {
            if (char.IsSurrogate(character) || character is '\r' or '‍' || IsCombining(character))
            {
                simple = false;
                break;
            }
        }

        if (simple)
        {
            var result = new string[text.Length];
            for (var i = 0; i < text.Length; i++)
            {
                result[i] = text[i].ToString();
            }

            return result;
        }

        return [.. TextElements.Of(text)];
    }

    private static bool IsCombining(char character)
    {
        if (character < 0x0300)
        {
            return false;
        }

        var category = CharUnicodeInfo.GetUnicodeCategory(character);
        return category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark or UnicodeCategory.Format;
    }
}
