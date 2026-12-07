using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Batches;

// Port of: TranscriptionProvider (Diduny/Core/Models/TranscriptionProvider.swift). Raw values "cloud" / "local".
public enum FileTranscriptionProvider
{
    Cloud,
    Local,
}

// Port of: FileTranscriptionSettingsSnapshot.EngineOption (Diduny/Core/Services/FileTranscriptionBatchService.swift,
// Mac PR #128). Apple Speech is dropped (DECISIONS 7).
/// <summary>An engine the composer offers: Parakeet, or a downloaded Whisper model by catalog name.</summary>
public sealed record FileEngineOption(string EngineId, string? WhisperModel)
{
    public static readonly FileEngineOption Parakeet = new(MeetingEngineIds.Parakeet, null);

    public static FileEngineOption Whisper(string model) => new(MeetingEngineIds.Whisper, model);

    public EngineChoice ToChoice() => new(EngineId, WhisperModel);
}

// Port of: FileTranscriptionSettingsSnapshot (Diduny/Core/Services/FileTranscriptionBatchService.swift)
/// <summary>
/// The engine settings of one batch, taken once when it starts (spec 14 section 6). Files run on this PC only
/// (OPEN-QUESTION Q90, Mac parity): <see cref="Resolve"/> always gives <see cref="FileTranscriptionProvider.Local"/>.
/// The cloud provider stays only so the service's cloud branch ports 1:1; no setting reaches it.
/// </summary>
public sealed record FileTranscriptionSettingsSnapshot(
    FileTranscriptionProvider Provider,
    IReadOnlyList<string> LanguageHints,
    string LocalModelName,
    string? OnDeviceEngineId = null,
    string? UnavailableMessage = null)
{
    /// <summary>"&lt;engine&gt;" or "local-whisper:&lt;model&gt;", for analytics only (never shown).</summary>
    public string EngineLabel => OnDeviceEngineId
        ?? (Provider == FileTranscriptionProvider.Cloud ? MeetingEngineIds.DidunyCloud : MeetingEngineIds.Whisper + ":" + LocalModelName);

    /// <summary>The Mac <c>TranscriptionProvider.rawValue</c>, stored as the transcript provenance.</summary>
    public string ProviderRawValue => Provider == FileTranscriptionProvider.Cloud ? "cloud" : "local";

    /// <summary>
    /// The Files engine (<c>sttJobDefault.file</c>) with its fallback; a stored cloud engine runs Whisper. Windows
    /// fallback: Parakeet (when shipped) → large-v3-turbo → the selected Whisper model → none.
    /// </summary>
    public static FileTranscriptionSettingsSnapshot Resolve(
        ModeDefaults defaults,
        Func<string, EngineReadiness> readiness,
        WhisperState whisper,
        IReadOnlyList<string> languageHints,
        string selectedWhisperModel,
        BatchText? text = null)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        var stored = defaults.Selection(SttJob.File);
        var onThisPc = stored.ProviderId is MeetingEngineIds.Whisper or MeetingEngineIds.Parakeet;
        var @override = onThisPc ? null : new JobProviderSelection(MeetingEngineIds.Whisper);
        var snapshot = new FileTranscriptionSettingsSnapshot(FileTranscriptionProvider.Local, languageHints, selectedWhisperModel);
        var result = EffectiveEngineResolver.Resolve(SttJob.File, defaults, readiness, whisper, @override: @override);
        if (result.Kind == ResolveKind.None)
        {
            return snapshot with { UnavailableMessage = (text ?? BatchText.English).NothingReady };
        }

        if (result.EngineId == MeetingEngineIds.Parakeet)
        {
            return snapshot with { OnDeviceEngineId = MeetingEngineIds.Parakeet };
        }

        return result.ModelId is { } model ? snapshot with { LocalModelName = model } : snapshot;
    }

    /// <summary>Parakeet (when ready), then the downloaded Whisper models in catalog order.</summary>
    public static IReadOnlyList<FileEngineOption> AvailableOptions(bool parakeetReady, IReadOnlySet<string> downloadedWhisper)
    {
        ArgumentNullException.ThrowIfNull(downloadedWhisper);
        List<FileEngineOption> options = parakeetReady ? [FileEngineOption.Parakeet] : [];
        options.AddRange(WhisperModelCatalog.All.Where(m => downloadedWhisper.Contains(m.Name)).Select(m => FileEngineOption.Whisper(m.Name)));
        return options;
    }

    /// <summary>The option that matches the Files engine in Settings › Modes, else the first one.</summary>
    public static FileEngineOption? DefaultOption(FileTranscriptionSettingsSnapshot current, IReadOnlyList<FileEngineOption> options)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(options);
        var preferred = current.OnDeviceEngineId == MeetingEngineIds.Parakeet
            ? FileEngineOption.Parakeet
            : FileEngineOption.Whisper(current.LocalModelName);
        return options.Contains(preferred) ? preferred : options.Count > 0 ? options[0] : null;
    }

    public static FileTranscriptionSettingsSnapshot Snapshot(FileEngineOption option, IReadOnlyList<string> languageHints)
    {
        ArgumentNullException.ThrowIfNull(option);
        return option.EngineId == MeetingEngineIds.Parakeet
            ? new(FileTranscriptionProvider.Local, languageHints, string.Empty, MeetingEngineIds.Parakeet)
            : new(FileTranscriptionProvider.Local, languageHints, option.WhisperModel ?? string.Empty);
    }

    /// <summary>The composer's pick (the contract's <see cref="EngineChoice"/>) as a snapshot.</summary>
    public static FileTranscriptionSettingsSnapshot Snapshot(EngineChoice choice, IReadOnlyList<string> languageHints)
    {
        ArgumentNullException.ThrowIfNull(choice);
        return Snapshot(new FileEngineOption(choice.EngineId, choice.EngineId == MeetingEngineIds.Parakeet ? null : choice.ModelId), languageHints);
    }
}

