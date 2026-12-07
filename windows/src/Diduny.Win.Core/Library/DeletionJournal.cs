using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Library;

// Port of: RecordingDeletionStagedFile (Diduny/Core/Storage/RecordingsLibraryStorage.swift)
public sealed record RecordingDeletionStagedFile
{
    public required string OriginalPath { get; init; }

    public required string StagedPath { get; init; }
}

// Port of: RecordingDeletionRecovery (Diduny/Core/Storage/RecordingsLibraryStorage.swift)
/// <summary>
/// <c>recordings_delete_recovery.json</c> and <c>recordings_delete_commit.json</c> (spec 08 section 6). Paths are
/// absolute. <see cref="Batches"/> is the batch list before the delete (P9, spec 14 section 13);
/// <see cref="DeferredBatchArtifactPaths"/> are downloaded YouTube checkpoints the commit removes (temp root only).
/// </summary>
public sealed record RecordingDeletionRecovery
{
    public required IReadOnlyList<Recording> Recordings { get; init; }

    public IReadOnlyList<TranscriptionBatch>? Batches { get; init; }

    public required IReadOnlyList<RecordingDeletionStagedFile> StagedFiles { get; init; }

    public IReadOnlyList<string>? DeferredBatchArtifactPaths { get; init; }

    public bool? RollbackApplied { get; init; }

    public RecordingDeletionRecovery AppliedRollback() => this with { RollbackApplied = true };
}

/// <summary>Path checks of the delete journal (spec 08 section 6): only <c>Recordings\</c> and <c>InProgressRecordings\</c>.</summary>
public static class DeletionJournalPaths
{
    // Port of: RecordingsLibraryStorage.isOwnedStagedDeletionPath (Diduny/Core/Storage/RecordingsLibraryStorage.swift)
    /// <summary>A staged name <c>.&lt;name&gt;.deleting-&lt;uuid&gt;</c> directly inside one of the two owned folders.</summary>
    public static bool IsOwnedStagedPath(string path, AppPaths paths) =>
        ParentIsOwned(path, paths, out var name) && name.StartsWith('.') && name.Contains(".deleting-", StringComparison.Ordinal);

    /// <summary>
    /// Windows addition: the original path a rollback moves a file back to must also be directly inside an owned folder
    /// and must not be a staged name (the Mac does not check originals).
    /// </summary>
    public static bool IsOwnedOriginalPath(string path, AppPaths paths) =>
        ParentIsOwned(path, paths, out var name) && name.Length > 0 && !name.Contains(".deleting-", StringComparison.Ordinal)
        && name != "." && name != "..";

    private static bool ParentIsOwned(string path, AppPaths paths, out string name)
    {
        name = string.Empty;
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        // A trailing separator would make the folder itself look like its own child.
        if (!string.Equals(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), full, StringComparison.Ordinal))
        {
            return false;
        }

        var parent = Path.GetDirectoryName(full);
        if (parent is null)
        {
            return false;
        }

        name = Path.GetFileName(full);
        string[] allowed = [Path.GetFullPath(paths.RecordingsDirectory), Path.GetFullPath(paths.InProgressRecordingsDirectory)];
        var parentFull = parent;
        return allowed.Any(a => string.Equals(a.TrimEnd(Path.DirectorySeparatorChar), parentFull, FsItem.PathComparison));
    }
}
