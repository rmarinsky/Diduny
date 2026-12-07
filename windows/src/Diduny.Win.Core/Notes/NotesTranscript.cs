using System.Globalization;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Notes;

// Port of: NotesTranscript (Diduny/Core/Notes/RecordingNote.swift)
/// <summary>
/// Where the model gets the transcript: lines of about 30 seconds prefixed with <c>[mm:ss]</c>, or the plain text when
/// the recording has no timed segments.
/// </summary>
public static class NotesTranscript
{
    public static string Text(Recording recording)
    {
        if (recording.TranscriptSegments is not { Count: > 0 } segments)
        {
            return recording.TranscriptionText ?? string.Empty;
        }

        var lines = new List<string>();
        int? start = null;
        var words = new List<string>();
        void Flush()
        {
            if (start is not { } s || words.Count == 0)
            {
                return;
            }

            var seconds = s / 1000;
            lines.Add(string.Format(CultureInfo.InvariantCulture, "[{0:00}:{1:00}] ", seconds / 60, seconds % 60)
                + string.Join(' ', words).Trim(' '));
        }

        foreach (var segment in segments)
        {
            start ??= segment.StartMilliseconds;
            var speaker = segment.SpeakerLabel is { } label ? label + ": " : string.Empty;
            words.Add(speaker + segment.Text.Trim(' '));
            if ((segment.EndMilliseconds ?? segment.StartMilliseconds) - (start ?? 0) >= 30_000)
            {
                Flush();
                start = null;
                words.Clear();
            }
        }

        Flush();
        return string.Join('\n', lines);
    }

    public static bool HasTranscript(Recording recording) => !string.IsNullOrWhiteSpace(recording.TranscriptionText);

    public static bool HasTimes(Recording recording) => recording.TranscriptSegments is { Count: > 0 };

    /// <summary>"12:40" or "1:02:05" to seconds.</summary>
    public static double? Seconds(string time)
    {
        var parts = time.Trim('[', ']', ' ').Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? (int?)v : null)
            .Where(v => v is not null)
            .Select(v => v!.Value)
            .ToList();
        if (parts.Count is < 2 or > 3)
        {
            return null;
        }

        return parts.Aggregate(0, (sum, v) => (sum * 60) + v);
    }
}

// Port of: NotesTemplate.defaultPrompt (Diduny/Core/Notes/RecordingNote.swift). The prompt stays English, as on the Mac.
public static class NotesPrompts
{
    public static string DefaultPrompt(NotesTemplate template) => template switch
    {
        NotesTemplate.OneOnOne => """
            You write notes for a one-on-one conversation from its transcript.
            Write in {language}. Use only what was said in the transcript. If something was not said, do not add it.
            People in the meeting: {people}. Spell their names this way. Terms: {terms}.

            Summary: 2 to 3 sentences on how the person is doing and what they need.
            Topics: what was talked about, a few words each.
            Decisions: what the two people agreed on.
            Action items: who does what, only when the transcript says who. Write a deadline only if it was said.
            Open questions: what is still open between them.

            Leave out small talk. Do not judge the person.
            """,
        NotesTemplate.Interview => """
            You write notes for an interview from its transcript.
            Write in {language}. Use only what was said in the transcript. If something was not said, do not add it.
            People in the meeting: {people}. Spell their names this way. Terms: {terms}.

            Summary: 2 to 4 sentences on what the candidate said about their experience.
            Topics: the subjects covered, a few words each.
            Decisions: next steps that were agreed, if any.
            Action items: who does what after the interview, only when the transcript says who.
            Open questions: questions that the candidate or the interviewer left open.

            Record what was said. Do not rate or judge the candidate.
            """,
        NotesTemplate.VoiceNote => """
            You write notes from a voice note that one person dictated.
            Write in {language}. Use only what was said. If something was not said, do not add it.
            Terms: {terms}.

            Summary: 1 to 2 sentences.
            Points: the separate ideas, one each.
            Action items: tasks the speaker set for themselves, with an empty owner.

            Leave out repeated points and filler.
            """,
        _ => """
            You write notes for a meeting from its transcript.
            Write in {language}. Use only what was said in the transcript. If something was not said, do not add it.
            People in the meeting: {people}. Spell their names this way. Terms: {terms}.

            Summary: 2 to 4 sentences on what the meeting was about and how it ended.
            Topics: the subjects discussed, a few words each.
            Decisions: only what the group agreed on. A proposal that nobody answered is not a decision.
            Action items: one each, with the owner only if the transcript says who does the task. Write a deadline only if it was said. A status update on ongoing work is not an action item.
            Open questions: questions that were raised and not answered.

            Leave out greetings, small talk and repeated points.
            """,
    };
}
