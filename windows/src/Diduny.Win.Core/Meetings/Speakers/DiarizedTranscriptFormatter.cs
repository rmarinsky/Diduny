using System.Text;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Meetings.Speakers;

// Port of: DiarizedTranscriptFormatter.format(labelledSegments:) and its helpers (Diduny/Core/Models/JobModels.swift).
// The token formatters of the same Swift type are not ported here; the cloud path builds its text elsewhere.
public static class DiarizedTranscriptFormatter
{
    /// <summary>Port of: DiarizedTranscriptFormatter.sameSpeakerGapThresholdMs.</summary>
    public const int SameSpeakerGapThresholdMs = 2500;

    private const string NoSpaceBefore = ".,!?;:%)]}";
    private const string NoSpaceAfter = "([{$";

    /// <summary>
    /// Local transcripts labelled by <see cref="SpeakerLabeling"/>: <c>[timestamp] Label: text</c> lines joined by an
    /// empty line; consecutive segments of one speaker merge when the gap is ≤ 2500 ms. Labels print as they are.
    /// </summary>
    public static string Format(IReadOnlyList<TimedTranscriptSegment> labelledSegments)
    {
        var lines = new List<Line>();
        foreach (var segment in labelledSegments)
        {
            var text = CleanedSegmentText(segment.Text);
            if (text.Length == 0)
            {
                continue;
            }

            if (lines.Count > 0 && lines[^1] is var last && last.Speaker == segment.Speaker
                && segment.StartMilliseconds - (last.EndMs ?? last.StartMs) <= SameSpeakerGapThresholdMs)
            {
                lines[^1] = last with { Text = AppendedText(last.Text, text), EndMs = segment.EndMilliseconds ?? last.EndMs };
            }
            else
            {
                lines.Add(new Line(segment.Speaker, segment.StartMilliseconds, segment.EndMilliseconds, text));
            }
        }

        return string.Join("\n\n", lines.Select(l =>
            $"[{new TimedTranscriptSegment { StartMilliseconds = l.StartMs, Text = string.Empty }.TimestampLabel}] {l.Speaker ?? "Unknown"}: {l.Text}"));
    }

    private static string CleanedSegmentText(string text) => text.Replace("\n", " ", StringComparison.Ordinal).Trim();

    private static string AppendedText(string current, string next) =>
        ShouldInsertSpaceBetween(current, next) ? current + " " + next : current + next;

    private static bool ShouldInsertSpaceBetween(string current, string next)
    {
        if (current.Length == 0 || next.Length == 0)
        {
            return false;
        }

        var last = Rune.GetRuneAt(current, current.Length - (char.IsLowSurrogate(current[^1]) && current.Length > 1 ? 2 : 1));
        var first = Rune.GetRuneAt(next, 0);
        if (Rune.IsWhiteSpace(last) || Rune.IsWhiteSpace(first))
        {
            return false;
        }

        if (first.IsAscii && NoSpaceBefore.Contains((char)first.Value, StringComparison.Ordinal))
        {
            return false;
        }

        return !(last.IsAscii && NoSpaceAfter.Contains((char)last.Value, StringComparison.Ordinal));
    }

    private sealed record Line(string? Speaker, int StartMs, int? EndMs, string Text);
}
