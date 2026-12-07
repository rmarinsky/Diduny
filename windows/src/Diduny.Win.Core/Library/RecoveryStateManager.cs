using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Library;

// Port of: RecoveryState.RecordingType (Diduny/Core/Storage/RecoveryStateManager.swift)
public enum RecoveryRecordingType
{
    Voice,
    Meeting,
    Translation,
    MeetingTranslation,
}

public static class RecoveryRecordingTypeExtensions
{
    public static RecordingType LibraryType(this RecoveryRecordingType type) => type switch
    {
        RecoveryRecordingType.Voice => RecordingType.Voice,
        RecoveryRecordingType.Meeting => RecordingType.Meeting,
        RecoveryRecordingType.Translation => RecordingType.Translation,
        _ => RecordingType.MeetingTranslation,
    };
}

// Port of: RecoveryState (Diduny/Core/Storage/RecoveryStateManager.swift)
/// <summary>
/// <c>recovery_state.json</c> (spec 08 section 7.1): the dictation in progress, for crash recovery. Windows writes
/// <c>startTime</c> as ISO 8601; it also reads the Mac number (seconds since 2001-01-01).
/// </summary>
public sealed record RecoveryState
{
    public required string TempFilePath { get; init; }

    [JsonConverter(typeof(RecoveryStartTimeConverter))]
    public required DateTimeOffset StartTime { get; init; }

    public required RecoveryRecordingType RecordingType { get; init; }

    public string? TranslationTargetLanguage { get; init; }

    public IReadOnlyList<string>? TranslationLanguageHints { get; init; }

    /// <summary>The session id when the path points into <c>InProgressRecordings\&lt;uuid&gt;\</c>; null for a legacy state.</summary>
    [JsonIgnore]
    public Guid? InProgressMeetingRecordingId
    {
        get
        {
            if (RecordingType is not (RecoveryRecordingType.Meeting or RecoveryRecordingType.MeetingTranslation))
            {
                return null;
            }

            var sessionDirectory = Path.GetDirectoryName(TempFilePath);
            if (string.IsNullOrEmpty(sessionDirectory) || Path.GetFileName(Path.GetDirectoryName(sessionDirectory)) != "InProgressRecordings")
            {
                return null;
            }

            return Guid.TryParseExact(Path.GetFileName(sessionDirectory), "D", out var id) ? id : null;
        }
    }

    private sealed class RecoveryStartTimeConverter : JsonConverter<DateTimeOffset>
    {
        private static readonly DateTimeOffset ReferenceDate = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Number)
            {
                return ReferenceDate.AddSeconds(reader.GetDouble());
            }

            return DateTimeOffset.TryParse(reader.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value)
                ? value.ToUniversalTime()
                : throw new JsonException("Invalid start time");
        }

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(LibraryJson.FormatDate(value));
    }
}

// Port of: RecoveryStateManager (Diduny/Core/Storage/RecoveryStateManager.swift)
public sealed class RecoveryStateManager(AppPaths paths)
{
    public string FilePath => paths.RecoveryStateFile;

    public bool SaveState(RecoveryState state)
    {
        if (!AtomicFile.TryWriteJson(paths.RecoveryStateFile, state, "recovery state"))
        {
            return false;
        }

        Log.App.Debug($"Recovery state saved: {Log.Public(JsonNamingPolicy.CamelCase.ConvertName(state.RecordingType.ToString()))}");
        return true;
    }

    public RecoveryState? LoadState()
    {
        try
        {
            return File.Exists(paths.RecoveryStateFile)
                ? LibraryJson.Deserialize<RecoveryState>(File.ReadAllBytes(paths.RecoveryStateFile))
                : null;
        }
        catch (Exception ex) when (ex is JsonException || FsItem.IsIoError(ex))
        {
            return null;
        }
    }

    public void ClearState()
    {
        try
        {
            File.Delete(paths.RecoveryStateFile);
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
        }

        Log.App.Debug($"Recovery state cleared");
    }

    /// <summary>A new <c>RecoveryAudio\diduny_&lt;UUID&gt;.wav</c> path; creates the folder.</summary>
    public string MakeRecordingPath()
    {
        Directory.CreateDirectory(paths.RecoveryAudioDirectory);
        return Path.Combine(paths.RecoveryAudioDirectory, $"diduny_{RecordingsLibraryStorage.UuidString(Guid.NewGuid())}.wav");
    }

    /// <summary>The saved state and whether its audio file still exists; null without a state.</summary>
    public (RecoveryState State, bool FileExists)? HasOrphanedRecording() =>
        LoadState() is { } state ? (state, File.Exists(state.TempFilePath)) : null;
}
