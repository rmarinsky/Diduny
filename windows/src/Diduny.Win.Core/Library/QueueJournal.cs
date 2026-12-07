using System.Text.Json;
using System.Text.Json.Serialization;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Library;

// Port of: QueueJournal (Diduny/Core/Services/QueueJournal.swift)
/// <summary>
/// <c>processing_queue.json</c> (spec 08 section 7.2): queued transcriptions that survive a restart. A cloud item keeps
/// its job id, so the next start waits for that job instead of uploading again. The file is deleted when empty.
/// </summary>
public sealed class QueueJournal(string path)
{
    public string FilePath { get; } = path;

    public IReadOnlyList<QueueJournalEntry> Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? LibraryJson.Deserialize<List<QueueJournalEntry>>(File.ReadAllBytes(FilePath)) ?? []
                : [];
        }
        catch (Exception ex) when (ex is JsonException || FsItem.IsIoError(ex))
        {
            return [];
        }
    }

    public void Save(IReadOnlyList<QueueJournalEntry> entries)
    {
        if (entries.Count == 0)
        {
            try
            {
                File.Delete(FilePath);
            }
            catch (Exception ex) when (FsItem.IsIoError(ex))
            {
            }

            return;
        }

        if (!AtomicFile.TryWriteJson(FilePath, entries, "queue journal"))
        {
            Log.App.Error($"Queue journal could not be saved ({entries.Count} entries)");
        }
    }
}

// Port of: QueueJournal.Entry (Diduny/Core/Services/QueueJournal.swift)
public sealed record QueueJournalEntry
{
    public enum QueueAction
    {
        Transcribe,
        TranscribeDiarize,
        Translate,
    }

    [JsonPropertyName("recordingID")]
    public required Guid RecordingId { get; init; }

    public required QueueAction Action { get; init; }

    public string? ProviderOverride { get; init; }

    public string? WhisperModelOverride { get; init; }

    public string? TargetLanguage { get; init; }

    /// <summary>
    /// Swift <c>EngineID</c> raw value (<c>diduny-cloud</c>, <c>elevenlabs</c>, <c>local-whisper</c>, ...).
    /// OPEN-QUESTION: kept as a string; the Mac fails the whole journal on an unknown engine.
    /// </summary>
    public string? EngineOverride { get; init; }

    public bool? SpeakerLabels { get; init; }

    [JsonPropertyName("cloudJobID")]
    public string? CloudJobId { get; init; }
}
