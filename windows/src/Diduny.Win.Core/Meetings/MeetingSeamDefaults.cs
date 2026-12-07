using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Meetings;

/// <summary>No call detector: never in a call, never raises <see cref="ICallActivity.Changed"/>.</summary>
public sealed class NoCallActivity : ICallActivity
{
    public static readonly NoCallActivity Instance = new();

    public bool IsCallActive => false;

    public event Action<CallEvent>? Changed
    {
        add { }
        remove { }
    }
}

/// <summary>No tray work board: every call does nothing.</summary>
public sealed class NoProcessingBoard : IProcessingBoard
{
    public static readonly NoProcessingBoard Instance = new();

    public void Start(Guid recordingId, WorkKind kind, WorkLane lane)
    {
    }

    public void Update(Guid recordingId, WorkKind kind, double? fraction)
    {
    }

    public void Finish(Guid recordingId, WorkKind kind)
    {
    }
}

/// <summary>No speaker labels: returns the text and segments unchanged.</summary>
public sealed class PassThroughSpeakerLabeler : IMeetingSpeakerLabeler
{
    public static readonly PassThroughSpeakerLabeler Instance = new();

    public Task<(string Text, IReadOnlyList<TimedTranscriptSegment> Segments)> LabelAsync(
        Recording recording,
        string text,
        IReadOnlyList<TimedTranscriptSegment> segments,
        CancellationToken cancellationToken) =>
        Task.FromResult((text, segments));
}
