using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Tests.Engines;

namespace Diduny.Win.Core.Tests.Batches;

// Port of: the WP-60 and PR #128 cases of FileTranscriptionBatchServiceTests
// (DidunyTests/FileTranscriptionBatchServiceTests.swift). Apple Speech cases are dropped (DECISIONS 7).
public sealed class FileTranscriptionSettingsSnapshotTests : EngineTestBase
{
    private const string Turbo = WhisperModelCatalog.RecommendedName;

    // The Mac new-install Files engine: the fallback tests store it explicitly (Windows stores Turbo).
    private static readonly JobProviderSelection Parakeet = new(MeetingEngineIds.Parakeet);

    private FileTranscriptionSettingsSnapshot FileSnapshot(
        JobProviderSelection? stored = null,
        Dictionary<string, EngineReadiness>? readiness = null,
        string[]? downloaded = null,
        string? selected = null)
    {
        var modes = new ModeDefaults(Settings);
        if (stored is not null)
        {
            modes.SetSelection(stored, SttJob.File);
        }

        var models = new HashSet<string>(downloaded ?? [], StringComparer.Ordinal);
        EngineReadiness Ready(string id) =>
            readiness?.GetValueOrDefault(id)
            ?? (id == MeetingEngineIds.Whisper && models.Count == 0
                ? new EngineReadiness(EngineReadinessState.NotDownloaded)
                : new EngineReadiness(EngineReadinessState.Ready));
        return FileTranscriptionSettingsSnapshot.Resolve(modes, Ready, new WhisperState(models, selected), ["uk"], selected ?? "ggml-base");
    }

    [Fact]
    public void Imported_media_settings_always_use_local_provider()
    {
        foreach (var stored in new JobProviderSelection?[] { null, JobProviderSelection.DidunyCloud, new(MeetingEngineIds.ElevenLabs), new(MeetingEngineIds.Whisper, "ggml-small") })
        {
            Assert.Equal(FileTranscriptionProvider.Local, FileSnapshot(stored, downloaded: ["ggml-small"], selected: "ggml-small").Provider);
        }
    }

    // Windows: the Mac test_filesDefaultToParakeetV3OnANewInstall applies only when Parakeet ships (Q20). On Windows a
    // new install stores Whisper Large v3 Turbo for files (spec 14 sections 6.1, 15.1), even when Parakeet reads ready.
    [Fact]
    public void Files_default_to_large_v3_turbo_on_a_new_install()
    {
        Assert.Equal(new JobProviderSelection(MeetingEngineIds.Whisper, Turbo), new ModeDefaults(Settings).Selection(SttJob.File));
        Assert.Equal(MeetingEngineIds.Whisper, ModeDefaults.NewInstallEngine(SttJob.File));

        var snapshot = FileSnapshot(downloaded: [Turbo]);
        Assert.Null(snapshot.OnDeviceEngineId);
        Assert.Equal(FileTranscriptionProvider.Local, snapshot.Provider);
        Assert.Equal(Turbo, snapshot.LocalModelName);
        Assert.Null(snapshot.UnavailableMessage);
    }

    [Fact]
    public void A_stored_parakeet_files_engine_runs_parakeet_when_ready()
    {
        var snapshot = FileSnapshot(new JobProviderSelection(MeetingEngineIds.Parakeet));
        Assert.Equal(MeetingEngineIds.Parakeet, snapshot.OnDeviceEngineId);
        Assert.Null(snapshot.UnavailableMessage);
    }

    // Windows: Parakeet is hidden (Q20), so a new install runs large-v3-turbo.
    [Fact]
    public void Hidden_parakeet_runs_large_v3_turbo()
    {
        var snapshot = FileSnapshot(
            readiness: new() { [MeetingEngineIds.Parakeet] = new(EngineReadinessState.UnsupportedHardware) },
            downloaded: [Turbo]);
        Assert.Null(snapshot.OnDeviceEngineId);
        Assert.Equal(Turbo, snapshot.LocalModelName);
        Assert.Equal("local-whisper:" + Turbo, snapshot.EngineLabel);
    }

    [Fact]
    public void Files_fall_back_to_large_v3_turbo_when_parakeet_is_not_downloaded()
    {
        var snapshot = FileSnapshot(Parakeet,
            readiness: new() { [MeetingEngineIds.Parakeet] = new(EngineReadinessState.NotDownloaded, 480_000_000) },
            downloaded: ["ggml-base", Turbo],
            selected: "ggml-base");
        Assert.Null(snapshot.OnDeviceEngineId);
        Assert.Equal(FileTranscriptionProvider.Local, snapshot.Provider);
        Assert.Equal(Turbo, snapshot.LocalModelName);
    }

