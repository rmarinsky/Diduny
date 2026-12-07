namespace Diduny.Win.Core.Library.Trim;

// Port of: RecordingTrimNavigation (Diduny/Features/Main/RecordingTrimNavigation.swift)
/// <summary>
/// Guards navigation that would remove the open trim editor (list selection, Transcribe, Close). Windows: the guard
/// is async because the "Save changes?" ContentDialog is async (the Mac shows a modal alert).
/// </summary>
public sealed class RecordingTrimNavigation
{
    /// <summary>Set while the editor is open; returns false for "Keep editing".</summary>
    public Func<Task<bool>>? CanLeave { get; set; }

    public bool IsEditing => CanLeave is not null;

    public Task<bool> RequestLeaveAsync() => CanLeave?.Invoke() ?? Task.FromResult(true);
}

/// <summary>Port of: Recording.canTrimAudio (Diduny/Core/Models/Recording.swift).</summary>
public static class RecordingTrimRules
{
    /// <summary>Attached audio, a finite positive duration, not recording, needing recovery or processing.</summary>
    public static bool CanTrimAudio(this Recording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        return recording.HasAttachedAudio && double.IsFinite(recording.DurationSeconds) && recording.DurationSeconds > 0
            && !recording.Status.IsInProgressCapture() && recording.Status != ProcessingStatus.Processing;
    }

    /// <summary>The saved range when it is valid for the recording; null for the full original.</summary>
    public static AudioTrimRange? ValidTrimRange(this Recording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        return recording.TrimRange is { } range && range.IsValid(recording.DurationSeconds) ? range : null;
    }

    /// <summary>A version made for another range than the current one gets the stale note (spec 12 section 9.1).</summary>
    public static bool IsStale(TranscriptVersion version, Recording recording)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(recording);
        return version.SourceTrimRange != recording.TrimRange;
    }
}
