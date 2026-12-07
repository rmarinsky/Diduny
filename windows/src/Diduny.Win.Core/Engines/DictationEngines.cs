using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Engines;

/// <summary>Resource keys of the engine messages of the dictation (spec 10 §8.2, §9.7). EN and UK in the .resw.</summary>
public static class EngineMessageKeys
{
    /// <summary>"The selected on-device engine isn't ready on this PC. Download it in Local Models or pick another
    /// engine in Settings › Modes."</summary>
    public const string LocalEngineNotReady = "Engines_LocalEngineNotReady";

    /// <summary>"The selected engine isn't available. Check Settings › Providers."</summary>
    public const string EngineUnavailable = "Engines_EngineUnavailable";

    /// <summary>"Cloud limit reached. Switching to local model.", 2.0 s.</summary>
    public const string CloudLimitSwitching = "Engines_CloudLimitSwitching";

    public static readonly TimeSpan CloudLimitSwitchingDuration = TimeSpan.FromSeconds(2.0);

    public static DictationMessage ForRefusal(StartRefusal refusal) => refusal switch
    {
        StartRefusal.LocalEngineNotReady => new(LocalEngineNotReady),
        StartRefusal.EngineUnavailable => new(EngineUnavailable),
        _ => new(DictationMessageKeys.SignInRequired),
    };
}

/// <summary>What Start resolved: a session for an engine other than Diduny Cloud, or null (Diduny Cloud as before);
/// or a refusal.</summary>
public sealed record DictationEngineStart(DictationEngineSession? Session, StartRefusal? Refusal)
{
    public static readonly DictationEngineStart Cloud = new(null, null);
}

/// <summary>
/// The engine port of <see cref="DictationController"/> (spec 10 §8.4). Null in the controller's dependencies means
/// v1 behaviour: Diduny Cloud only.
/// </summary>
public interface IDictationEngines
{
    /// <param name="translationTarget">Voice translation: the target; null for dictation.</param>
    /// <param name="onLiveText">(committed, provisional) from a worker thread.</param>
    DictationEngineStart Start(bool signedIn, string? translationTarget, Action<string, string> onLiveText);

    /// <summary>A downloaded Whisper model is selected: a cloud usage limit can fall back to it (spec 10 §9.7).</summary>
    bool CanFallBackToLocal { get; }

    /// <summary>Whisper on the WAV after a cloud usage limit. Translates into <paramref name="translationTarget"/> as
    /// a Whisper voice translation would.</summary>
    Task<string> TranscribeLocallyAsync(string wavPath, string? translationTarget, bool signedIn, CancellationToken cancellationToken);
}

