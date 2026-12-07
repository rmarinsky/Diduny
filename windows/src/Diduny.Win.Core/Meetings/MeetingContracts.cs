using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Meetings;

/// <summary>Plain meeting or Translate meeting. One meeting runs at a time.</summary>
public enum MeetingKind { Meeting, Translation }

/// <summary>How a meeting starts: shortcut, tile, tray, prompt. Null fields read Settings › Modes.</summary>
public sealed record MeetingStartRequest(
    MeetingKind Kind = MeetingKind.Meeting,
    MeetingSegment? Segment = null,
    string? EngineOverride = null,
    TranslationLanguagePair? Pair = null);

// Port of: DetectedMeeting.Client (Diduny/Core/Services/MeetingJoinMonitor.swift)
public enum CallClient { Zoom, Teams, GoogleMeet, Webex, SlackHuddle, FaceTime }

public enum CallEventKind { Joined, Ended }

public sealed record CallEvent(CallEventKind Kind, CallClient Client, string DisplayName);

/// <summary>The call detector. IsCallActive holds the meeting silence stop (spec 11 section 8).</summary>
public interface ICallActivity
{
    bool IsCallActive { get; }

    event Action<CallEvent>? Changed;
}

// Port of: ProcessingBoard.Work.Kind / Lane (Diduny/Core/Services/ProcessingBoard.swift), without notes (P7).
public enum WorkKind { Transcription, Translation }

public enum WorkLane { OnThisPc, Cloud }

/// <summary>The tray "Working on" rows. Any thread.</summary>
public interface IProcessingBoard
{
    void Start(Guid recordingId, WorkKind kind, WorkLane lane);

    /// <summary><paramref name="fraction"/> 0...1, or null when unknown.</summary>
    void Update(Guid recordingId, WorkKind kind, double? fraction);

    void Finish(Guid recordingId, WorkKind kind);
}

/// <summary>Me / Others from the tracks file (spec 11 section 6). Never throws; returns the input when it cannot label.</summary>
public interface IMeetingSpeakerLabeler
{
    Task<(string Text, IReadOnlyList<TimedTranscriptSegment> Segments)> LabelAsync(
        Recording recording,
        string text,
        IReadOnlyList<TimedTranscriptSegment> segments,
        CancellationToken cancellationToken);
}
