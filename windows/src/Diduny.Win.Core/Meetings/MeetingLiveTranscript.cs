using Diduny.Win.Core.Library;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Meetings;

// Port of: LiveTranscriptStore (Diduny/Core/Models/LiveTranscriptStore.swift): processTokens, appendFinalToken,
// markSegmentBoundary, commitProvisional, finalTranscriptText.
/// <summary>The live meeting text: final tokens join turns per speaker, non-final tokens are the latest snapshot.
/// Thread-safe (tokens come from the socket thread).</summary>
public sealed class MeetingLiveTranscript
{
    private readonly Lock gate = new();
    private readonly List<TranscriptSegment> segments = [];
    private string provisionalText = string.Empty;
    private string? provisionalSpeaker;
    private bool forceNewSegment;

    /// <summary>False for engines without diarization: lines carry no speaker label.</summary>
    public bool SpeakerLabels { get; init; } = true;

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

    public void Process(IReadOnlyList<RealtimeToken> tokens)
    {
        lock (gate)
        {
            var finals = tokens.Where(t => t.IsFinal).ToList();
            var nonFinals = tokens.Where(t => !t.IsFinal).ToList();
            foreach (var token in finals)
            {
                AppendFinal(token);
            }

            if (nonFinals.Count > 0)
            {
                provisionalText = string.Concat(nonFinals.Select(t => t.Text));
                provisionalSpeaker = nonFinals[0].Speaker;
            }
            else if (finals.Count > 0)
            {
                provisionalText = string.Empty;
                provisionalSpeaker = null;
            }
        }
    }

    public void MarkSegmentBoundary()
    {
        lock (gate)
        {
            forceNewSegment = segments.Count > 0;
        }
    }

    /// <summary>Text still provisional stays as a turn (Stop, a dropped session).</summary>
    public void CommitProvisional()
    {
        lock (gate)
        {
            if (string.IsNullOrWhiteSpace(provisionalText))
            {
                return;
            }

            AppendFinal(new RealtimeToken(provisionalText, isFinal: true, speaker: provisionalSpeaker));
            provisionalText = string.Empty;
            provisionalSpeaker = null;
        }
    }

    /// <summary><c>[mm:ss] Speaker N: text</c> turns split by an empty line (Swift <c>finalTranscriptText</c>).</summary>
    public string FinalTranscriptText
    {
        get
        {
            lock (gate)
            {
                return TimedTranscriptRenderer.Render(Segments(), string.Empty).Trim();
            }
        }
    }

    /// <summary>The plain final text without timestamps or speakers (for cleanup when no speaker was detected).</summary>
    public string PlainText
    {
        get
        {
            lock (gate)
            {
                return string.Join(" ", segments.Select(s => s.Text.Trim()).Where(t => t.Length > 0));
            }
        }
    }

    public bool HasSpeakers
    {
        get
        {
            lock (gate)
            {
                return SpeakerLabels && segments.Any(s => !string.IsNullOrWhiteSpace(s.Speaker));
            }
        }
    }

    /// <summary>The turns as library segments.</summary>
    public IReadOnlyList<TimedTranscriptSegment> TimedSegments
    {
        get
        {
            lock (gate)
            {
                return Segments();
            }
        }
    }

    private List<TimedTranscriptSegment> Segments() =>
    [
        .. segments
            .Where(s => s.Text.Trim().Length > 0)
            .Select(s => new TimedTranscriptSegment
            {
                StartMilliseconds = s.StartMs,
                EndMilliseconds = s.Tokens.Count > 0 && s.Tokens[^1].EndMs > 0 ? s.Tokens[^1].EndMs : null,
                Speaker = SpeakerLabels ? s.Speaker : null,
                Text = s.Text.Trim(),
            }),
    ];

    private void AppendFinal(RealtimeToken token)
    {
        if (!forceNewSegment && segments.Count > 0 && segments[^1].Speaker == token.Speaker)
        {
            segments[^1].Append(token);
            return;
        }

        forceNewSegment = false;
        segments.Add(new TranscriptSegment(token.Speaker, [token], token.StartMs));
    }
}
