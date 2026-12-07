using System.Text;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Tests.Batches;

internal static class BatchTestSupport
{
    public static readonly DateTimeOffset Epoch1700 = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

    /// <summary>Records with lists compare by reference; the stored JSON compares by value.</summary>
    public static string Json<T>(T value) => Encoding.UTF8.GetString(LibraryJson.Serialize(value));

    public static YouTubeRemoteMediaSource YouTube(string id) =>
        new(id, new Uri("https://www.youtube.com/watch?v=" + id));

    public static string TempFile(string name) => Path.Combine(Path.GetTempPath(), name);

    public static Recording FileRecording(
        Guid? id = null,
        string title = "Title",
        ProcessingStatus status = ProcessingStatus.Transcribed,
        string? transcript = "Transcript",
        double duration = 60) => new()
        {
            Id = id ?? Guid.NewGuid(),
            CreatedAt = Epoch1700,
            Type = RecordingType.FileTranscription,
            AudioFileName = $"{id}.m4a",
            DurationSeconds = duration,
            FileSizeBytes = 42,
            Status = status,
            TranscriptionText = transcript,
            SourceFileName = title,
        };
}
