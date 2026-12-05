using System.Globalization;
using System.Text;

namespace Diduny.Win.Core.Dictation;

/// <summary>Port of: MessageFormattingMode (Diduny/Core/Services/ClipboardService.swift). Chat styling is a
/// user-selected, language-independent casing rule. It intentionally lowercases the first word, including names and
/// acronyms.</summary>
public enum MessageFormattingMode
{
    Normal,
    Chat,
}

/// <summary>Port of: MessageFormattingMode.format, ClipboardService.preparedMessageText and
/// requireNonemptyVoiceDictation (Diduny/App/AppDelegate+Recording.swift).</summary>
public static class MessageFormatting
{
    private static readonly HashSet<string> FullStops = [".", "。", "．", "۔"];

    public static string SettingsName(this MessageFormattingMode mode) => mode == MessageFormattingMode.Chat ? "chat" : "normal";

    public static MessageFormattingMode ParseMode(string? value) =>
        value == "normal" ? MessageFormattingMode.Normal : MessageFormattingMode.Chat;

    /// <summary>Final message delivery only (voice and translation); meetings and files keep their formatting.</summary>
    public static string PreparedMessageText(string text, bool isMessage, MessageFormattingMode mode) =>
        isMessage ? Format(text.Trim(), mode) : text;

    public static string Format(string text, MessageFormattingMode mode)
    {
        var result = text.Trim();
        if (mode != MessageFormattingMode.Chat
            || new StringInfo(result).LengthInTextElements > 280
            || result.Any(IsNewline)
            || result.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length > 50)
        {
            return result;
        }

        var elements = TextElements(result);
        if (elements.Count > 0 && FullStops.Contains(elements[^1]) && (elements.Count < 2 || elements[^2] != elements[^1]))
        {
            elements.RemoveAt(elements.Count - 1);
        }

        // Skip opening quotes and punctuation; Unicode casing also supports non-Latin scripts.
        var start = elements.FindIndex(IsLetter);
        if (start >= 0)
        {
            var end = start;
            while (end < elements.Count && (IsLetter(elements[end]) || elements[end] is "’" or "'"))
            {
                end++;
            }

            for (var i = start; i < end; i++)
            {
                elements[i] = elements[i].ToLowerInvariant();
            }
        }

        return string.Concat(elements);
    }

    /// <summary>Throws <see cref="EmptyTranscriptionException"/> for text that is empty after trimming.</summary>
    public static string RequireNonempty(string text) =>
        string.IsNullOrWhiteSpace(text) ? throw new EmptyTranscriptionException() : text;

    private static bool IsNewline(char c) => c is '\n' or '\r' or '\u2028' or '\u2029' or '\u0085' or '\v' or '\f';

    private static bool IsLetter(string element) => Rune.TryGetRuneAt(element, 0, out var rune) && Rune.IsLetter(rune);

    private static List<string> TextElements(string text)
    {
        var list = new List<string>();
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            list.Add(e.GetTextElement());
        }

        return list;
    }
}

/// <summary>Port of: TranscriptionError.emptyTranscription. Shown as "No speech detected. Recording cancelled."</summary>
public sealed class EmptyTranscriptionException : Exception
{
    public EmptyTranscriptionException()
        : base("Empty transcription")
    {
    }
}

/// <summary>Port of: ForceSubmitPolicy (Diduny/Core/Services/ForceSubmitService.swift). Windows sends Enter after
/// the paste (DECISIONS v4), not Command-Return.</summary>
public static class ForceSubmitPolicy
{
    /// <summary>Wait after the paste before the submit key (spec 01 section 1.5).</summary>
    public static readonly TimeSpan SubmitDelay = TimeSpan.FromMilliseconds(80);

    /// <summary>Submit only when the shortcut was used and the text was actually pasted.</summary>
    public static bool ShouldSubmit(bool armed, bool autoPaste, bool hasText, bool pasteSucceeded) =>
        armed && autoPaste && hasText && pasteSucceeded;
}
