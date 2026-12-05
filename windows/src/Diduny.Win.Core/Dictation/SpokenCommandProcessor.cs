using System.Text;
using System.Text.RegularExpressions;

namespace Diduny.Win.Core.Dictation;

/// <summary>
/// Port of: SpokenCommandProcessor (Diduny/Core/Services/SpokenCommandProcessor.swift). Soniox v6 returns spoken
/// punctuation and edit commands as words ("period", «новий рядок», "usuń to"); this applies them to final Diduny
/// Cloud dictation text (uk, en, pl). Not for meetings or translations. Indices are UTF-16, as NSString's are.
/// </summary>
public static class SpokenCommandProcessor
{
    private static readonly (string[] Phrases, Command Command)[] Commands =
    [
        (["крапка з комою"], new Command(Kind.Punctuation, ";")),
        (["кома", "comma", "przecinek"], new Command(Kind.Punctuation, ",")),
        (["крапка", "period", "full stop", "kropka"], new Command(Kind.Punctuation, ".")),
        (["знак питання", "question mark", "znak zapytania"], new Command(Kind.Punctuation, "?")),
        (["знак оклику", "exclamation mark", "exclamation point", "wykrzyknik"], new Command(Kind.Punctuation, "!")),
        (["двокрапка", "colon", "dwukropek"], new Command(Kind.Punctuation, ":")),
        (["новий рядок", "new line", "nowa linia"], new Command(Kind.LineBreak, "\n")),
        (["новий абзац", "new paragraph", "nowy akapit"], new Command(Kind.LineBreak, "\n\n")),
        (["скасуй це", "видали це", "scratch that", "usuń to"], new Command(Kind.DeleteSentence, string.Empty)),
    ];

    private static readonly Dictionary<string, Command> Lookup = BuildLookup();

    /// <summary>Whole words only, longest phrase first («крапка з комою» before «крапка»); punctuation the model
    /// attached right after the command is part of the match.</summary>
    private static readonly Regex Pattern = new(
        @"(?<![\p{L}\p{N}])(" + string.Join('|', Lookup.Keys.OrderByDescending(k => k.Length).Select(k => Regex.Escape(k).Replace(@"\ ", @"\s+", StringComparison.Ordinal))) + @")(?![\p{L}\p{N}])[,.;:!?…]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A command word after one of these is an ordinary noun ("the period of time", «ця крапка»).</summary>
    private static readonly HashSet<string> Determiners =
    [
        "the", "a", "an", "this", "that", "each", "every", "my", "your", "our", "one",
        "ця", "кожна", "одна", "цей", "той", "кожен", "один", "мій", "моя",
        "ta", "ten", "każda", "każdy", "jedna", "jeden", "moja", "mój",
    ];

    private const string AttachedPunctuation = ",.;:!?…";
    private const string SentenceEnds = ".?!";

    private enum Kind
    {
        Punctuation,
        LineBreak,
        DeleteSentence,
    }

    public static string Apply(string text)
    {
        var matches = Pattern.Matches(text);
        if (matches.Count == 0)
        {
            return text;
        }

        var output = new StringBuilder();
        var separator = string.Empty;
        var capitalize = false;
        var position = 0;
        foreach (Match match in matches)
        {
            if (FollowsDeterminer(match.Index, text))
            {
                continue;
            }

            Append(text[position..match.Index], output, ref separator, ref capitalize, first: position == 0);
            position = match.Index + match.Length;
            var phrase = Regex.Replace(match.Groups[1].Value.ToLowerInvariant(), @"\s+", " ");
            if (!Lookup.TryGetValue(phrase, out var command))
            {
                continue;
            }

            switch (command.Kind)
            {
                case Kind.Punctuation:
                    TrimEnd(output, c => c is ' ' or '\t' || AttachedPunctuation.Contains(c));
                    if (output.Length == 0 || output[^1] == '\n')
                    {
                        continue;
                    }

                    output.Append(command.Text);
                    separator = " ";
                    capitalize = SentenceEnds.Contains(command.Text[0]);
                    break;
                case Kind.LineBreak:
                    TrimEnd(output, c => c is ' ' or '\t' or ',');
                    output.Append(command.Text);
                    separator = string.Empty;
                    capitalize = true;
                    break;
                case Kind.DeleteSentence:
                    TrimEnd(output, c => char.IsWhiteSpace(c) || c is ',' or ';' or ':');
                    TrimEnd(output, SentenceEnds.Contains);
                    var current = output.ToString();
                    var end = LastSentenceBoundary(current);
                    output.Clear();
                    if (end >= 0)
                    {
                        output.Append(current, 0, end + 1);
                    }

                    separator = output.Length == 0 || output[^1] == '\n' ? string.Empty : " ";
                    capitalize = true;
                    break;
            }
        }

        Append(text[position..], output, ref separator, ref capitalize, first: position == 0);
        return output.ToString();
    }

    private static Dictionary<string, Command> BuildLookup()
    {
        var lookup = new Dictionary<string, Command>(StringComparer.Ordinal);
        foreach (var (phrases, command) in Commands)
        {
            foreach (var phrase in phrases)
            {
                lookup.TryAdd(phrase, command);
            }
        }

        return lookup;
    }

    /// <summary>Looks only at the word right before <paramref name="location"/>, scanning back from it.</summary>
    private static bool FollowsDeterminer(int location, string text)
    {
        // A surrogate half counts as a letter, as in the Swift code.
        static bool IsLetter(char c) => char.IsSurrogate(c) || char.IsLetter(c);
        var end = location;
        while (end > 0 && !IsLetter(text[end - 1]))
        {
            end--;
        }

        var start = end;
        while (start > 0 && IsLetter(text[start - 1]))
        {
            start--;
        }

        return start < end && Determiners.Contains(text[start..end].ToLowerInvariant());
    }

    /// <summary>The last . ? ! or newline that ends a sentence; a period between digits (3.14) is not one.</summary>
    private static int LastSentenceBoundary(string text)
    {
        for (var i = text.Length - 1; i >= 0; i--)
        {
            var c = text[i];
            if (!SentenceEnds.Contains(c) && c != '\n')
            {
                continue;
            }

            if (c == '.' && i > 0 && char.IsNumber(text[i - 1]) && i + 1 < text.Length && char.IsNumber(text[i + 1]))
            {
                continue;
            }

            return i;
        }

        return -1;
    }

    /// <summary>Text between commands: after a command it starts with one separator and, after a sentence end, a capital.</summary>
    private static void Append(string segment, StringBuilder output, ref string separator, ref bool capitalize, bool first)
    {
        if (first)
        {
            output.Append(segment);
            return;
        }

        var trimmed = segment.TrimStart();
        if (trimmed.Length == 0)
        {
            return;
        }

        var headLength = char.IsHighSurrogate(trimmed[0]) && trimmed.Length > 1 ? 2 : 1;
        var head = trimmed[..headLength];
        output.Append(separator).Append(capitalize ? head.ToUpperInvariant() : head).Append(trimmed, headLength, trimmed.Length - headLength);
        separator = string.Empty;
        capitalize = false;
    }

    private static void TrimEnd(StringBuilder text, Func<char, bool> predicate)
    {
        while (text.Length > 0 && predicate(text[^1]))
        {
            text.Length--;
        }
    }

    private readonly record struct Command(Kind Kind, string Text);
}
