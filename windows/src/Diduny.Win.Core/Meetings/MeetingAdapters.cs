using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Meetings;

/// <summary><see cref="IMeetingRealtimeSession"/> over a <see cref="CloudRealtimeClient"/>.</summary>
/// <param name="userContext">P5: the vocabulary sent as <c>user_context</c> when the options carry none.</param>
public sealed class CloudMeetingRealtimeSession(CloudRealtimeClient client, Func<SpeechUserContext?>? userContext = null) : IMeetingRealtimeSession
{
    public event Action<IReadOnlyList<RealtimeToken>>? TokensReceived
    {
        add => client.TokensReceived += value;
        remove => client.TokensReceived -= value;
    }

    public event Action<RealtimeSegmentBoundary>? SegmentBoundaryReceived
    {
        add => client.SegmentBoundaryReceived += value;
        remove => client.SegmentBoundaryReceived -= value;
    }

    public event Action<RealtimeConnectionStatus>? StatusChanged
    {
        add => client.StatusChanged += value;
        remove => client.StatusChanged -= value;
    }

    public bool DidDropAudio => client.DidDropAudio;

    public Task ConnectAsync(RealtimeSessionOptions options) =>
        client.ConnectAsync(options.UserContext is null ? options with { UserContext = userContext?.Invoke() } : options);

    public void SendAudio(ReadOnlySpan<byte> chunk) => client.SendAudio(chunk);

    public Task<RealtimeFinalizeResult> FinalizeAsync(RealtimeFinalizeProfile profile) => client.FinalizeAsync(profile);

    public Task DisconnectAsync() => client.DisconnectAsync();
}

/// <summary><see cref="IMeetingCloud"/> over the Core proxy clients.</summary>
public sealed class CloudMeetingServices(
    AuthService auth,
    TranscriptCleanupService cleanup,
    Func<CloudRealtimeClient> realtimeClientFactory,
    Func<SpeechUserContext?>? userContext = null) : IMeetingCloud
{
    // OPEN-QUESTION: Windows keeps no usage cache yet, so "usage allows" is the Mac rule with no cached usage
    // (UsageService.CanOfferCloudTranscription(session, null)): signed in. A 402 on the socket still ends the live text.
    public bool CanOfferCloudTranscription => UsageService.CanOfferCloudTranscription(auth.IsLoggedIn, null);

    public void PrefetchAccessToken() => _ = auth.GetAccessTokenAsync().ContinueWith(
        t => _ = t.Exception,
        CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted,
        TaskScheduler.Default);

    public IMeetingRealtimeSession CreateRealtimeSession() => new CloudMeetingRealtimeSession(realtimeClientFactory(), userContext);

    public async Task<string> CleanAsync(string rawText, IReadOnlyList<string> fillerWords, CancellationToken cancellationToken)
    {
        try
        {
            return await cleanup.CleanAsync(rawText, fillerWords, TranscriptCleanupService.DefaultTimeout, serverCleanup: true, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Log.Network.Warning($"Meeting cleanup failed, raw text kept {Log.Error(ex)}");
            return rawText;
        }
    }
}

/// <summary>
/// The after-Stop transcription of a meeting row. OPEN-QUESTION: Windows has no <c>RecordingQueueService</c> or
/// <c>/api/v1/jobs</c> client yet; a job runs at once as one <c>POST /api/v1/transcriptions</c> with speaker labels
/// (fixture <c>transcriptions.request.config.meeting.json</c>) and is not journaled, so a job that a closed app
/// interrupts leaves the row <c>processing</c> until the user transcribes it again.
/// </summary>
public sealed class CloudMeetingTranscriptionQueue(
    RecordingsLibrary library,
    CloudTranscriptionService transcription,
    Func<IReadOnlyList<string>> languageHints,
    Action<Action> post,
    Func<SpeechUserContext?>? userContext = null) : IMeetingTranscriptionQueue
{
    public bool Enqueue(Guid recordingId, QueueJournalEntry.QueueAction action, string? textIfItFails = null)
    {
        var recording = library.Items.FirstOrDefault(r => r.Id == recordingId);
        if (recording is null || !recording.HasAttachedAudio || action != QueueJournalEntry.QueueAction.TranscribeDiarize)
        {
            Log.App.Warning($"Meeting queue refused {recordingId} action={Log.Public(action)}");
            return false;
        }

        var path = library.AudioPath(recording);
        var hints = languageHints();
        post(() => _ = RunAsync(recordingId, path, hints, textIfItFails));
        return true;
    }

    private async Task RunAsync(Guid id, string path, IReadOnlyList<string> hints, string? textIfItFails)
    {
        await library.UpdateStatusAsync(id, ProcessingStatus.Processing);
        try
        {
            var audio = await File.ReadAllBytesAsync(path);
            var text = await transcription.TranscribeMeetingAsync(audio, CloudTranscriptionService.ResolveLanguageConfig(hints), userContext?.Invoke());
            await library.CompleteTranscriptionAsync(
                id,
                ProcessingStatus.Transcribed,
                text,
                segments: null,
                TranscriptVersion.VersionKind.Cloud,
                provenance: new GeneratedTranscriptProvenance { Provider = MeetingEngineIds.DidunyCloud },
                provider: "cloud");
            Log.App.Info($"Meeting queue: transcribed {id}");
        }
        catch (Exception ex)
        {
            Log.App.Error($"Meeting queue: transcription failed {id} {Log.Error(ex)}");
            await library.UpdateStatusAsync(id, ProcessingStatus.Failed, text: textIfItFails, error: Dictation.DictationMessages.ForError(ex).Key);
        }
    }
}

/// <summary><see cref="IMeetingSettings"/> over settings.json.</summary>
public sealed class SettingsStoreMeetingSettings(SettingsStore store, Dictation.IDictationSettings dictation) : IMeetingSettings
{
    public MeetingAudioSource AudioSource => store.MeetingAudioSource;

    public double MicGain => store.MeetingMicGain;

    public double SystemGain => store.MeetingSystemGain;

    public bool SilenceAutoStopEnabled => store.MeetingSilenceAutoStopEnabled;

    public double SilenceAutoStopSeconds => store.MeetingSilenceAutoStopSeconds;

    // OPEN-QUESTION: settings.json has no meetingRealtimeTranscriptionEnabled toggle on Windows yet; the Mac default (on).
    public bool RealtimeTranscriptionEnabled => store.GetBool("meetingRealtimeTranscriptionEnabled") ?? true;

    public bool AutoPaste => dictation.AutoPaste;

    public bool EscapeCancelSaveAudio => dictation.EscapeCancelSaveAudio;

    public bool PlaySoundOnCompletion => dictation.PlaySoundOnCompletion;

    public string? PreferredDeviceUid => dictation.PreferredDeviceUid;

    public IReadOnlyList<string> FillerWords => dictation.FillerWords;

    public IReadOnlyList<string> SpeechLanguageHints => store.SpeechLanguageHints;
}
