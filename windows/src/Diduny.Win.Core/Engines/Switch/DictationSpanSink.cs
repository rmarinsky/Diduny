using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Engines.Switch;

// Port of: DictationSpanSink (Diduny/App/DictationEngineSwitcher.swift)
/// <summary>Collects one session's text for the result at Stop. Fed on the session's thread, in order.</summary>
/// <param name="translatedInto">Translation: only these tokens count; null keeps every token (dictation, or a session
/// that cannot translate).</param>
public sealed class DictationSpanSink(string? translatedInto = null)
{
    private readonly Lock gate = new();
    private string finalText = string.Empty;
    private string provisionalText = string.Empty;

    public string? TranslatedInto { get; } = translatedInto;

    public string FinalText
    {
        get
        {
            lock (gate)
            {
                return finalText;
            }
        }
    }

    public string ProvisionalText
    {
        get
        {
            lock (gate)
            {
                return provisionalText;
            }
        }
    }

    public void Add(IReadOnlyList<RealtimeToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        lock (gate)
        {
            var provisional = string.Empty;
            foreach (var token in tokens)
            {
                if (token.Text.Length == 0)
                {
                    continue;
                }

                if (TranslatedInto is { } target)
                {
                    var status = token.TranslationStatus?.ToLowerInvariant();
                    if (!(token.Language is null || token.Language == target) || status is not ("translation" or "none"))
                    {
                        continue;
                    }
                }

                if (token.IsFinal)
                {
                    finalText += token.Text;
                }
                else
                {
                    provisional += token.Text;
                }
            }

            provisionalText = provisional;
        }
    }

    /// <summary>Committed text replaced as a whole (an engine that reports text, not tokens).</summary>
    public void Set(string committed, string provisional)
    {
        lock (gate)
        {
            finalText = committed ?? string.Empty;
            provisionalText = provisional ?? string.Empty;
        }
    }

    public SpanText SpanText
    {
        get
        {
            lock (gate)
            {
                return new SpanText((finalText + provisionalText).Trim(), TranslatedInto is not null);
            }
        }
    }
}