/// <summary>One dictation on an engine other than Diduny Cloud.</summary>
public sealed class DictationEngineSession(
    RunTimeRoute route,
    ILiveTranscriber? live,
    IBatchTranscriber? batch,
    EngineRequest request,
    Func<string, CancellationToken, Task<string>>? translate)
{
    /// <summary>The tail an own live engine gets after Stop (DictationSwitchPlan <c>tailCap</c>).</summary>
    public static readonly TimeSpan TailCap = TimeSpan.FromSeconds(2);

    private bool liveFailed;

    public string EngineId => route.EngineId;

    public string? ModelId => route.ModelId;

    /// <summary>Starts the live engine (no-op without one). A failed start leaves the session batch only.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (live is null)
        {
            return;
        }

        live.Failed += _ => liveFailed = true;
        try
        {
            await live.StartAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (EngineFailureException ex)
        {
            Log.Transcription.Warning($"Own engine live start failed: {Log.Public(EngineId)} {Log.Public(ex.Failure)}");
            liveFailed = true;
        }
    }

    /// <summary>16 kHz mono s16le from the capture pipe (worker thread).</summary>
    public void Append(byte[] chunk)
    {
        if (!liveFailed)
        {
            live?.Append(chunk);
        }
    }

    /// <summary>
    /// The text after Stop. ElevenLabs: its live text; without it, its batch run on the WAV. Whisper: always the
    /// after-Stop run (the preview is never pasted). A voice translation that the engine did not translate goes
    /// through <c>translate</c> (Diduny text translation, <c>ByokTranslationStep</c>).
    /// </summary>
    public async Task<string> FinishAsync(string wavPath, CancellationToken cancellationToken)
    {
        var text = string.Empty;
        if (live is not null)
        {
            var liveText = await live.FinishAsync(TailCap, cancellationToken).ConfigureAwait(false);
            await live.DisposeAsync().ConfigureAwait(false);
            if (EngineId != MeetingEngineIds.Whisper && !liveFailed)
            {
                text = liveText.Trim();
            }
        }

        if (text.Length == 0 && batch is not null)
        {
            text = (await batch.TranscribeAsync(wavPath, request, null, cancellationToken).ConfigureAwait(false)).Text.Trim();
        }

        Log.Transcription.Info($"Own engine text: {Log.Public(EngineId)} chars={text.Length}");
        if (text.Length == 0)
        {
            throw new EmptyTranscriptionException();
        }

        return translate is null ? text : await translate(text, cancellationToken).ConfigureAwait(false);
    }

    public async Task CancelAsync()
    {
        if (live is not null)
        {
            await live.CancelAsync().ConfigureAwait(false);
            await live.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>The engine port over <see cref="TranscriptionEngines"/>.</summary>
/// <param name="translateText">Diduny text translation: (text, target) → translation (<c>POST /api/v1/translations</c>,
/// source <c>auto</c>).</param>
public sealed class DictationEngines(
    TranscriptionEngines engines,
    SettingsStore settings,
    Func<string, string, CancellationToken, Task<string>> translateText) : IDictationEngines
{
    public bool CanFallBackToLocal => engines.WhisperModels.SelectedModel() is not null;

    public DictationEngineStart Start(bool signedIn, string? translationTarget, Action<string, string> onLiveText)
    {
        var job = translationTarget is null ? SttJob.Dictation : SttJob.DictationTranslation;
        var route = engines.Route(job, signedIn);
        if (RunTimeRouting.StartError(route) is { } refusal)
        {
            Log.App.Warning($"Engine start refused: {Log.Public(route.EngineId)} {Log.Public(refusal)}");
            return new DictationEngineStart(null, refusal);
        }

        Log.App.Info($"Engine route: {Log.Public(job)} → {Log.Public(route.EngineId)}");
        if (route.IsCloud)
        {
            return DictationEngineStart.Cloud;
        }

        engines.PreloadWhisper(route.Choice);
        var (request, translate) = Plan(route, translationTarget, signedIn);
        var live = engines.CreateLive(route.Choice, job);
        if (live is not null)
        {
            live.TextChanged += onLiveText;
        }

        return new DictationEngineStart(new DictationEngineSession(route, live, engines.Batch(route.Choice), request, translate), null);
    }

    public async Task<string> TranscribeLocallyAsync(string wavPath, string? translationTarget, bool signedIn, CancellationToken cancellationToken)
    {
        var model = engines.WhisperModels.SelectedModel() ?? throw new EngineFailureException(EngineFailure.NoModel);
        var route = new RunTimeRoute(MeetingEngineIds.Whisper, model.Name, null);
        var (request, translate) = Plan(route, translationTarget, signedIn);
        var session = new DictationEngineSession(route, null, engines.Batch(route.Choice), request, translate);
        return await session.FinishAsync(wavPath, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The dictation request of an engine: Whisper reads its language and prompt, the others the first speech
    /// hint.</summary>
    public static EngineRequest RequestFor(string engineId, SettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var isWhisper = engineId == MeetingEngineIds.Whisper;
        var language = isWhisper ? settings.WhisperLanguage : settings.SpeechLanguageHints is [var first, ..] ? first : null;

        // Mac: user prompt, then the protected names (ProtectedLexiconPromptBuilder.mergedPrompt, spec 10 §7.2, S2).
        var prompt = isWhisper && settings.WhisperPrompt.Length > 0 ? settings.WhisperPrompt : null;
        return new EngineRequest(language, false, prompt);
    }

    // Port of: RunTimeRouting.localTranslation and ByokTranslationStep (spec 10 §9.6).
    private (EngineRequest Request, Func<string, CancellationToken, Task<string>>? Translate) Plan(RunTimeRoute route, string? target, bool signedIn)
    {
        var isWhisper = route.EngineId == MeetingEngineIds.Whisper;
        var (language, _, prompt) = RequestFor(route.EngineId, settings);
        if (target is null)
        {
            return (new EngineRequest(language, false, prompt), null);
        }

        if (isWhisper && RunTimeRouting.LocalTranslationFor(route.ModelId, target, signedIn) == RunTimeRouting.LocalTranslation.Whisper)
        {
            return (new EngineRequest(language, true, prompt), null);
        }

        // OPEN-QUESTION: signed out, the Diduny text step cannot run; the Mac message for this case is unverified.
        // The translation call fails with the sign-in error and the controller shows it (the audio is saved).
        return (new EngineRequest(language, false, prompt), (text, token) => translateText(text, target, token));
    }
}

// Port of: transcribeSwitchPart (Diduny/App/AppDelegate+DictationEngineSwitch.swift): the Whisper and ElevenLabs parts
// run with the dictation's own settings (whisperTranscriptionService, transcribeWithElevenLabsBatch).
/// <summary>
/// The engines of the live panel's engine switch (P5 S3) over S1's <see cref="TranscriptionEngines"/>: the same
/// readiness (Whisper ready with a downloaded model, ElevenLabs with a key, Parakeet hidden) and the same live engines.
/// A part transcribed after Stop gets the dictation's language and prompt when the switch sends none.
/// </summary>
public sealed class DictationSwitchEngines(TranscriptionEngines engines, SettingsStore settings) : ITranscriptionEngines
{
    public EngineReadiness Readiness(string engineId, SttJob job) => engines.Readiness(engineId, job);

    public EngineChoice DefaultFor(SttJob job) => engines.DefaultFor(job);

    public ILiveTranscriber? CreateLive(EngineChoice choice, SttJob job) => engines.CreateLive(choice, job);

    public IBatchTranscriber? Batch(EngineChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        return engines.Batch(choice) is { } batch ? new DefaultRequestBatch(batch, DictationEngines.RequestFor(choice.EngineId, settings)) : null;
    }

    private sealed class DefaultRequestBatch(IBatchTranscriber inner, EngineRequest defaults) : IBatchTranscriber
    {
        public Task<EngineTranscript> TranscribeAsync(string wavPath, EngineRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var filled = request with { Language = request.Language ?? defaults.Language, Prompt = request.Prompt ?? defaults.Prompt };
            return inner.TranscribeAsync(wavPath, filled, progress, cancellationToken);
        }
    }
}
