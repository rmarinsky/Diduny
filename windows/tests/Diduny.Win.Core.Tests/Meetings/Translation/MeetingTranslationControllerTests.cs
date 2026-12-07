using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Translation;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.Library;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Meetings.Translation;

internal sealed class FakeMeetingTranslationServices : IMeetingTranslationServices
{
    public TranslationLanguagePair Pair { get; set; } = new("en", "uk");

    public RunTimeRoute NextRoute { get; set; } = new(MeetingEngineIds.DidunyCloud, null, null);

    public bool IsSignedIn { get; set; } = true;

    public bool TranslationAvailable { get; set; } = true;

    public bool SilenceAutoStopEnabled { get; set; }

    public double SilenceAutoStopSeconds { get; set; } = 60;

    public List<TranslationLanguagePair> Used { get; } = [];

    public List<string> TwoWayCalls { get; } = [];

    public List<(Guid Id, string Target, string Engine, string? Model)> Queued { get; } = [];

    public TranslationLanguagePair ResolvePair() => Pair;

    public void MarkPairUsed(TranslationLanguagePair pair) => Used.Add(pair);

    public IReadOnlyList<string> LanguageHints(TranslationLanguagePair pair) => ["pl", .. pair.Codes];

    public RunTimeRoute Route(string? engineOverride) => engineOverride is null ? NextRoute : new RunTimeRoute(engineOverride, null, null);

    public Task<string> TranslateTwoWayAsync(string audioPath, TranslationLanguagePair pair, CancellationToken cancellationToken)
    {
        TwoWayCalls.Add(pair.Id);
        return Task.FromResult("two way text");
    }

    public bool EnqueueTranslate(Guid recordingId, string target, string engineId, string? modelId)
    {
        Queued.Add((recordingId, target, engineId, modelId));
        return true;
    }
}

/// <summary>The plain meeting feedback plus the Translate meeting calls.</summary>
internal sealed class FakeTranslateMeetingFeedback(FakeMeetingFeedback inner) : IMeetingFeedback
{
    public List<TranslateMeetingSession?> Sessions { get; } = [];

    public IReadOnlyList<TranslateMeetingTurn> Turns { get; private set; } = [];

    public void ShowState(MeetingState state, DictationMessage? error) => inner.ShowState(state, error);

    public void ShowLiveText(IReadOnlyList<TimedTranscriptSegment> segments, string provisionalText) => inner.ShowLiveText(segments, provisionalText);

    public void ShowLevel(float level) => inner.ShowLevel(level);

    public void ShowConnectionStatus(RealtimeConnectionStatus status) => inner.ShowConnectionStatus(status);

    public void ShowInfo(DictationMessage message) => inner.ShowInfo(message);

    public void ShowNotice(DictationMessage message) => inner.ShowNotice(message);

    public void ShowSilenceCountdown(int? seconds) => inner.ShowSilenceCountdown(seconds);

    public void PlayCompletionSound() => inner.PlayCompletionSound();

    public void ShowTranslateMeeting(TranslateMeetingSession? session) => Sessions.Add(session);

    public void ShowTranslateMeetingTurns(IReadOnlyList<TranslateMeetingTurn> turns) => Turns = turns;
}

// Port of: the Translate meeting flows of AppDelegate+MeetingTranslationRecording (start, the two-way session, the
// filtered saved text, Stop and the after-Stop hand-off) on spec 11 section 4, against the plain meeting fakes.
public sealed class MeetingTranslationControllerTests : LibraryTestBase
{
    private readonly FakeMeetingAudioSources sources = new();
    private readonly FakeMeetingCloud cloud = new();
    private readonly FakeTranscriptionQueue queue = new();
    private readonly FakeMeetingDelivery delivery = new();
    private readonly FakeMeetingFeedback feedback = new();
    private readonly FakeTranslateMeetingFeedback translateFeedback;
    private readonly FakeMeetingKeyboard keyboard = new();
    private readonly FakeMeetingHost host = new();
    private readonly FakeMeetingSettings settings = new();
    private readonly FakeMeetingTranslationServices services = new();
    private readonly MeetingTestClock clock = new();
    private readonly RecordingsLibrary library;
    private readonly RecoveryStateManager recovery;
    private readonly MeetingController controller;

