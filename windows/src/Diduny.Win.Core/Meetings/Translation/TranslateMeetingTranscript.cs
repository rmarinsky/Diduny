using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Meetings.Translation;

// Port of: TranslateMeetingTurn (Diduny/Features/DictationOverlay/TranslateMeetingTranscript.swift)
/// <summary>One turn of the live meeting translation: who spoke, in which language, the original words and the
/// translation into the other language of the pair. The text is shown only, never logged.</summary>
public sealed record TranslateMeetingTurn
{
    public required int Id { get; init; }

    public string? Speaker { get; init; }

    /// <summary>Spoken language code, from the original tokens (or a translated token's source language).</summary>
    public string? SpokenLanguage { get; init; }

    /// <summary>Shown language code, from the translated tokens; else the other language of the pair.</summary>
    public string? ShownLanguage { get; init; }

    public string Original { get; init; } = string.Empty;

    public string Translation { get; init; } = string.Empty;

    /// <summary>Windows: a panel-only marker line ("06:22 · now EN ↔ PL", spec 11 section 2.3) instead of a turn. Copy
    /// never includes it.</summary>
    public MeetingTrText? Marker { get; init; }

    /// <summary>"UK → EN" when both languages are known.</summary>
    public string? Direction => SpokenLanguage is { } spoken && ShownLanguage is { } shown
        ? $"{spoken.ToUpperInvariant()} → {shown.ToUpperInvariant()}"
        : null;

    /// <summary>"Speaker 1 · UK → EN"; without a speaker "UK → EN"; without languages "Speaker 1"; null with neither.
    /// <paramref name="speakerFormat"/> is the localized "Speaker {0}".</summary>
    public string? Label(string speakerFormat)
    {
        var speakerText = Speaker is { } speaker
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, speakerFormat, speaker)
            : null;
        return (speakerText, Direction) switch
        {
            ({ } s, { } d) => $"{s} · {d}",
            ({ } s, null) => s,
            (null, { } d) => d,
            _ => null,
        };
    }
}

// Port of: TranslateMeetingTranscript (Diduny/Features/DictationOverlay/TranslateMeetingTranscript.swift)
/// <summary>
/// Builds turns from the two-way stream, originals included. Originals and translations are not 1-to-1 and
/// translated tokens carry no timestamps, so pairing follows token order: an original after translated text opens a
/// new turn. Translated tokens without a speaker keep the turn's speaker. Not thread safe: one owner.
/// </summary>
public sealed class TranslateMeetingTranscript(TranslationLanguagePair pair)
{
    /// <summary>The statuses the meeting translation filter treats as translated.</summary>
    public static readonly IReadOnlySet<string> TranslatedStatuses = new HashSet<string>(StringComparer.Ordinal)
    {
        "translation", "translated", "translated_text", "translation_text", "target", "output",
    };

    private readonly List<TranslateMeetingTurn> committed = [];

    /// <summary>Non-final tokens of the latest batch, laid on top of the committed turns; replaced by every batch.</summary>
    private List<TranslateMeetingTurn> provisional = [];

    private TranslationLanguagePair pair = pair;

    public IReadOnlyList<TranslateMeetingTurn> Committed => committed;

    public IReadOnlyList<TranslateMeetingTurn> Turns
    {
        get
        {
            if (provisional.Count == 0)
            {
                return [.. committed];
            }

            var first = provisional[0];
            if (committed.Count == 0 || !Continues(committed[^1], first))
            {
                return [.. committed, .. provisional];
            }

            var last = committed[^1];
            last = last with
            {
                Original = last.Original + first.Original,
                Translation = last.Translation + first.Translation,
                SpokenLanguage = last.SpokenLanguage ?? first.SpokenLanguage,
                ShownLanguage = last.ShownLanguage ?? first.ShownLanguage,
            };
            return [.. committed.Take(committed.Count - 1), last, .. provisional.Skip(1)];
        }
    }

    /// <summary>Translations only, one turn per paragraph, with its label: the text Copy takes.</summary>
    public string TranslationText(string speakerFormat) => Text(Turns, speakerFormat);