    [Fact]
    public void Files_fall_back_to_selected_whisper_model_when_turbo_is_absent()
    {
        var snapshot = FileSnapshot(Parakeet,
            readiness: new() { [MeetingEngineIds.Parakeet] = new(EngineReadinessState.NotDownloaded, 1) },
            downloaded: ["ggml-small"],
            selected: "ggml-small");
        Assert.Null(snapshot.OnDeviceEngineId);
        Assert.Equal("ggml-small", snapshot.LocalModelName);
        Assert.Null(snapshot.UnavailableMessage);
    }

    [Fact]
    public void Files_refuse_when_nothing_on_this_pc_can_run()
    {
        var snapshot = FileSnapshot(Parakeet, readiness: new() { [MeetingEngineIds.Parakeet] = new(EngineReadinessState.NotDownloaded, 1) });
        Assert.Equal(BatchText.English.NothingReady, snapshot.UnavailableMessage);
    }

    [Fact]
    public void Stored_cloud_engines_run_whisper_for_files()
    {
        foreach (var stored in new[] { JobProviderSelection.DidunyCloud, new JobProviderSelection(MeetingEngineIds.ElevenLabs) })
        {
            var snapshot = FileSnapshot(stored, downloaded: ["ggml-small"], selected: "ggml-small");
            Assert.Null(snapshot.OnDeviceEngineId);
            Assert.Equal(FileTranscriptionProvider.Local, snapshot.Provider);
            Assert.Equal("ggml-small", snapshot.LocalModelName);
            Assert.Null(snapshot.UnavailableMessage);
        }
    }

    [Fact]
    public void Stored_on_device_files_engine_is_kept()
    {
        Assert.Equal(MeetingEngineIds.Parakeet, FileSnapshot(new JobProviderSelection(MeetingEngineIds.Parakeet)).OnDeviceEngineId);
        var whisper = FileSnapshot(new JobProviderSelection(MeetingEngineIds.Whisper, "ggml-small"), downloaded: ["ggml-small", Turbo]);
        Assert.Equal("ggml-small", whisper.LocalModelName);
    }

    [Fact]
    public void Engine_options_list_only_what_runs_on_this_pc()
    {
        var options = FileTranscriptionSettingsSnapshot.AvailableOptions(
            parakeetReady: false, downloadedWhisper: new HashSet<string> { "ggml-large-v3-turbo", "ggml-small" });

        Assert.Equal([FileEngineOption.Whisper("ggml-small"), FileEngineOption.Whisper("ggml-large-v3-turbo")], options);
    }

    [Fact]
    public void Engine_default_is_the_files_engine_when_downloaded_else_the_first_option()
    {
        var parakeetDefault = FileTranscriptionSettingsSnapshot.Snapshot(FileEngineOption.Parakeet, []);

        Assert.Equal(
            FileEngineOption.Parakeet,
            FileTranscriptionSettingsSnapshot.DefaultOption(parakeetDefault, [FileEngineOption.Whisper("ggml-small"), FileEngineOption.Parakeet]));
        Assert.Equal(
            FileEngineOption.Whisper("ggml-small"),
            FileTranscriptionSettingsSnapshot.DefaultOption(parakeetDefault, [FileEngineOption.Whisper("ggml-small")]));
        Assert.Null(FileTranscriptionSettingsSnapshot.DefaultOption(parakeetDefault, []));
    }

    // Windows: LiveFileTranscriptionBatchTranscriber.preflightError order (spec 14 section 6.2).
    [Fact]
    public void Preflight_follows_the_mac_order()
    {
        var engines = new ReadinessEngines(new EngineReadiness(EngineReadinessState.UnsupportedHardware));
        var signedIn = true;
        var downloaded = new HashSet<string> { "ggml-small" };
        var live = new LiveFileBatchTranscriber(engines, () => signedIn, downloaded.Contains, () => null);
        var whisper = new FileTranscriptionSettingsSnapshot(FileTranscriptionProvider.Local, [], "ggml-small");

        Assert.Equal("Nothing", live.PreflightError(whisper with { UnavailableMessage = "Nothing" }));
        Assert.Equal(BatchText.English.LocalEngineNotReady, live.PreflightError(whisper with { OnDeviceEngineId = MeetingEngineIds.Parakeet }));
        Assert.Null(live.PreflightError(whisper));
        Assert.Equal(BatchText.English.DownloadWhisper, live.PreflightError(whisper with { LocalModelName = Turbo }));
        signedIn = false;
        Assert.Equal(BatchText.English.SignInRequired, live.PreflightError(whisper));
    }

    private sealed class ReadinessEngines(EngineReadiness parakeet) : ITranscriptionEngines
    {
        public EngineReadiness Readiness(string engineId, SttJob job) => engineId == MeetingEngineIds.Parakeet ? parakeet : new(EngineReadinessState.Ready);

        public EngineChoice DefaultFor(SttJob job) => new(MeetingEngineIds.Whisper);

        public ILiveTranscriber? CreateLive(EngineChoice choice, SttJob job) => null;

        public IBatchTranscriber? Batch(EngineChoice choice) => null;
    }
}
