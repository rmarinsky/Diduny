using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Meetings.Speakers;

/// <summary>"Me" and "Others" in the UI language at labelling time (Q34: stored localized, as on the Mac).</summary>
public sealed record SpeakerSideNames(string Me, string Others);

// Port of: LocalSpeakerLabelService.label (Diduny/Core/Services/LocalSpeakerLabelService.swift), rule A only: no voice
// detection, so a recording without a tracks file keeps its transcript (spec 11 section 6.1).
/// <summary>
/// Me / Others from the meeting's 2-channel file. The queue calls it after a local engine transcribed a meeting
/// (spec 11 section 6.2). Never throws: any failure returns the transcript as it was.
/// </summary>
public sealed class MeetingSpeakerLabeler(Func<Guid, string?> tracksPath, Func<SpeakerSideNames> names) : IMeetingSpeakerLabeler
{
    public async Task<(string Text, IReadOnlyList<TimedTranscriptSegment> Segments)> LabelAsync(
        Recording recording,
        string text,
        IReadOnlyList<TimedTranscriptSegment> segments,
        CancellationToken cancellationToken)
    {
        var unchanged = (text, segments);
        if (recording.Type is not (RecordingType.Meeting or RecordingType.FileTranscription) || segments.Count == 0)
        {
            return unchanged;
        }

        try
        {
            if (tracksPath(recording.Id) is not { } path)
            {
                return unchanged;
            }

            var trim = recording.TrimRange;
            var envelope = await Task.Run(() => MeetingTracksReader.Read(path, trim), cancellationToken).ConfigureAwait(false);
            var sides = SpeakerLabeling.Sides(segments, envelope);
            var side = names();
            var labelled = SpeakerLabeling.LabelByTracks(segments, sides, side.Me, side.Others);
            if (!labelled.Any(s => s.Speaker is not null))
            {
                return unchanged;
            }

            Log.Transcription.Info($"speaker labels id={recording.Id} segments={labelled.Count} me={sides.Count(s => s == SpeakerLabeling.Side.Microphone)}");
            return (DiarizedTranscriptFormatter.Format(labelled), labelled);
        }
        catch (Exception ex)
        {
            // The message may hold a path: log the type only.
            Log.Transcription.Warning($"speaker labels skipped id={recording.Id} {Log.Error(ex)}");
            return unchanged;
        }
    }
}
