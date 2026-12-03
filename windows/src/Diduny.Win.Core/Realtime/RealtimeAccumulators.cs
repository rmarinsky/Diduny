namespace Diduny.Win.Core.Realtime;

// Port of: RealtimeVoiceAccumulator (Diduny/App/AppDelegate+Recording.swift)
/// <summary>The dictation text of a realtime session: final tokens append, non-final tokens are the latest snapshot.</summary>
public sealed class RealtimeVoiceAccumulator
{
    private readonly Lock gate = new();
    private string finalText = string.Empty;
    private string provisionalText = string.Empty;

    public void Process(IReadOnlyList<RealtimeToken> tokens)
    {
        lock (gate)
        {
            var latestProvisional = string.Empty;
            var receivedFinal = false;
            foreach (var token in tokens)
            {
                if (token.Text.Length == 0)
                {
                    continue;
                }

                if (token.IsFinal)
                {
                    finalText += token.Text;
                    receivedFinal = true;
                }
                else
                {
                    latestProvisional += token.Text;
                }
            }

            if (latestProvisional.Length > 0)
            {
                provisionalText = latestProvisional;
            }
            else if (receivedFinal)
            {
                provisionalText = string.Empty;
            }
        }
    }

    /// <summary>No-op on the Mac too: pause-based formatting was removed.</summary>
    public void MarkSegmentBoundary()
    {
    }

    public string BestText(bool includeProvisional = true)
    {
        lock (gate)
        {
            return (includeProvisional ? finalText + provisionalText : finalText).Trim();
        }
    }
}

// Port of: RealtimeTranslationAccumulator (Diduny/App/AppDelegate+TranslationRecording.swift)
/// <summary>The output of a voice translation session plus the spoken words (for switching the output).</summary>
public sealed class RealtimeTranslationAccumulator(string targetLanguage)
{
    private readonly Lock gate = new();
    private string finalTranslatedText = string.Empty;
    private string provisionalTranslatedText = string.Empty;
    private string finalOriginalText = string.Empty;
    private string provisionalOriginalText = string.Empty;

    public void Process(IReadOnlyList<RealtimeToken> tokens)
    {
        lock (gate)
        {
            var latestTranslated = string.Empty;
            var latestOriginal = string.Empty;
            foreach (var token in tokens)
            {
                if (token.Text.Length == 0)
                {
                    continue;
                }

                var status = token.TranslationStatus?.ToLowerInvariant();
                if (!token.IsTranslationOutput)
                {
                    if (token.IsFinal)
                    {
                        finalOriginalText += token.Text;
                    }
                    else
                    {
                        latestOriginal += token.Text;
                    }
                }

                // Speech already in the target language is not translated: keep it, in provider order.
                if ((token.Language is not null && token.Language != targetLanguage) || status is not ("translation" or "none"))
                {
                    continue;
                }

                if (token.IsFinal)
                {
                    finalTranslatedText += token.Text;
                }
                else
                {
                    latestTranslated += token.Text;
                }
            }

            provisionalTranslatedText = latestTranslated;
            provisionalOriginalText = latestOriginal;
        }
    }

    public string OriginalText()
    {
        lock (gate)
        {
            return (finalOriginalText + provisionalOriginalText).Trim();
        }
    }

    /// <summary>No-op on the Mac too: pause-based formatting was removed.</summary>
    public void MarkSegmentBoundary()
    {
    }

    public string BestText(bool includeProvisional = true)
    {
        lock (gate)
        {
            return (includeProvisional ? finalTranslatedText + provisionalTranslatedText : finalTranslatedText).Trim();
        }
    }
}