    /// <summary>Translations of <paramref name="turns"/> with their labels, turns joined by a blank line.</summary>
    public static string Text(IEnumerable<TranslateMeetingTurn> turns, string speakerFormat)
    {
        ArgumentNullException.ThrowIfNull(turns);
        return string.Join("\n\n", turns.Where(t => t.Translation.Length > 0).Select(turn =>
        {
            var text = turn.Translation.Trim();
            return turn.Label(speakerFormat) is { } label ? $"{label}\n{text}" : text;
        }));
    }

    public void Reset(TranslationLanguagePair newPair)
    {
        pair = newPair;
        committed.Clear();
        provisional = [];
    }

    public void Process(IReadOnlyList<RealtimeToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var nextProvisional = new List<TranslateMeetingTurn>();
        var sawProvisional = false;
        foreach (var token in tokens)
        {
            if (token.Text.Length == 0)
            {
                continue;
            }

            if (token.IsFinal)
            {
                Append(token, committed, 0);
            }
            else
            {
                sawProvisional = true;
                Append(token, nextProvisional, 1_000_000);
            }
        }

        if (sawProvisional)
        {
            provisional = nextProvisional;
        }
        else if (tokens.Any(t => t.IsFinal))
        {
            provisional = [];
        }
    }

    public static bool IsTranslated(RealtimeToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token.TranslationStatus?.Trim().ToLowerInvariant() is { } status && TranslatedStatuses.Contains(status);
    }

    private void Append(RealtimeToken token, List<TranslateMeetingTurn> turns, int idBase)
    {
        var isTranslation = IsTranslated(token);
        var language = Code(token.Language);
        var speaker = token.Speaker?.Trim() is { Length: > 0 } trimmed ? trimmed : null;

        var startsNewTurn = turns.Count == 0
            || (speaker is not null && turns[^1].Speaker is not null && speaker != turns[^1].Speaker)
            || (!isTranslation && turns[^1].Translation.Length > 0);
        if (startsNewTurn)
        {
            turns.Add(new TranslateMeetingTurn { Id = idBase + committed.Count + turns.Count, Speaker = speaker });
        }

        var turn = turns[^1];
        if (turn.Speaker is null)
        {
            turn = turn with { Speaker = speaker };
        }

        if (isTranslation)
        {
            turn = turn with
            {
                Translation = turn.Translation + token.Text,
                ShownLanguage = turn.ShownLanguage ?? language,
                SpokenLanguage = turn.SpokenLanguage ?? Code(token.SourceLanguage),
            };
        }
        else
        {
            turn = turn with { Original = turn.Original + token.Text, SpokenLanguage = turn.SpokenLanguage ?? language };
        }

        if (turn.ShownLanguage is null && turn.SpokenLanguage is { } spoken && pair.Contains(spoken))
        {
            turn = turn with { ShownLanguage = pair.Opposite(spoken) };
        }

        turns[^1] = turn;
    }

    private static bool Continues(TranslateMeetingTurn last, TranslateMeetingTurn next)
    {
        if (last.Speaker is { } a && next.Speaker is { } b && a != b)
        {
            return false;
        }

        return next.Original.Length == 0 || last.Translation.Length == 0;
    }

    private static string? Code(string? raw) => raw?.Trim().ToLowerInvariant() is { Length: > 0 } code ? code : null;
}

// Port of: AppDelegate.filterMeetingTranslatedTokens (Diduny/App/AppDelegate+MeetingTranslationRecording.swift)
/// <summary>The saved text of a meeting translation keeps only the translated tokens.</summary>
public static class MeetingTranslatedTokenFilter
{
    /// <summary>Tokens with a translated status; with no status on any token, all tokens; else the tokens in
    /// <paramref name="targetLanguage"/>; else none.</summary>
    public static IReadOnlyList<RealtimeToken> Filter(IReadOnlyList<RealtimeToken> tokens, string targetLanguage)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var translated = tokens.Where(TranslateMeetingTranscript.IsTranslated).ToList();
        if (translated.Count > 0)
        {
            return translated;
        }

        // Fallback for payloads that do not include a usable translation status.
        if (!tokens.Any(t => !string.IsNullOrWhiteSpace(t.TranslationStatus)))
        {
            return tokens;
        }

        // Additional fallback: target-language tokens when a status exists but its format changed.
        return [.. tokens.Where(t => t.Language?.Trim().ToLowerInvariant() == targetLanguage)];
    }
}
