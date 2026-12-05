namespace Diduny.Win.Core.Realtime;

// Port of: TranslationTimestampBackfill (Diduny/Core/Models/TranslationTimestampBackfill.swift)
/// <summary>
/// The engine sends translation tokens without <c>start_ms</c>/<c>end_ms</c>. They follow the spoken tokens they
/// translate, so this stamps each translation token with the start of the utterance before it (per speaker, then
/// the last start of any speaker).
/// </summary>
public sealed class TranslationTimestampBackfill
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, int> utteranceStartBySpeaker = new(StringComparer.Ordinal);
    private string? currentSpeakerKey;
    private int? lastGlobalStartMs;

    /// <summary>Tokens in arrival order. Originals pass through and update tracking; translations get new times.</summary>
    public IReadOnlyList<RealtimeToken> Annotate(IReadOnlyList<RealtimeToken> tokens)
    {
        if (tokens.Count == 0)
        {
            return tokens;
        }

        lock (gate)
        {
            var result = new List<RealtimeToken>(tokens.Count);
            foreach (var token in tokens)
            {
                if (IsTranslationToken(token))
                {
                    result.Add(AnnotateTranslation(token));
                }
                else
                {
                    RecordOriginal(token);
                    result.Add(token);
                }
            }

            return result;
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            utteranceStartBySpeaker.Clear();
            currentSpeakerKey = null;
            lastGlobalStartMs = null;
        }
    }

    private static bool IsTranslationToken(RealtimeToken token) =>
        token.TranslationStatus?.Trim().ToLowerInvariant()
            is "translation" or "translated" or "translated_text" or "translation_text" or "target" or "output";

    private static string SpeakerKey(RealtimeToken token) => token.Speaker?.Trim() ?? string.Empty;

    private void RecordOriginal(RealtimeToken token)
    {
        var key = SpeakerKey(token);
        if (key != currentSpeakerKey)
        {
            currentSpeakerKey = key;
            utteranceStartBySpeaker[key] = token.StartMs;
        }
        else
        {
            utteranceStartBySpeaker.TryAdd(key, token.StartMs);
        }

        lastGlobalStartMs = utteranceStartBySpeaker.TryGetValue(key, out var start) ? start : token.StartMs;
    }

    private RealtimeToken AnnotateTranslation(RealtimeToken token)
    {
        var startMs = utteranceStartBySpeaker.TryGetValue(SpeakerKey(token), out var start)
            ? start
            : lastGlobalStartMs ?? token.StartMs;
        return new RealtimeToken(
            token.Text,
            token.IsFinal,
            token.Speaker,
            startMs,
            startMs,
            token.Language,
            token.SourceLanguage,
            token.TranslationStatus);
    }
}
