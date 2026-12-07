namespace Diduny.Win.Core.Library.Versions;

// Port of: RecordingVersions (Diduny/Features/RecordingsLibrary/RecordingResultView.swift)
/// <summary>The transcript versions of one recording as the result block shows them (spec 12 section 9.2).</summary>
public sealed class RecordingVersions
{
    public RecordingVersions(Recording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);

        // Swift sorted(by: >) is not stable; equal dates keep the stored order here (newest written last → first).
        var all = recording.ResolvedTranscriptHistory
            .Select((version, index) => (version, index))
            .OrderByDescending(p => p.version.CreatedAt)
            .ThenByDescending(p => p.index)
            .Select(p => p.version)
            .ToList();
        Originals = [.. all.Where(v => v.Kind != TranscriptVersion.VersionKind.Translation)];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Translations = [.. all
            .Where(v => v.Kind == TranscriptVersion.VersionKind.Translation)
            .Where(v => seen.Add(v.TargetLanguageCode ?? string.Empty))
            .OrderBy(v => v.CreatedAt)];
    }

    /// <summary>Original runs, newest first. The first is current.</summary>
    public IReadOnlyList<TranscriptVersion> Originals { get; }

    /// <summary>The newest translation per target language, oldest first.</summary>
    public IReadOnlyList<TranscriptVersion> Translations { get; }

    public TranscriptVersion? Current => Originals.Count > 0 ? Originals[0] : null;

    public int PreviousCount => Math.Max(0, Originals.Count - 1);

    /// <summary>
    /// The version on screen: the translation of <paramref name="tab"/> (a language code; null = Original), else the
    /// picked earlier version, else the current one.
    /// </summary>
    public TranscriptVersion? Shown(string? tab, Guid? viewedVersionId) =>
        (tab is null ? null : Translations.FirstOrDefault(v => v.TargetLanguageCode == tab))
        ?? Originals.FirstOrDefault(v => v.Id == viewedVersionId)
        ?? Current;

    public bool HasTranslation(string languageCode) => Translations.Any(v => v.TargetLanguageCode == languageCode);
}

// Port of: ClipboardCopyBehavior + Recording.RecordingType.clipboardCopyBehavior + ClipboardService.preparedText
/// <summary>Copy cleanup (spec 12 section 9.4): voice, translation and file text trimmed; meeting text raw.</summary>
public static class RecordingCopyText
{
    public static string Prepare(string text, RecordingType type)
    {
        ArgumentNullException.ThrowIfNull(text);
        return type.IsMeetingLike() ? text : text.Trim();
    }
}
