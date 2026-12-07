using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Dictation.Silence;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Engine;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.Library;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Meetings.Engine;

// P6 S1: MeetingController with engines (spec 11 sections 1.1, 3.3, 3.6 and 8): the start route, a switch mid-meeting,
// the stop plan over every span, the queue request, the silence stop with Silero and the call hold. The P3 flows stay
// in MeetingControllerTests (unchanged).
public sealed class MeetingControllerEngineTests : LibraryTestBase
{
    private readonly FakeMeetingAudioSources sources = new();
    private readonly FakeMeetingCloud cloud = new();
    private readonly RequestQueue queue = new();
    private readonly FakeMeetingFeedback feedback = new();
    private readonly PanelFeedback panel = new();
    private readonly FakeMeetingSettings settings = new() { AudioSource = MeetingAudioSource.SystemOnly };
    private readonly MeetingTestClock clock = new();
    private readonly FakeEngines engines = new();
    private readonly FakeCalls calls = new();
    private readonly Core.Meetings.Detection.CallActivityRelay relay = new();
    private readonly RecordingsLibrary library;
    private readonly MeetingController controller;

    public MeetingControllerEngineTests()
    {
        library = new RecordingsLibrary(Paths, Options());
        controller = new MeetingController(new MeetingControllerDependencies
        {
            AudioSources = sources,
            Power = new FakePowerEvents(),
            Cloud = cloud,
            Queue = queue,
            Delivery = new FakeMeetingDelivery(),
            Feedback = panel,
            Keyboard = new FakeMeetingKeyboard(),
            Host = new FakeMeetingHost(),
            Settings = settings,
            Library = library,
            Store = new InProgressRecordingStore(Paths.InProgressRecordingsDirectory),
            Recovery = new RecoveryStateManager(Paths),
            Scheduler = new ManualScheduler(),
            Delay = new HeldDelays().Delay,
            Clock = clock,
            MonotonicClock = clock,
            WorkQueue = new InlineMeetingWorkQueue(),
            IsSpeech = samples => samples.Any(s => Math.Abs(s) > 0.01f),
            Engines = engines,
            CallActivity = relay, // P6 integration: the app's relay over the detector
            CreateVad = () => Vad,
        });
        panel.Inner = feedback;
        relay.Attach(calls);
    }

    private FakeVad? Vad { get; set; }

