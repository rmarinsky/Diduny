using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Engines.Whisper;

/// <summary>Whisper's text and its segments (times in seconds).</summary>
public sealed record WhisperResult(string Text, IReadOnlyList<EngineSegment> Segments);

/// <summary>Why a Whisper run failed (no text, no path).</summary>
public enum WhisperRunError
{
    ModelLoadFailed,
    TranscriptionFailed,
}

public sealed class WhisperRunException(WhisperRunError error) : Exception(error.ToString())
{
    public WhisperRunError Error { get; } = error;
}

/// <summary>
/// The native Whisper side (Diduny.Win.Native implements it over whisper.cpp): one loaded model per path, shared
/// by every caller, unloaded after the idle policy (spec 10 §9.4 "Load").
/// </summary>
public interface IWhisperRuntime
{
    /// <summary>Loads the model ahead of the run (recording start). Never throws.</summary>
    void Preload(string modelPath);

    /// <exception cref="WhisperRunException">The model failed to load or the run failed.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    Task<WhisperResult> TranscribeAsync(
        string modelPath,
        float[] samples,
        string? language,
        string? prompt,
        bool translate,
        IProgress<int>? progress,
        CancellationToken cancellationToken);
}

// Port of: WhisperTranscriptionService.transcribe (Diduny/Core/Services/WhisperTranscriptionService.swift)
/// <summary>Whisper on a finished dictation WAV (spec 10 §9.6 "After Stop").</summary>
public sealed class WhisperBatchTranscriber(IWhisperRuntime runtime, WhisperModelManager models, string? modelName) : IBatchTranscriber
{
    public async Task<EngineTranscript> TranscribeAsync(string wavPath, EngineRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = WhisperModelCatalog.Find(modelName) is { } named && models.IsDownloaded(named) ? named : models.SelectedModel();
        if (model is null)
        {
            throw new EngineFailureException(EngineFailure.NoModel);
        }

        var samples = WhisperAudio.ReadWav(wavPath);
        var percent = progress is null ? null : new Progress<int>(p => progress.Report(p / 100.0));
        try
        {
            var result = await runtime.TranscribeAsync(
                models.ModelPath(model), samples, WhisperLanguage(request.Language), request.Prompt, request.TranslateToEnglish && model.TranslatesToEnglish,
                percent, cancellationToken).ConfigureAwait(false);
            return new EngineTranscript(result.Text, result.Segments, MeetingEngineIds.Whisper, model.Name);
        }
        catch (WhisperRunException)
        {
            throw new EngineFailureException(EngineFailure.Other);
        }
    }

    /// <summary>"auto" or empty → null (Whisper detects).</summary>
    public static string? WhisperLanguage(string? language) =>
        string.IsNullOrEmpty(language) || language.Equals("auto", StringComparison.OrdinalIgnoreCase) ? null : language;
}

/// <summary>Whisper's live preview as a live transcriber: the preview is provisional text only; the after-Stop run
/// makes the pasted text. Raised events come from a worker thread.</summary>
public sealed class WhisperPreviewTranscriber : ILiveTranscriber
{
    private readonly LocalWhisperStreamingService service;

    public WhisperPreviewTranscriber(IWhisperRuntime runtime, string modelPath, string? language, string? prompt)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        runtime.Preload(modelPath);
        service = new LocalWhisperStreamingService(
            (samples, token) => RunAsync(runtime, modelPath, samples, language, prompt, token),
            text =>
            {
                TextChanged?.Invoke(string.Empty, text);
                return Task.CompletedTask;
            });
    }

    public event Action<string, string>? TextChanged;

    public event Action<EngineFailure>? Failed
    {
        add { }
        remove { }
    }

    public Task StartAsync(EngineRequest request, CancellationToken cancellationToken) => Task.CompletedTask;

    public void Append(ReadOnlyMemory<byte> pcm16) => service.AppendPcm16(pcm16.Span);

    public async Task<string> FinishAsync(TimeSpan tailCap, CancellationToken cancellationToken)
    {
        await service.StopAsync().ConfigureAwait(false);
        return service.Text;
    }

    public Task CancelAsync() => service.StopAsync();

    public async ValueTask DisposeAsync() => await service.StopAsync().ConfigureAwait(false);

    private static async Task<string> RunAsync(IWhisperRuntime runtime, string modelPath, float[] samples, string? language, string? prompt, CancellationToken token) =>
        (await runtime.TranscribeAsync(modelPath, samples, language, prompt, false, null, token).ConfigureAwait(false)).Text;
}