    public MeetingTranslationControllerTests()
    {
        library = new RecordingsLibrary(Paths, Options());
        recovery = new RecoveryStateManager(Paths);
        translateFeedback = new FakeTranslateMeetingFeedback(feedback);
        controller = new MeetingController(new MeetingControllerDependencies
        {
            AudioSources = sources,
            Power = new FakePowerEvents(),
            Cloud = cloud,
            Queue = queue,
            Delivery = delivery,
            Feedback = translateFeedback,
            Keyboard = keyboard,
            Host = host,
            Settings = settings,
            Library = library,
            Store = new InProgressRecordingStore(Paths.InProgressRecordingsDirectory),
            Recovery = recovery,
            Scheduler = new ManualScheduler(),
            Delay = new HeldDelays().Delay,
            Clock = clock,
            MonotonicClock = clock,
            WorkQueue = new InlineMeetingWorkQueue(),
            IsSpeech = samples => samples.Any(s => Math.Abs(s) > 0.01f),
        })
        {
            TranslationServices = services,
        };
    }

    private static readonly MeetingStartRequest Translate = new(MeetingKind.Translation);

    private Guid Id { get; set; }

    private Recording Saved => library.Items.Single(r => r.Id == Id);

    private async Task StartAsync()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await controller.ToggleAsync(Translate);
        Assert.Equal(MeetingState.Recording, controller.State);
        Id = controller.RecordingId!.Value;
    }

    private void Talk(double seconds)
    {
        for (var i = 0; i < Math.Round(seconds * 10); i++)
        {
            clock.Advance(0.1);
            sources.System.Emit(MeetingAudio.Tone());
            sources.Microphone.Emit(MeetingAudio.Tone());
        }
    }

    private static RealtimeToken Original(string text, string speaker, string language) =>
        new(text, true, speaker, language: language, translationStatus: "original");

    private static RealtimeToken Translated(string text, string into, string from) =>
        new(text, true, language: into, sourceLanguage: from, translationStatus: "translation");

    private void Say(params RealtimeToken[] tokens) => cloud.Session.Send(tokens);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }

    [Fact]
    public async Task A_cloud_Translate_meeting_opens_a_two_way_session_with_the_pair_hints_strict_and_speaker_labels()
    {
        await StartAsync();
        var options = cloud.Session.Options!;
        Assert.Equal(new RealtimeTranslationConfig.TwoWay("en", "uk"), options.Translation);
        Assert.Equal(["pl", "en", "uk"], options.LanguageHints);
        Assert.True(options.StrictLanguageHints);
        Assert.True(options.EnableSpeakerDiarization);
        Assert.Equal(MeetingKind.Translation, controller.Kind);
        Assert.Equal([services.Pair], services.Used);
        Assert.Equal([new TranslateMeetingSession(services.Pair, MeetingEngineIds.DidunyCloud, true)], translateFeedback.Sessions);
        Assert.Equal(RecordingType.MeetingTranslation, Saved.Type);
        Assert.Equal("uk", Saved.TranslationTargetLanguageCode);
        var state = recovery.LoadState()!;
        Assert.Equal(RecoveryRecordingType.MeetingTranslation, state.RecordingType);
        Assert.Equal("uk", state.TranslationTargetLanguage);
    }

    [Fact]
    public async Task There_is_no_chapter_key_in_a_Translate_meeting_but_Esc_cancel_stays()
    {
        await StartAsync();
        Assert.True(keyboard.EscapeActive);
        Assert.False(keyboard.ChapterActive);
        Assert.False(controller.IsChapterHotkeyActive);
        controller.AddChapter();
        Assert.Empty(controller.Chapters);
    }

    [Fact]
    public async Task Stop_saves_only_the_translated_tokens_pastes_them_and_marks_the_row_translated()
    {
        await StartAsync();
        Talk(2);
        Say(Original("Привіт", "1", "uk"), Translated("Hello", "en", "uk"));
        await WaitForAsync(() => translateFeedback.Turns.Count == 1);
        Assert.Equal("Привіт", translateFeedback.Turns[0].Original);
        await controller.ToggleAsync(Translate);

        Assert.Equal(MeetingState.Success, controller.State);
        var delivered = Assert.Single(delivery.Deliveries);
        Assert.EndsWith("Hello", delivered.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Привіт", delivered.Text, StringComparison.Ordinal);
        Assert.Equal(ProcessingStatus.Translated, Saved.Status);
        Assert.Equal(delivered.Text, Saved.TranscriptionText);
        Assert.Equal("uk", Saved.TranslationTargetLanguageCode);
        Assert.Empty(services.TwoWayCalls);
        Assert.Empty(queue.Items);
        Assert.Empty(cloud.CleanCalls);
        Assert.Null(recovery.LoadState());
    }

    [Fact]
    public async Task Without_live_text_Stop_translates_the_whole_recording_within_the_pair()
    {
        await StartAsync();
        Talk(1);
        await controller.ToggleAsync(Translate);
        Assert.Equal([services.Pair.Id], services.TwoWayCalls);
        Assert.Equal("two way text", Saved.TranscriptionText);
        Assert.Equal(ProcessingStatus.Translated, Saved.Status);
    }

    [Fact]
    public async Task An_after_Stop_engine_records_without_a_session_and_queues_translate_with_its_engine()
    {
        services.NextRoute = new RunTimeRoute(MeetingEngineIds.Whisper, "ggml-large-v3-turbo", null);
        await StartAsync();
        Assert.Empty(cloud.Sessions);
        Assert.False(controller.IsLive);
        Assert.Equal([new TranslateMeetingSession(services.Pair, MeetingEngineIds.Whisper, false)], translateFeedback.Sessions);
        Talk(1);
        var id = Id;
        await controller.ToggleAsync(Translate);
        Assert.Null(controller.RecordingId);

        var queued = Assert.Single(services.Queued);
        Assert.Equal((id, "uk", MeetingEngineIds.Whisper, (string?)"ggml-large-v3-turbo"), (queued.Id, queued.Target, queued.Engine, queued.Model));

        Assert.Equal(ProcessingStatus.Processing, library.Items.Single(r => r.Id == id).Status);
        Assert.Contains(MeetingMessageKeys.TranscribingInBackground, feedback.InfoKeys);
        Assert.Empty(delivery.Deliveries);
    }

    [Fact]
    public async Task Signed_out_an_after_Stop_engine_is_refused_for_4_s_because_the_Diduny_step_cannot_run()
    {
        services.NextRoute = new RunTimeRoute(MeetingEngineIds.ElevenLabs, null, null);
        services.IsSignedIn = false;
        services.TranslationAvailable = false;
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await controller.ToggleAsync(Translate);

        Assert.Equal(MeetingState.Idle, controller.State);
        var info = Assert.Single(feedback.Infos);
        Assert.Equal(MeetingTranslationKeys.NeedsSignIn, info.Key);
        Assert.Equal(TimeSpan.FromSeconds(4), info.Duration);
        Assert.Empty(translateFeedback.Sessions);
    }

    [Fact]
    public async Task A_plain_meeting_toggle_refuses_while_a_Translate_meeting_records()
    {
        await StartAsync();
        await controller.ToggleAsync();
        await controller.ToggleAsync(new MeetingStartRequest(MeetingKind.Meeting));
        Assert.Equal(MeetingState.Recording, controller.State);
        Assert.Equal([DictationMessageKeys.StopCurrentRecordingFirst, DictationMessageKeys.StopCurrentRecordingFirst], feedback.InfoKeys);
    }

    // Port of: LiveMeetingInputs.pickMeetingTranslationEngine and translateMeetingParts / finishMixedMeetingTranslation:
    // Cloud → Whisper while it records cuts to Record only on Whisper; Stop keeps the cloud span's translated text and
    // queues translateParts with only the Whisper stretch after it.
    [Fact]
    public async Task An_engine_switch_keeps_the_live_translation_and_queues_translateParts_for_the_rest()
    {
        queue.AcceptsRequests = true;
        await StartAsync();
        Say(Original("Привіт", "1", "uk"), Translated("Hello", "en", "uk"));
        await WaitForAsync(() => translateFeedback.Turns.Count == 1);
        Talk(2);
        controller.SwitchTranslationEngine(MeetingEngineIds.Whisper);

        Assert.False(controller.IsLive);
        Assert.Equal(MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.Whisper), controller.Running);
        Assert.Equal(new TranslateMeetingSession(services.Pair, MeetingEngineIds.Whisper, false), translateFeedback.Sessions[^1]);
        Talk(2);
        await controller.ToggleAsync(Translate);

        Assert.Equal(MeetingState.Success, controller.State);
        var (id, request) = Assert.Single(queue.Requests);
        Assert.Equal(Id, id);
        Assert.Equal(MeetingQueueAction.TranslateParts, request.Action);
        Assert.Equal("uk", request.TargetLanguage);
        Assert.Equal(2, request.Parts!.Count);
        Assert.Contains("Hello", Assert.IsType<MeetingTranscriptPart.LiveText>(request.Parts[0]).Text, StringComparison.Ordinal);
        var rest = Assert.IsType<MeetingTranscriptPart.AfterStop>(request.Parts[1]);
        Assert.Equal(MeetingEngineIds.Whisper, rest.Engine);
        Assert.True(rest.Range!.StartSeconds > 0);
        Assert.Empty(delivery.Deliveries);
        Assert.Empty(services.Queued);
    }

    [Fact]
    public void An_engine_pick_outside_a_Translate_meeting_is_ignored()
    {
        controller.SwitchTranslationEngine(MeetingEngineIds.Whisper);
        Assert.Equal(MeetingState.Idle, controller.State);
    }

    // Port of: the pair restart of MeetingEngineController.restartLive and translateMeetingParts: a restart is a new span,

    // so Stop hands both live texts to the queue as translateParts, in time order (Mac finishMixedMeetingTranslation).
    [Fact]
    public async Task A_pair_change_restarts_the_live_session_keeps_the_text_and_adds_a_marker()
    {
        queue.AcceptsRequests = true;
        await StartAsync();
        Say(Original("Привіт", "1", "uk"), Translated("Hello", "en", "uk"));
        await WaitForAsync(() => translateFeedback.Turns.Count == 1);
        Talk(1); // a span with no audio is dropped by TranslatePlan

        var enPl = new TranslationLanguagePair("en", "pl");
        await controller.ChangeTranslationPairAsync(enPl);

        Assert.Equal(2, cloud.Sessions.Count);
        Assert.Equal(new RealtimeTranslationConfig.TwoWay("en", "pl"), cloud.Session.Options!.Translation);
        Assert.Equal(2, translateFeedback.Turns.Count);
        Assert.Equal(MeetingTranslationKeys.PairChanged, translateFeedback.Turns[^1].Marker!.Key);
        Assert.Equal("pl", Saved.TranslationTargetLanguageCode);

        Say(Translated("Cześć", "pl", "en"));
        Talk(1);
        await controller.ToggleAsync(Translate);
        Assert.Equal(MeetingState.Success, controller.State);
        Assert.Equal(ProcessingStatus.Processing, Saved.Status);
        var (id, request) = Assert.Single(queue.Requests);
        Assert.Equal(Id, id);
        Assert.Equal(MeetingQueueAction.TranslateParts, request.Action);
        Assert.Equal("pl", request.TargetLanguage);
        var texts = request.Parts!.Select(p => Assert.IsType<MeetingTranscriptPart.LiveText>(p).Text).ToList();
        Assert.Equal(2, texts.Count);
        Assert.Contains("Hello", texts[0], StringComparison.Ordinal);
        Assert.Contains("Cześć", texts[1], StringComparison.Ordinal);
        Assert.Empty(delivery.Deliveries);
    }

}