    private async Task StartAsync(MeetingStartRequest? request = null)
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await controller.ToggleAsync(request ?? new MeetingStartRequest());
        Assert.Equal(MeetingState.Recording, controller.State);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }

    private void Talk(double seconds, bool silent = false)
    {
        for (var i = 0; i < Math.Round(seconds * 10); i++)
        {
            clock.Advance(0.1);
            sources.System.Emit(silent ? MeetingAudio.Silence() : MeetingAudio.Tone());
        }
    }

    [Fact]
    public async Task Cloud_5_s_then_Local_5_s_keeps_the_cloud_text_and_sends_only_the_Local_stretch_in_time_order()
    {
        await StartAsync();
        Talk(5);
        cloud.Session.Say("hello cloud");
        controller.SwitchTo(MeetingSegment.ThisPc);
        Assert.Equal(MeetingEngineTarget.Live(MeetingEngineIds.Whisper), controller.Running);
        Assert.Equal(MeetingEngineIds.Whisper, panel.Segment!.Value.Engine);
        Talk(5);
        await controller.ToggleAsync();

        var parts = Assert.IsType<MeetingStopPlan.Parts>(controller.LastStopPlan);
        Assert.Equal(MeetingEngineIds.Whisper, parts.Engine);
        Assert.Equal("base", parts.ModelId);
        Assert.Equal(2, parts.Items.Count);
        Assert.Contains("hello cloud", Assert.IsType<MeetingTranscriptPart.LiveText>(parts.Items[0]).Text, StringComparison.Ordinal);
        var local = Assert.IsType<MeetingTranscriptPart.AfterStop>(parts.Items[1]);
        Assert.Equal(5, local.Range!.StartSeconds, 3);
        Assert.Equal(10, local.Range.EndSeconds, 3);

        var (_, request) = Assert.Single(queue.Requests);
        Assert.Equal(MeetingQueueAction.TranscribeParts, request.Action);
        Assert.Equal(parts.Items, request.Parts);
        Assert.Equal(MeetingEngineKeys.StopPartsPc, panel.StopLine!.Key);

        // One realtime session only: the cloud stretch is never uploaded again.
        Assert.Single(cloud.Sessions);
        Assert.Equal(5 * 16000 * 2, cloud.Session.AudioBytes);
        Assert.Equal(5 * 16000 * 2, engines.Live.Single().Bytes);
    }

    [Fact]
    public async Task Switching_Cloud_to_Local_keeps_earlier_live_text()
    {
        await StartAsync();
        Talk(2);
        cloud.Session.Say("before the switch");
        controller.SwitchTo(MeetingSegment.ThisPc);
        Assert.Contains("before the switch", panel.LiveText, StringComparison.Ordinal);
        engines.Live.Single().Preview("local words");
        Assert.Contains("before the switch", panel.LiveText, StringComparison.Ordinal);
        Assert.Contains("local words", panel.LiveText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_switch_to_Local_with_no_model_keeps_Cloud_and_says_why()
    {
        engines.LocalReady = false;
        await StartAsync();
        controller.SwitchTo(MeetingSegment.ThisPc);
        Assert.Equal(MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud), controller.Running);
        Assert.Equal(MeetingEngineKeys.SwitchNoModel, panel.Line!.Key);
        Assert.Empty(engines.Live);
    }

    [Fact]
    public async Task A_Local_meeting_is_a_draft_that_Whisper_redoes_after_Stop()
    {
        await StartAsync(new MeetingStartRequest(Segment: MeetingSegment.ThisPc));
        Assert.Empty(cloud.Sessions);
        Talk(2);
        engines.Live.Single().Preview("draft");
        await controller.ToggleAsync();

        Assert.Equal(new MeetingStopPlan.WholeRecording(MeetingEngineIds.Whisper, "base", MeetingStopPlan.PlanReason.LiveDraft), controller.LastStopPlan);
        var (_, request) = Assert.Single(queue.Requests);
        Assert.Equal(MeetingQueueAction.Transcribe, request.Action);
        Assert.Equal(MeetingEngineIds.Whisper, request.EngineOverride);
    }

    [Fact]
    public async Task Local_not_ready_refuses_the_start()
    {
        engines.LocalReady = false;
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await controller.ToggleAsync(new MeetingStartRequest(Segment: MeetingSegment.ThisPc));
        Assert.Equal(MeetingState.Idle, controller.State);
        Assert.Contains(EngineMessageKeys.LocalEngineNotReady, feedback.InfoKeys);
    }

    [Fact]
    public async Task Record_only_mid_meeting_stops_the_cloud_audio_and_the_rest_goes_to_its_engine()
    {
        await StartAsync();
        Talk(3);
        cloud.Session.Say("said live");
        controller.SwitchTo(MeetingSegment.RecordOnly);
        Talk(3);
        await controller.ToggleAsync();

        Assert.Equal(3 * 16000 * 2, cloud.Session.AudioBytes);
        var parts = Assert.IsType<MeetingStopPlan.Parts>(controller.LastStopPlan);
        Assert.Equal(MeetingEngineIds.Whisper, parts.Engine);
        Assert.Equal(3, Assert.IsType<MeetingTranscriptPart.AfterStop>(parts.Items[^1]).Range!.StartSeconds, 3);
    }

    [Fact]
    public async Task ElevenLabs_says_no_speaker_labels_for_3_s()
    {
        await StartAsync(new MeetingStartRequest(EngineOverride: MeetingEngineIds.ElevenLabs));
        var info = Assert.Single(feedback.Infos, i => i.Key == MeetingEngineKeys.NoSpeakerLabels);
        Assert.Equal(TimeSpan.FromSeconds(3), info.Duration);
    }

    // MARK: - Silence (spec 11 section 8)

    [Fact]
    public async Task Silero_decides_speech_when_it_loads()
    {
        settings.SilenceAutoStopEnabled = true;
        settings.SilenceAutoStopSeconds = 5;
        Vad = new FakeVad(0.9f);
        await StartAsync();

        // The tone would be speech for the energy detector; Silero says silence.
        Talk(2);
        Vad.Probability = 0.1f;
        Talk(6);
        await WaitForAsync(() => controller.State == MeetingState.Success);
        await controller.SilenceStopCompletion; // the folder cleanup runs after Success; Dispose deletes the folder
        Assert.True(Vad.Frames > 0);
    }

    [Fact]
    public async Task An_active_call_holds_the_silence_stop_with_no_countdown()
    {
        settings.SilenceAutoStopEnabled = true;
        settings.SilenceAutoStopSeconds = 5;
        calls.IsCallActive = true;
        await StartAsync();
        Talk(20, silent: true);
        Assert.Equal(MeetingState.Recording, controller.State);
        Assert.DoesNotContain(feedback.Countdowns, c => c is not null);

        // The call ends: the timer counts from the last restart.
        calls.IsCallActive = false;
        Talk(6, silent: true);
        await WaitForAsync(() => controller.State == MeetingState.Success);
        await controller.SilenceStopCompletion; // the folder cleanup runs after Success; Dispose deletes the folder
        Assert.Contains(1, feedback.Countdowns);
    }

    [Fact]
    public void The_call_relay_reads_no_call_until_attached_then_the_detector()
    {
        var unattached = new Core.Meetings.Detection.CallActivityRelay();
        Assert.False(unattached.IsCallActive);
        var changes = new List<CallEvent>();
        unattached.Changed += changes.Add;
        var detector = new FakeCalls { IsCallActive = true };
        unattached.Attach(detector);
        Assert.True(unattached.IsCallActive);
        detector.Raise(new CallEvent(CallEventKind.Ended, CallClient.Teams, "Teams"));
        Assert.Equal(CallEventKind.Ended, Assert.Single(changes).Kind);
    }

    [Fact]
    public void Stop_after_silence_is_on_when_unset_and_keeps_a_stored_off()

    {
        var path = Path.Combine(Root, "settings.json");
        Assert.True(SettingsStore.Load(path).MeetingSilenceAutoStopEnabled);
        SettingsStore.Load(path).MeetingSilenceAutoStopEnabled = false;
        Assert.False(SettingsStore.Load(path).MeetingSilenceAutoStopEnabled);
    }

    private sealed class RequestQueue : IMeetingTranscriptionQueue
    {
        public List<(Guid Id, MeetingQueueRequest Request)> Requests { get; } = [];

        public bool Enqueue(Guid recordingId, QueueJournalEntry.QueueAction action, string? textIfItFails = null) =>
            Enqueue(recordingId, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize) { TextIfItFails = textIfItFails });

        public bool Enqueue(Guid recordingId, MeetingQueueRequest request)
        {
            Requests.Add((recordingId, request));
            return true;
        }
    }

    /// <summary>Records the P6 panel calls; the rest goes to the P3 fake.</summary>
    private sealed class PanelFeedback : IMeetingFeedback
    {
        public FakeMeetingFeedback Inner { get; set; } = new();

        public (MeetingSegment Segment, string Engine)? Segment { get; private set; }

        public MeetingPanelLine? Line { get; private set; }

        public MeetingStopLine? StopLine { get; private set; }

        public string LiveText => Inner.LiveText;

        public void ShowState(MeetingState state, DictationMessage? error) => Inner.ShowState(state, error);

        public void ShowLiveText(IReadOnlyList<TimedTranscriptSegment> segments, string provisionalText) => Inner.ShowLiveText(segments, provisionalText);

        public void ShowLevel(float level) => Inner.ShowLevel(level);

        public void ShowConnectionStatus(RealtimeConnectionStatus status) => Inner.ShowConnectionStatus(status);

        public void ShowInfo(DictationMessage message) => Inner.ShowInfo(message);

        public void ShowNotice(DictationMessage message) => Inner.ShowNotice(message);

        public void ShowSilenceCountdown(int? seconds) => Inner.ShowSilenceCountdown(seconds);

        public void PlayCompletionSound() => Inner.PlayCompletionSound();

        public void ShowSegment(MeetingSegment segment, string engineId, bool switchable) => Segment = (segment, engineId);

        public void ShowMeetingLine(MeetingPanelLine? line) => Line = line;

        public void ShowStopLine(MeetingStopLine? line) => StopLine = line;
    }

    private sealed class FakeCalls : ICallActivity
    {
        public event Action<CallEvent>? Changed;

        public bool IsCallActive { get; set; }

        public void Raise(CallEvent change) => Changed?.Invoke(change);
    }

    internal sealed class FakeVad(float probability) : ISileroVad
    {
        public float Probability { get; set; } = probability;

        public int Frames { get; private set; }

        public IReadOnlyList<float>? DetectSpeech(ReadOnlySpan<float> samples)
        {
            Frames += samples.Length / MeetingSpeechDetector.FrameSize;
            return [.. Enumerable.Repeat(Probability, samples.Length / MeetingSpeechDetector.FrameSize)];
        }

        public void Dispose()
        {
        }
    }

    internal sealed class FakeLive : ILiveTranscriber
    {
        private string committed = string.Empty;
        private string preview = string.Empty;

        public event Action<string, string>? TextChanged;

        public event Action<EngineFailure>? Failed;

        public int Bytes { get; private set; }

        public Task StartAsync(EngineRequest request, CancellationToken cancellationToken) => Task.CompletedTask;

        public void Append(ReadOnlyMemory<byte> pcm16) => Bytes += pcm16.Length;

        public void Preview(string text)
        {
            preview = text;
            TextChanged?.Invoke(committed, text);
        }

        public void Fail() => Failed?.Invoke(EngineFailure.Other);

        public Task<string> FinishAsync(TimeSpan tailCap, CancellationToken cancellationToken) => Task.FromResult(committed + preview);

        public Task CancelAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Cloud: Diduny Cloud; Local: Whisper "base"; Record only: Whisper.</summary>
    private sealed class FakeEngines : IMeetingEngines
    {
        public bool LocalReady { get; set; } = true;

        public List<FakeLive> Live { get; } = [];

        public string RecordOnlyEngine => MeetingEngineIds.Whisper;

        public string EngineFor(MeetingSegment segment) => segment == MeetingSegment.Cloud ? MeetingEngineIds.DidunyCloud : MeetingEngineIds.Whisper;

        public MeetingStartRoute RouteStart(MeetingSegment? segment, string? engineOverride)
        {
            var start = segment ?? MeetingSegment.Cloud;
            if (start == MeetingSegment.ThisPc)
            {
                return new MeetingStartRoute(MeetingEngineTarget.Live(MeetingEngineIds.Whisper), RecordOnlyEngine, LocalReady ? null : StartRefusal.LocalEngineNotReady);
            }

            return new MeetingStartRoute(MeetingEngineTarget.Live(engineOverride ?? MeetingEngineIds.DidunyCloud), RecordOnlyEngine);
        }

        public EngineFailure? Readiness(MeetingEngineTarget target) =>
            target.IsLive && target.Engine == MeetingEngineIds.Whisper && !LocalReady ? EngineFailure.NoModel : null;

        public ILiveTranscriber? CreateLive(string engine)
        {
            var live = new FakeLive();
            Live.Add(live);
            return live;
        }

        public MeetingEngineResolution ResolveAfterStop(string engine) => engine switch
        {
            MeetingEngineIds.Whisper => new MeetingEngineResolution(engine, "base"),
            MeetingEngineIds.DidunyCloud => new MeetingEngineResolution(engine),
            _ => MeetingEngineResolution.None,
        };
    }
}
