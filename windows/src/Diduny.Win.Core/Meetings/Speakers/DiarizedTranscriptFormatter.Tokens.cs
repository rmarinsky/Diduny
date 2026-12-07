using System.Globalization;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Meetings.Speakers;

// Port of: DiarizedTranscriptFormatter.format(tokens:fallbackText:insertsSpacesBetweenTokens:) and
// timedSegments(tokens:preserveTokenBoundaries:insertsSpacesBetweenTokens:) (Diduny/Core/Models/JobModels.swift).
public static partial class DiarizedTranscriptFormatter
{
    /// <summary>
    /// A cloud job's tokens as <c>[timestamp] Speaker N: text</c> lines joined by an empty line. A new line starts on a
    /// new speaker or a gap above 2500 ms. Tokens with no speaker and no time give <paramref name="fallbackText"/>.
    /// </summary>
    public static string Format(IReadOnlyList<JobTranscriptionToken> tokens, string fallbackText, bool insertsSpacesBetweenTokens = false)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var segments = BuildSegments(tokens, insertsSpacesBetweenTokens);
        if (segments.Count == 0)
        {
            return fallbackText;
        }

        var formatted = string.Join("\n\n", segments
            .Select(s => (s, Text: CleanedSegmentText(s.Text)))
            .Where(p => p.Text.Length > 0)
            .Select(p => $"[{Timestamp(p.s.StartMs)}] {SpeakerLabel(p.s.Speaker)}: {p.Text}"));
        return formatted.Length == 0 ? fallbackText : formatted;
    }

    /// <summary>The timed segments of a job: the provider's own segments, or phrases built from the tokens.</summary>
    public static IReadOnlyList<TimedTranscriptSegment> TimedSegments(
        IReadOnlyList<JobTranscriptionToken> tokens,
        bool preserveTokenBoundaries = false,
        bool insertsSpacesBetweenTokens = false)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var segments = preserveTokenBoundaries ? ProviderSegments(tokens) : PhraseSegments(tokens, insertsSpacesBetweenTokens);
        var result = new List<TimedTranscriptSegment>();
        foreach (var segment in segments)
        {
            var text = CleanedSegmentText(segment.Text);
            if (text.Length > 0)
            {
                result.Add(new TimedTranscriptSegment
                {
                    StartMilliseconds = segment.StartMs,
                    EndMilliseconds = segment.EndMs,
                    Speaker = segment.Speaker,
                    Text = text,
                });
            }
        }

        return result;
    }

    private static List<TokenSegment> ProviderSegments(IReadOnlyList<JobTranscriptionToken> tokens) =>
        [.. tokens.Where(t => t.StartMs is not null).Select(t => new TokenSegment(NormalizedSpeaker(t.Speaker), t.StartMs!.Value, t.EndMs, t.Text))];

    private static List<TokenSegment> PhraseSegments(IReadOnlyList<JobTranscriptionToken> tokens, bool insertsSpacesBetweenTokens)
    {
        var segments = new List<TokenSegment>();
        foreach (var token in tokens)
        {
            if (token.Text.Length == 0)
            {
                continue;
            }

            if (token.Text.Trim().Length == 0)
            {
                if (segments.Count == 0)
                {
                    continue;
                }

                var last = segments[^1];
                segments[^1] = last with { Text = last.Text + token.Text, EndMs = token.EndMs ?? last.EndMs };
                continue;
            }

            var speaker = NormalizedSpeaker(token.Speaker);
            if (token.StartMs is { } startMs && ShouldStartNewTimedSegment(speaker, startMs, segments.Count > 0 ? segments[^1] : null))
            {
                segments.Add(new TokenSegment(speaker, startMs, token.EndMs, token.Text));
            }
            else if (segments.Count > 0)
            {
                var last = segments[^1];
                segments[^1] = last with
                {
                    Text = insertsSpacesBetweenTokens ? AppendedText(last.Text, token.Text) : last.Text + token.Text,
                    EndMs = token.EndMs ?? last.EndMs,
                };
            }
            else if (token.StartMs is { } firstStart)
            {
                segments.Add(new TokenSegment(speaker, firstStart, token.EndMs, token.Text));
            }
        }

        return segments;
    }

    private static bool ShouldStartNewTimedSegment(string? speaker, int startMs, TokenSegment? previous)
    {
        if (previous is null || previous.Speaker != speaker)
        {
            return true;
        }

        var cleaned = CleanedSegmentText(previous.Text);
        if (cleaned.Length > 0 && IsPhraseTerminator(cleaned[^1]))
        {
            return true;
        }

        return previous.EndMs is { } previousEnd && startMs - previousEnd > SameSpeakerGapThresholdMs;
    }

    private static List<TokenSegment> BuildSegments(IReadOnlyList<JobTranscriptionToken> tokens, bool insertsSpacesBetweenTokens)
    {
        var segments = new List<TokenSegment>();
        if (!tokens.Any(t => t.Speaker is not null || t.StartMs is not null || t.EndMs is not null))
        {
            return segments;
        }

        foreach (var token in tokens)
        {
            if (token.Text.Length == 0)
            {
                continue;
            }

            if (token.Text.Trim().Length == 0)
            {
                if (segments.Count > 0)
                {
                    var tail = segments[^1];
                    segments[^1] = tail with
                    {
                        Text = tail.Text + token.Text,
                        EndMs = token.EndMs is { } wsEnd ? Math.Max(tail.EndMs ?? wsEnd, wsEnd) : tail.EndMs,
                    };
                }

                continue;
            }

            var speaker = NormalizedSpeaker(token.Speaker);
            var previous = segments.Count > 0 ? segments[^1] : null;
            var startMs = token.StartMs ?? previous?.EndMs ?? previous?.StartMs ?? 0;
            var endMs = token.EndMs ?? startMs;
            if (ShouldStartNewSegment(speaker, startMs, previous))
            {
                segments.Add(new TokenSegment(speaker, startMs, endMs, token.Text));
            }
            else
            {
                segments[^1] = previous! with
                {
                    Text = insertsSpacesBetweenTokens ? AppendedText(previous.Text, token.Text) : previous.Text + token.Text,
                    EndMs = Math.Max(previous.EndMs ?? endMs, endMs),
                };
            }
        }

        return segments;
    }

    private static bool ShouldStartNewSegment(string? speaker, int startMs, TokenSegment? previous) =>
        previous is null || previous.Speaker != speaker
        || (previous.EndMs is { } previousEnd && startMs - previousEnd > SameSpeakerGapThresholdMs);

    private static bool IsPhraseTerminator(char character) => character is '.' or '!' or '?' or '…';

    private static string? NormalizedSpeaker(string? speaker) => speaker?.Trim() is { Length: > 0 } trimmed ? trimmed : null;

    private static string SpeakerLabel(string? speaker) => speaker is null
        ? "Unknown"
        : speaker.StartsWith("speaker", StringComparison.OrdinalIgnoreCase) ? speaker : "Speaker " + speaker;

    private static string Timestamp(int milliseconds)
    {
        var totalSeconds = Math.Max(0, milliseconds) / 1000;
        var hours = totalSeconds / 3600;
        var minutes = totalSeconds % 3600 / 60;
        var seconds = totalSeconds % 60;
        return hours > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", hours, minutes, seconds)
            : string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", minutes, seconds);
    }

    private sealed record TokenSegment(string? Speaker, int StartMs, int? EndMs, string Text);
}
