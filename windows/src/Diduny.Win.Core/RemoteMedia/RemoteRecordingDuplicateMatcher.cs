using System.Globalization;
using System.Text;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.RemoteMedia;

// Port of: RemoteRecordingDuplicateMatcher (Diduny/Core/Services/RemoteMediaService.swift)
/// <summary>
/// The second duplicate check of a YouTube item after its metadata (spec 14 section 4.3): the same provider and media
/// id, or, for an older row with no <c>remoteSource</c>, the same title (extension, case, diacritics and repeated spaces
/// ignored) and a duration within 2 s.
/// </summary>
public static class RemoteRecordingDuplicateMatcher
{
    public static bool Matches(Recording recording, RemoteMediaSourceMetadata metadata, double durationSeconds)
    {
        if (recording.Type != RecordingType.FileTranscription
            || (string.IsNullOrEmpty(recording.TranscriptionText) && (recording.SourceCaptionArtifacts?.Count ?? 0) == 0))
        {
            return false;
        }

        if (recording.RemoteSource is { } remote)
        {
            return remote.Provider == metadata.Provider && remote.MediaId == metadata.MediaId;
        }

        if (recording.SourceFileName is not { } sourceFileName)
        {
            return false;
        }

        return NormalizedTitle(sourceFileName) == NormalizedTitle(metadata.Title)
            && Math.Abs(recording.DurationSeconds - durationSeconds) <= 2;
    }

    internal static string NormalizedTitle(string value)
    {
        var folded = DeletingPathExtension(value).Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(folded.Length);
        foreach (var c in folded)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        var words = builder.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words).Trim();
    }

    // NSString.deletingPathExtension on the last path component: a dot that is not the first character and an
    // extension without spaces.
    private static string DeletingPathExtension(string value)
    {
        var componentStart = value.LastIndexOf('/') + 1;
        var dot = value.LastIndexOf('.');
        if (dot <= componentStart || dot == value.Length - 1 || value.AsSpan(dot + 1).ContainsAny(" \t"))
        {
            return value;
        }

        return value[..dot];
    }
}
