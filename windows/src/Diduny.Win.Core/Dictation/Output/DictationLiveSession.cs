using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Dictation.Output;

/// <summary>What <see cref="DictationLiveSession"/> reads and calls besides the start.</summary>
public sealed class DictationLiveEnvironment
{
    /// <summary>Engines other than Diduny Cloud (S1). Diduny Cloud stays on <see cref="Cloud"/>.</summary>
    public required ITranscriptionEngines Engines { get; init; }

    public required IDictationCloud Cloud { get; init; }

    /// <summary>POST /api/v1/translations: (text, target, token) → translation, source "auto".</summary>
    public required Func<string, string, CancellationToken, Task<string>> TranslateText { get; init; }

    /// <summary>Settings > Languages, first in the Output menu.</summary>
    public IReadOnlyList<string> YourLanguages { get; init; } = [];

    /// <summary><c>voiceTranslationCommandsEnabled</c>.</summary>
    public bool VoiceCommandsEnabled { get; init; } = true;

    public VoiceTranslationCommandPosition VoiceCommandPosition { get; init; } = VoiceTranslationCommandPosition.StartAndEnd;

    /// <summary><c>voiceTranslationCommandLanguages</c>.</summary>
    public IReadOnlySet<string> VoiceCommandLanguages { get; init; } = new HashSet<string>(SupportedLanguage.CloudLanguageCodes);

    /// <summary>"[part not transcribed]" in the app language.</summary>
    public string FailedPartMarker { get; init; } = "[part not transcribed]";

    /// <summary>Posts to the controller's thread (engine events come on other threads).</summary>
    public Action<Action> Post { get; init; } = action => action();

    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    /// <summary>A temporary WAV file for an after-Stop part of an engine that reads a file.</summary>
    public Func<string> TempWavPath { get; init; } = () => Path.Combine(Path.GetTempPath(), $"diduny-part-{Guid.NewGuid():N}.wav");
}

// Port of: the dictation live panel flow of the Mac app: AppDelegate+DictationEngineSwitch (installDictationEngineSwitch,
// stopDictationEngines, dictationSwitchResult, dictationSwitchUsedOwnEngine, transcribeSwitchPart),
// LiveDictationSwitchInputs (pickDictationEngine, dictationSwitchLine), AppDelegate+Recording output switching
// (configureRecordingFeedbackOutput, voiceTranslationCommand, voiceCommandOutputText, switchedOutputText) and the
// DictationOverlayController output calls (selectOutput, scheduleOutputPreview).
/// <summary>
/// The live panel extras of one dictation or voice translation: Engine and Output pickers, spoken translation commands
/// and the converted preview. Call every member on the controller's thread (the UI thread).
/// </summary>
public sealed class DictationLiveSession : IDictationLiveSession
{
    private readonly DictationLiveStart start;
    private readonly DictationLiveEnvironment env;
    private readonly OutputPreviewScheduler preview;
    private readonly Dictionary<ulong, (string Committed, string Provisional)> latest = [];
    private string baseFinal = string.Empty;
    private bool cut;

