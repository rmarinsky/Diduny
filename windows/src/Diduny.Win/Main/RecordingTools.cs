using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Trim;
using Diduny.Win.Core.Library.Versions;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Main;

/// <summary>P7 D (spec 12 section 9): what the detail's trim editor, result versions and transcribe chooser need.</summary>
public interface IRecordingTools
{
    /// <summary>The library row, or null.</summary>
    Recording? Find(Guid id);

    /// <summary>Saves the trim selection (null: the full original). False when refused or not saved.</summary>
    Task<bool> UpdateTrimRangeAsync(Guid id, AudioTrimRange? range);

    /// <summary>What this PC has for the chooser of <paramref name="id"/>.</summary>
    TranscribeFacts Facts(Guid id);

    /// <summary>Queues a run (the queue sends a trimmed recording's selection); false when the queue refused it.</summary>
    bool Transcribe(Guid id, TranscribeChoice.Run run);

    /// <summary>Translates a version's text through Diduny and stores it as a translation version. False on failure.</summary>
    Task<bool> TranslateAsync(Guid id, TranscriptVersion version, string targetLanguage);

    /// <summary>The user's languages that Diduny translates into (Mac <c>favoriteLanguages</c>).</summary>
    IReadOnlyList<string> FavoriteLanguages { get; }

    /// <summary>Whisper model size and download, for the chooser's "needs a download" box.</summary>
    WhisperModelManager? WhisperModels { get; }
}

/// <summary><see cref="IRecordingTools"/> over the library, the after-Stop queue, the engines and the translation client.</summary>
public sealed class LibraryRecordingTools(
    RecordingsLibrary library,
    Func<IMeetingTranscriptionQueue?> queue,
    TranscriptionEngines engines,
    ProviderKeyStore keys,
    TranslationClient translations,
    SettingsStore settings) : IRecordingTools
{
    /// <summary>Mac ByokTranslationStep has no timeout of its own; long transcripts need more than the window's 20 s.</summary>
    private static readonly TimeSpan TranslateTimeout = TimeSpan.FromSeconds(120);

    public WhisperModelManager? WhisperModels => engines.WhisperModels;

    public IReadOnlyList<string> FavoriteLanguages =>
        [.. settings.YourLanguages.Where(c => SupportedLanguage.NormalizedCode(c) == c)];

    public Recording? Find(Guid id) => library.Items.FirstOrDefault(r => r.Id == id);

    public Task<bool> UpdateTrimRangeAsync(Guid id, AudioTrimRange? range) => library.UpdateTrimRangeAsync(id, range);

    public TranscribeFacts Facts(Guid id)
    {
        var downloaded = new HashSet<TranscribeChoice.PcModel>();
        foreach (var model in new[] { TranscribeChoice.PcModel.WhisperTurbo, TranscribeChoice.PcModel.WhisperLarge })
        {
            if (WhisperModelCatalog.Find(TranscribeChoice.WhisperModelName(model)) is { } whisper && engines.WhisperModels.IsDownloaded(whisper))
            {
                downloaded.Add(model);
            }
        }

        var parakeet = engines.Readiness(MeetingEngineIds.Parakeet, SttJob.Meeting).State;
        if (parakeet == EngineReadinessState.Ready)
        {
            downloaded.Add(TranscribeChoice.PcModel.Parakeet);
        }

        return new TranscribeFacts(
            ParakeetSupported: parakeet != EngineReadinessState.UnsupportedHardware,
            downloaded,
            ElevenLabsKey: keys.HasKey(MeetingEngineIds.ElevenLabs),
            MeAndOthersAvailable: library.TracksPath(id) is not null);
    }

    public bool Transcribe(Guid id, TranscribeChoice.Run run)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (queue() is not { } q)
        {
            Log.Ui.Warning($"transcribe again: no queue");
            return false;
        }

        var accepted = q.Enqueue(id, new MeetingQueueRequest(run.Action)
        {
            EngineOverride = run.Engine,
            WhisperModelOverride = run.WhisperModel,
            SpeakerLabels = run.SpeakerLabels,
        });
        Log.Ui.Info($"transcribe again {id} engine={Log.Public(run.Engine)} accepted={accepted}");
        return accepted;
    }

    public async Task<bool> TranslateAsync(Guid id, TranscriptVersion version, string targetLanguage)
    {
        ArgumentNullException.ThrowIfNull(version);
        try
        {
            var text = await translations.TranslateAsync(version.DisplayText, "auto", targetLanguage, TranslateTimeout);
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            return await library.AddTranslationVersionAsync(id, text, targetLanguage, version.SourceLanguageCode);
        }
        catch (Exception ex) when (ex is TranslationException or TimeoutException or HttpRequestException or Core.Session.AuthException or OperationCanceledException)
        {
            Log.Ui.Warning($"transcript translation failed {id} {Log.Error(ex)}");
            return false;
        }
    }
}