// Port of: OnDeviceLanguage.resolve (Diduny/Core/Benchmark/OnDeviceLanguage.swift)
public static class OnDeviceLanguage
{
    /// <summary>Force a language only when the hints resolve to exactly one; else null (the engine detects).</summary>
    public static string? Resolve(IReadOnlyList<string> hints)
    {
        ArgumentNullException.ThrowIfNull(hints);
        var codes = hints.Where(h => h.Length > 0 && h != "auto").Distinct(StringComparer.Ordinal).ToList();
        return codes.Count == 1 ? codes[0] : null;
    }
}

// Port of: JobProgressUpdate (Diduny/Core/Services/AsyncTranscriptionJobService.swift), the part the batch reads.
public enum BatchJobStatus
{
    Queued,
    Uploading,
    Processing,
    Finalizing,
    Completed,
    Error,
}

/// <summary>A transcription progress step; <paramref name="FractionCompleted"/> only when the engine or server gives one.</summary>
public sealed record BatchJobProgress(BatchJobStatus Status, double? FractionCompleted = null);

// Port of: GeneratedTranscript (Diduny/Core/Models/RemoteMediaModels.swift)
public sealed record BatchTranscript(string Text, IReadOnlyList<TimedTranscriptSegment> Segments)
{
    public BatchTranscript(string text)
        : this(text, [])
    {
    }
}

// Port of: FileTranscriptionBatchTranscribing (Diduny/Core/Services/FileTranscriptionBatchService.swift)
public interface IFileBatchTranscriber
{
    /// <summary>Why the batch cannot start with these settings; null when it can.</summary>
    string? PreflightError(FileTranscriptionSettingsSnapshot settings);

    Task<BatchTranscript> TranscribeAsync(
        string audioPath,
        FileTranscriptionSettingsSnapshot settings,
        string source,
        double? sourceDurationSeconds,
        string? resumeJobId,
        Action<string> onJobSubmitted,
        Action<BatchJobProgress> onUpdate,
        CancellationToken cancellationToken);

    /// <summary>Port of: JobWaitInterruptedError.jobMayStillFinish(after:). A cloud job interrupted by this error
    /// may still finish, so a retry resumes it. Local engines have no jobs.</summary>
    bool JobMayStillFinish(Exception error);
}

// Port of: LiveFileTranscriptionBatchTranscriber (Diduny/Core/Services/FileTranscriptionBatchService.swift)
/// <summary>Files on this PC through the P5 engines (spec 14 sections 6.1-6.2).</summary>
public sealed class LiveFileBatchTranscriber(
    ITranscriptionEngines engines,
    Func<bool> hasStoredSession,
    Func<string, bool> isWhisperModelDownloaded,
    Func<string?> prompt,
    BatchText? text = null) : IFileBatchTranscriber
{
    private readonly BatchText text = text ?? BatchText.English;

    public string? PreflightError(FileTranscriptionSettingsSnapshot settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.UnavailableMessage is { } message)
        {
            return message;
        }

        if (settings.OnDeviceEngineId is { } engine)
        {
            return engines.Readiness(engine, SttJob.File).State == EngineReadinessState.Ready ? null : text.LocalEngineNotReady;
        }

        // OPEN-QUESTION Q100: the Mac asks for sign-in also before local Whisper files.
        if (!hasStoredSession())
        {
            return text.SignInRequired;
        }

        return settings.Provider switch
        {
            FileTranscriptionProvider.Cloud => null,
            _ => WhisperModelCatalog.Find(settings.LocalModelName) is { } model && isWhisperModelDownloaded(model.Name) ? null : text.DownloadWhisper,
        };
    }

    public async Task<BatchTranscript> TranscribeAsync(
        string audioPath,
        FileTranscriptionSettingsSnapshot settings,
        string source,
        double? sourceDurationSeconds,
        string? resumeJobId,
        Action<string> onJobSubmitted,
        Action<BatchJobProgress> onUpdate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(onUpdate);

        // OPEN-QUESTION Q90: no cloud branch for files on Windows; Resolve never gives the cloud provider.
        var choice = settings.OnDeviceEngineId is { } engine
            ? new EngineChoice(engine)
            : settings.Provider == FileTranscriptionProvider.Local
                ? new EngineChoice(MeetingEngineIds.Whisper, settings.LocalModelName)
                : throw new EngineFailureException(EngineFailure.Other);
        var transcriber = engines.Batch(choice) ?? throw new EngineFailureException(EngineFailure.NoModel);
        onUpdate(new BatchJobProgress(BatchJobStatus.Processing));
        var progress = new Progress<double>(fraction => onUpdate(new BatchJobProgress(BatchJobStatus.Processing, fraction)));
        var request = new EngineRequest(OnDeviceLanguage.Resolve(settings.LanguageHints), TranslateToEnglish: false, prompt());
        var result = await transcriber.TranscribeAsync(audioPath, request, progress, cancellationToken).ConfigureAwait(true);
        return new BatchTranscript(result.Text, [.. result.Segments.Select(s => new TimedTranscriptSegment
        {
            StartMilliseconds = (int)Math.Round(s.StartSeconds * 1000),
            EndMilliseconds = (int)Math.Round(s.EndSeconds * 1000),
            Text = s.Text,
        })]);
    }

    public bool JobMayStillFinish(Exception error) => false;
}