    public DictationLiveSession(DictationLiveStart start, DictationLiveEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(start);
        this.start = start;
        env = environment;
        Store.Reset(translationMode: Translating);
        Store.IsRecording = true; // Swift canStop includes starting: the pickers work while the start engine connects.

        // The output picker only with Diduny Cloud at start: switching a local session would send its text to the cloud.
        var native = start.TranslationTarget is { } target ? DictationOutput.Translation(target) : DictationOutput.Original;
        IReadOnlyList<DictationOutput> options = [DictationOutput.Original, .. SupportedLanguage.CloudLanguageCodes.Select(DictationOutput.Translation)];
        Store.ConfigureOutput(native, options, listensForVoiceCommands: env.VoiceCommandsEnabled);
        preview = new OutputPreviewScheduler(Store, env.TranslateText, env.Delay, Render);
        Switcher = new DictationEngineSwitcher(
            MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud),
            start.StopStart,
            start.CancelStart,
            new DictationSwitchEnvironment
            {
                Readiness = target => DictationEngineMenu.Failure(Readiness(target.Engine)),
                MakeSession = MakeSession,
                CloseTurn = CloseTurn,
                DidCut = DidCut,
                Changed = () => Changed?.Invoke(),
                Delay = env.Delay,
            });
        Switcher.AudioCallback(start.StartConsumer);
    }

    /// <summary>The pickers, the switch line or the text changed: the panel renders again.</summary>
    public event Action? Changed;

    public DictationOutputStore Store { get; } = new();

    public DictationEngineSwitcher Switcher { get; }

    public bool Translating => start.TranslationTarget is not null;

    /// <summary>The Engine field is a menu (Swift <c>canSwitchDictationEngine</c>).</summary>
    public bool CanSwitchEngine => Store.IsRecording;

    /// <summary>The Output field is a menu: recording, and the picker was offered at start.</summary>
    public bool CanPickOutput => Store.IsRecording && Store.OutputOptions.Count > 0;

    /// <summary>The engine the panel names.</summary>
    public string SelectedEngine => Switcher.Selected.Engine;

    /// <summary>The engine that receives audio now has live text.</summary>
    public bool RunningHasLiveText => Switcher.Running.IsLive;

    /// <summary>A switch to this engine connects now.</summary>
    public string? ConnectingEngine => Switcher.Connecting?.Engine;

    /// <summary>The last pick failed: the switch line says why; the recording stays on <see cref="SelectedEngine"/>.</summary>
    public EngineFailure? SwitchFailure => Switcher.Failure;

    /// <summary>The engine changed and the rest of the text comes after Stop (no live text, or a translation the new
    /// engine cannot make live).</summary>
    public bool RestComesAfterStop => Switcher.DidSwitch && Store.HasText && !Switcher.Running.IsLive;

    public bool RestTranslatedAfterStop =>
        Switcher.DidSwitch && Store.HasText && Translating && Switcher.Running.IsLive && Switcher.Running.Engine != MeetingEngineIds.DidunyCloud;

    public EngineReadiness Readiness(string engine) => engine == MeetingEngineIds.DidunyCloud
        ? new EngineReadiness(env.Cloud.IsSignedIn ? EngineReadinessState.Ready : EngineReadinessState.SignedOut)
        : env.Engines.Readiness(engine, Job);

    private SttJob Job => Translating ? SttJob.DictationTranslation : SttJob.Dictation;

    // MARK: - Panel input

    /// <summary>An Engine menu row: an engine id or <see cref="DictationEngineMenu.AsInSettingsRowId"/>.</summary>
    public void PickEngine(string rowId)
    {
        if (!CanSwitchEngine)
        {
            return;
        }

        var engine = rowId == DictationEngineMenu.AsInSettingsRowId ? env.Engines.DefaultFor(Job).EngineId : rowId;
        var elevenLabsLive = engine == MeetingEngineIds.ElevenLabs && Readiness(engine).State == EngineReadinessState.Ready;
        Log.App.Info($"Dictation engine pick {Log.Public(engine)}");
        Switcher.Click(DictationSwitchPlan.Target(engine, elevenLabsLive, Translating));
        Changed?.Invoke();
    }

    /// <summary>An Output menu row. Also serves Undo: picking any output ends a spoken command for this recording.</summary>
    public void PickOutput(DictationOutput output)
    {
        if (!CanPickOutput || (Store.SelectedOutput == output && Store.VoiceCommand is null))
        {
            return;
        }

        Log.App.Info($"Dictation output pick {Log.Public(output.TargetLanguage ?? "original")}");
        Store.PickOutput(output);
        preview.Restart();
        Render();
    }

    /// <summary>"Set by voice · Undo": keep the picked output; the command words stay in the text.</summary>
    public void UndoVoiceCommand()
    {
        if (Store.VoiceCommand is not null)
        {
            Store.PickOutput(Store.PickedOutput);
            preview.Restart();
            Render();
        }
    }

    // MARK: - IDictationLiveSession

    public void Deliver(byte[] chunk) => Switcher.FanOut.Deliver(chunk);

    public void ProcessTokens(IReadOnlyList<RealtimeToken> tokens)
    {
        // After the start session's tail is in, its text no longer writes the panel.
        if (cut || (Switcher.IsActive && !Switcher.IsTextHead(1)))
        {
            return;
        }

        Store.ProcessTokens(tokens);
        TextChanged();
    }

    public void SetRecording(bool recording)
    {
        Store.IsRecording = recording;
        if (!recording)
        {
            preview.Cancel();
        }

        Changed?.Invoke();
    }

    public async Task<RealtimeSessionStopResult> StopEnginesAsync(Func<Task<RealtimeSessionStopResult>> todayStop)
    {
        ArgumentNullException.ThrowIfNull(todayStop);
        SetRecording(false);
        if (Switcher.IsActive)
        {
            await Switcher.ShutdownAsync(finalize: true);
            if (await Switcher.StartResultAsync() is { } result)
            {
                return result;
            }
        }

        return await todayStop();
    }

    public async Task CancelAsync()
    {
        SetRecording(false);
        await Switcher.ShutdownAsync(finalize: false);
    }

    public async Task<DictationLiveResult> ResultAsync(RealtimeSessionStopResult realtime, short[] samples, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(realtime);
        var ownEngine = Switcher.DidSwitch && Switcher.Engines.Any(engine => engine != MeetingEngineIds.DidunyCloud);
        if (await SwitchResultAsync(realtime, samples, cancellationToken) is { } combined)
        {
            realtime = combined;
        }

        var native = Store.NativeOutput;
        var spoken = Translating ? realtime.OriginalText : realtime.Text;
        if (Store.ListensForVoiceCommands
            && VoiceTranslationCommand.Detect(spoken, env.VoiceCommandPosition, env.VoiceCommandLanguages) is { } command)
        {
            Store.ApplyVoiceCommand(command);
            var (text, output) = await VoiceCommandOutputTextAsync(command, cancellationToken);
            return new DictationLiveResult(realtime, text, ownEngine, output.IsOriginal);
        }

        var selected = Store.SelectedOutput;
        var switched = await SwitchedOutputTextAsync(selected, native, realtime.Text, spoken, samples, allowAudioUpload: !ownEngine, cancellationToken);
        return new DictationLiveResult(realtime, switched, ownEngine, (switched is null ? native : selected).IsOriginal);
    }

    // MARK: - Stop

    /// <summary>After a switch: the text of every part in order. Live parts keep their text; the others are transcribed
    /// from their own audio by their own engine, and in a translation the text not yet translated is translated by
    /// Diduny. Null without a switch.</summary>
    private async Task<RealtimeSessionStopResult?> SwitchResultAsync(RealtimeSessionStopResult startResult, short[] samples, CancellationToken cancellationToken)
    {
        if (!Switcher.DidSwitch)
        {
            return null;
        }

        var live = Switcher.LaterSpanTexts.ToDictionary(pair => pair.Key, pair => pair.Value);
        live[0] = Translating ? new SpanText(startResult.Text, true) : new SpanText(startResult.Text, false);
        var texts = (await DictationSwitchPlan.CollectAsync(
            Switcher.History,
            live,
            Engines.Switch.WavSlice.WavFile(samples),
            env.FailedPartMarker,
            TranscribePartAsync,
            cancellationToken)).ToList();
        if (start.TranslationTarget is { } target)
        {
            for (var index = 0; index < texts.Count; index++)
            {
                if (texts[index].Translated || texts[index].Text.Length == 0)
                {
                    continue;
                }

                try
                {
                    texts[index] = new SpanText(await env.TranslateText(texts[index].Text, target, cancellationToken), true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.App.Warning($"Dictation switch: part translation failed {Log.Error(ex)}");
                }
            }
        }

        var text = DictationSwitchPlan.Compose(texts.Select(part => part.Text));
        var failed = texts.Count(part => part.Translated && part.Text == env.FailedPartMarker);
        Log.App.Info($"Dictation switch: {texts.Count} parts, {failed} failed, {text.Length} chars");
        return new RealtimeSessionStopResult(text, text, null, startResult.FinalizeResult) { OriginalText = text };
    }

    /// <summary>One part with exactly this engine. Never falls back to another engine, so a local pick stays local.</summary>
    private async Task<string> TranscribePartAsync(string engine, byte[] wav, CancellationToken cancellationToken)
    {
        try
        {
            if (engine == MeetingEngineIds.DidunyCloud)
            {
                return await env.Cloud.TranscribeAsync(wav, [], start.LanguageHints, cancellationToken);
            }

            var batch = env.Engines.Batch(new EngineChoice(engine)) ?? throw new EngineFailureException(EngineFailure.Other);
            var path = env.TempWavPath();
            await File.WriteAllBytesAsync(path, wav, cancellationToken);
            try
            {
                var transcript = await batch.TranscribeAsync(path, new EngineRequest(null, TranslateToEnglish: false, Prompt: null), null, cancellationToken);
                return transcript.Text;
            }
            finally
            {
                File.Delete(path);
            }
        }
        catch (TranscriptionException ex) when (ex.Error == TranscriptionError.EmptyTranscription)
        {
            return string.Empty; // Silence after the cut: the other parts still count.
        }
    }

    /// <summary>The words around a spoken command, translated to its language. When translation fails they are pasted as
    /// spoken, so the command itself never is.</summary>
    private async Task<(string Text, DictationOutput Output)> VoiceCommandOutputTextAsync(VoiceTranslationCommand command, CancellationToken cancellationToken)
    {
        Log.App.Info($"Voice command switched output to {Log.Public(command.TargetLanguage)}");
        if (command.RemainingText.Length == 0)
        {
            return (string.Empty, DictationOutput.Original);
        }

        try
        {
            return (await env.TranslateText(command.RemainingText, command.TargetLanguage, cancellationToken), command.Output);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.App.Warning($"Voice command translation failed, pasting spoken words {Log.Error(ex)}");
            return (command.RemainingText, DictationOutput.Original);
        }
    }

    /// <summary>Text for an output picked mid-recording, or null when the session's own result stands. From the spoken
    /// words; the recorded audio when there are none or the text translation fails; null if that fails too.</summary>
    private async Task<string?> SwitchedOutputTextAsync(
        DictationOutput output,
        DictationOutput native,
        string nativeText,
        string originalText,
        short[] samples,
        bool allowAudioUpload,
        CancellationToken cancellationToken)
    {
        if (output == native)
        {
            return null;
        }

        Log.App.Info($"Output switched mid-recording to {Log.Public(output.TargetLanguage ?? "original")}");
        if (output.Plan(native, nativeText, originalText) is { } plan)
        {
            if (!plan.Translates)
            {
                return plan.Text;
            }

            try
            {
                return await env.TranslateText(plan.Text, plan.TargetLanguage!, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.App.Warning($"Text translation failed, translating audio {Log.Error(ex)}");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Own engines: audio never goes to Diduny Cloud.
        if (!allowAudioUpload)
        {
            return null;
        }

        try
        {
            var audio = DictationCapturePipeline.EncodeFlac(samples);
            return output.TargetLanguage is { } target
                ? await env.Cloud.TranslateAsync(audio, target, start.LanguageHints, cancellationToken)
                : await env.Cloud.TranscribeAsync(audio, [], start.LanguageHints, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.App.Warning($"Switched output failed, keeping session result {Log.Error(ex)}");
            return null;
        }
    }

    // MARK: - Engines

    private (IEngineSession Session, DictationSpanSink Sink)? MakeSession(MeetingEngineTarget target, ulong id)
    {
        if (!target.IsLive)
        {
            return null;
        }

        // Diduny Cloud translates live; the others transcribe and their text is translated after Stop.
        var translation = target.Engine == MeetingEngineIds.DidunyCloud ? start.TranslationTarget : null;
        ILiveTranscriber? transcriber = target.Engine == MeetingEngineIds.DidunyCloud
            ? new CloudLiveTranscriber(env.Cloud.CreateRealtimeSession(), start.CloudOptions, translation)
            : env.Engines.CreateLive(new EngineChoice(target.Engine), Job);
        if (transcriber is null)
        {
            return null;
        }

        var sink = new DictationSpanSink(translation);
        transcriber.TextChanged += (committed, provisional) => env.Post(() =>
        {
            sink.Set(committed, provisional);
            latest[id] = (committed, provisional);
            if (Switcher.IsTextHead(id))
            {
                ApplyEngineText(committed, provisional);
            }
        });
        return (new LiveTranscriberSession(transcriber), sink);
    }

    private void DidCut(MeetingEngineTarget target)
    {
        start.ShowStatus(target.IsLive ? RealtimeConnectionStatus.Connected : RealtimeConnectionStatus.Disconnected);
        Changed?.Invoke();
    }

    /// <summary>The old engine's tail is in: its provisional text stays; the new head's text follows it.</summary>
    private void CloseTurn()
    {
        cut = true;
        Store.CommitProvisional();
        baseFinal = Store.FinalText;
        foreach (var (id, text) in latest)
        {
            if (Switcher.IsTextHead(id))
            {
                ApplyEngineText(text.Committed, text.Provisional);
            }
        }

        Render();
    }

    private void ApplyEngineText(string committed, string provisional)
    {
        var separator = baseFinal.Length > 0 && committed.Length > 0 && !char.IsWhiteSpace(baseFinal[^1]) ? " " : string.Empty;
        Store.FinalText = baseFinal + separator + committed;
        Store.ProvisionalText = committed.Length == 0 && baseFinal.Length > 0 && provisional.Length > 0 ? " " + provisional : provisional;
        TextChanged();
    }

    // MARK: - Panel text

    private void TextChanged()
    {
        Store.UpdateVoiceCommand(env.VoiceCommandPosition, env.VoiceCommandLanguages);
        preview.Schedule();
        Render();
    }

    private void Render()
    {
        if (Store.SelectedOutput == Store.NativeOutput)
        {
            start.ShowLiveText(Store.FinalText, Store.ProvisionalText);
        }
        else
        {
            start.ShowLiveText(Store.VisibleText, string.Empty);
        }

        Changed?.Invoke();
    }

    /// <summary>An <see cref="ILiveTranscriber"/> as the switch controller's session.</summary>
    private sealed class LiveTranscriberSession(ILiveTranscriber transcriber) : IEngineSession
    {
        public Action<byte[]> AudioConsumer => chunk => transcriber.Append(chunk);

        public Task StartAsync(CancellationToken cancellationToken) =>
            transcriber.StartAsync(new EngineRequest(null, TranslateToEnglish: false, Prompt: null), cancellationToken);

        public async Task<bool> FinishAsync(TimeSpan? cap)
        {
            try
            {
                await transcriber.FinishAsync(cap ?? TimeSpan.FromSeconds(10), CancellationToken.None);
                return true;
            }
            catch (Exception ex)
            {
                Log.Transcription.Warning($"Dictation switch: engine finish failed {Log.Error(ex)}");
                return false;
            }
            finally
            {
                await transcriber.DisposeAsync();
            }
        }

        public async Task CancelAsync()
        {
            try
            {
                await transcriber.CancelAsync();
            }
            finally
            {
                await transcriber.DisposeAsync();
            }
        }
    }
}
