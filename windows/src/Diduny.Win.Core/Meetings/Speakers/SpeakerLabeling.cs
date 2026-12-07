using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Meetings.Speakers;

// Port of: SpeakerLabeling (Diduny/Core/Services/SpeakerLabeling.swift), rule A only (the louder channel → "Me" /
// "Others"). Rule B (voice detection, voice profile, "Speaker N (room/remote)") is deferred (spec 11 section 0.3, Q33).
/// <summary>Who said each segment of a local (Whisper, Parakeet) meeting transcript.</summary>
public static class SpeakerLabeling
{
    public enum Side
    {
        Microphone,
        System,
    }

    // Port of: SpeakerLabeling.sides(for:envelope:)
    /// <summary>The louder channel during each segment. A tie keeps the previous segment's side; the first tie is System.</summary>
    public static IReadOnlyList<Side> Sides(IReadOnlyList<TimedTranscriptSegment> segments, MeetingTracksReader.Envelope envelope)
    {
        var previous = Side.System;
        var sides = new Side[segments.Count];
        for (var index = 0; index < segments.Count; index++)
        {
            var (start, end) = Bounds(index, segments);
            var from = (int)(start * envelope.FramesPerSecond);
            var to = (int)Math.Ceiling(end * envelope.FramesPerSecond);
            var micEnergy = Sum(envelope.Mic, from, to);
            var systemEnergy = Sum(envelope.System, from, to);
            if (micEnergy != systemEnergy)
            {
                previous = micEnergy > systemEnergy ? Side.Microphone : Side.System;
            }

            sides[index] = previous;
        }

        return sides;
    }

    // Port of: SpeakerLabeling.labelByTracks(_:sides:mic:system:voiceProfile:) with no voice detection.
    /// <summary>
    /// "Me" for the microphone side, "Others" for the system side; a segment beyond <paramref name="sides"/> is "Others".
    /// The labels come in the UI language at labelling time (Mac <c>String(localized:)</c>, Q34).
    /// </summary>
    public static IReadOnlyList<TimedTranscriptSegment> LabelByTracks(
        IReadOnlyList<TimedTranscriptSegment> segments, IReadOnlyList<Side> sides, string me, string others) =>
        [.. segments.Select((segment, index) =>
            segment.WithSpeaker((index < sides.Count ? sides[index] : Side.System) == Side.Microphone ? me : others))];

    public static TimedTranscriptSegment WithSpeaker(this TimedTranscriptSegment segment, string speaker) =>
        segment with { Speaker = speaker };

    /// <summary>Segment span in seconds; a missing end runs to the next segment's start (or 1 s); never before the start.</summary>
    private static (double Start, double End) Bounds(int index, IReadOnlyList<TimedTranscriptSegment> segments)
    {
        var segment = segments[index];
        var start = segment.StartMilliseconds / 1000.0;
        var fallbackEnd = index + 1 < segments.Count ? segments[index + 1].StartMilliseconds / 1000.0 : start + 1;
        var end = segment.EndMilliseconds is { } ms ? ms / 1000.0 : fallbackEnd;
        return (start, Math.Max(end, start));
    }

    private static float Sum(IReadOnlyList<float> values, int from, int to)
    {
        var lower = Math.Min(Math.Max(0, from), values.Count);
        var upper = Math.Min(Math.Max(lower, to), values.Count);
        float sum = 0;
        for (var i = lower; i < upper; i++)
        {
            sum += values[i];
        }

        return sum;
    }
}
