using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Settings;
using Diduny.Win.Native.Media;
using Diduny.Win.Native.Whisper;

namespace Diduny.Win.Native.Tests.Batches;

/// <summary>
/// P9 integration, spec 14 section 16: one local file through the real parts the app composes
/// (<see cref="FileTranscriptionBatchService"/>, S2's Media Foundation decoder, <see cref="LiveFileBatchTranscriber"/> on
/// whisper.cpp, <see cref="LibraryBatchRecordingStore"/> and <see cref="TranscriptionBatchStorage"/>), in a temp app
/// folder. It runs only when ggml-tiny is already downloaded (it is copied, never changed); nothing is played or uploaded.
/// </summary>
public sealed class FileBatchEndToEndTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "diduny-batch-e2e-" + Guid.NewGuid().ToString("N"));

    public FileBatchEndToEndTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task A_local_file_becomes_a_transcribed_recording_in_a_completed_batch()
    {
        var installed = Path.Combine(WhisperModelCatalog.DefaultModelsDirectory, "ggml-tiny.bin");
        Assert.SkipWhen(!File.Exists(installed), "ggml-tiny is not downloaded");
        var token = TestContext.Current.CancellationToken;

        var modelsDirectory = Path.Combine(root, "models");
        Directory.CreateDirectory(modelsDirectory);
        File.Copy(installed, Path.Combine(modelsDirectory, "ggml-tiny.bin"));
        var source = Path.Combine(root, "hello-en.wav");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "hello-en.wav"), source);

        var paths = new AppPaths(Path.Combine(root, "app"));
        var storage = new TranscriptionBatchStorage(paths);
        using var library = new RecordingsLibrary(paths, new RecordingsLibraryStorageOptions { BatchStorage = storage });
        await library.LoadAsync(token);
        using var http = new HttpClient();
        var models = new WhisperModelManager(SettingsStore.Load(Path.Combine(root, "settings.json")), http, modelsDirectory);
        using var runtime = new WhisperRuntime(() => null);
        var engines = new WhisperOnlyEngines(runtime, models);
        using var service = new FileTranscriptionBatchService(
            new ImportedMediaDecoder(Path.Combine(root, "work")),
            new LiveFileBatchTranscriber(engines, () => true, name => WhisperModelCatalog.Find(name) is { } m && models.IsDownloaded(m), () => null),
            new LibraryBatchRecordingStore(library),
            () => new FileTranscriptionSettingsSnapshot(FileTranscriptionProvider.Local, ["en"], "ggml-tiny"),
            () => { },
            batchPersistence: storage);

        Assert.True(service.BeginBatch([source], [], "E2E", string.Empty, []), service.BatchError);
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while ((service.IsProcessing || service.FinishedCount < 1) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, token);
        }

        var item = Assert.Single(service.Items);
        Assert.Equal(BatchItemStatus.Completed, item.Status);
        var recording = Assert.Single(library.Items, r => r.Id == item.RecordingId);
        Assert.Equal(RecordingType.FileTranscription, recording.Type);
        Assert.Contains("hello", recording.TranscriptionText ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        var batch = Assert.Single(storage.Batches);
        Assert.Equal(TranscriptionBatchStatus.Completed, batch.Status(library.Items));
    }

    /// <summary>Only Whisper's batch run, as <c>TranscriptionEngines.Batch</c> gives it for a Files job.</summary>
    private sealed class WhisperOnlyEngines(WhisperRuntime runtime, WhisperModelManager models) : ITranscriptionEngines
    {
        public EngineReadiness Readiness(string engineId, SttJob job) => new(EngineReadinessState.Ready);

        public EngineChoice DefaultFor(SttJob job) => new(MeetingEngineIds.Whisper, "ggml-tiny");

        public ILiveTranscriber? CreateLive(EngineChoice choice, SttJob job) => null;

        public IBatchTranscriber? Batch(EngineChoice choice) => new WhisperBatchTranscriber(runtime, models, choice.ModelId);
    }
}
