using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Meetings.Translation;

// Port of: TranslatePlan (Diduny/Core/Providers/MeetingStopPlan.swift). TranslatePart is MeetingTranscriptPart here
// (LiveText = .live, AfterStop = .afterStop).
/// <summary>The parts of a Translate meeting's saved text after an engine switch, in time order (spec 11 section 4.5).</summary>
public static class TranslatePlan
{
    /// <summary><paramref name="liveTexts"/>[i] is the live (translated) text of span i. Empty when the whole recording
    /// must be translated in one go: after skipped chunks, frame offsets no longer match the stitched file.</summary>
    public static IReadOnlyList<MeetingTranscriptPart> Plan(
        IReadOnlyList<MeetingEngineSpan> history,
        IReadOnlyDictionary<int, string> liveTexts,
        string afterStopEngine,
        int totalFrames,
        double sampleRate,
        int skippedChunks)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(liveTexts);
        if (skippedChunks != 0 || sampleRate <= 0)
        {
            return [];
        }

        var parts = new List<MeetingTranscriptPart>();
        void AddAudio(int start, int end, string engine)
        {
            if (end > start)
            {
                parts.Add(new MeetingTranscriptPart.AfterStop(
                    new AudioTrimRange { StartSeconds = start / sampleRate, EndSeconds = end / sampleRate },
                    engine));
            }
        }

        for (var index = 0; index < history.Count; index++)
        {
            var span = history[index];
            var end = index + 1 < history.Count ? history[index + 1].StartFrame : totalFrames;
            if (end <= span.StartFrame)
            {
                continue;
            }

            if (!span.Target.IsLive)
            {
                AddAudio(span.StartFrame, end, span.Target.Engine);
                continue;
            }

            if (liveTexts.TryGetValue(index, out var text) && text.Length > 0)
            {
                parts.Add(new MeetingTranscriptPart.LiveText(text));
            }

            if (span.FailedAtFrame is { } failed)
            {
                AddAudio(Math.Max(failed, span.StartFrame), end, afterStopEngine);
            }
        }

        return parts;
    }
}
