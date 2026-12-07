using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Dictation.Output;
using Diduny.Win.Core.Dictation.Silence;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Tests.Library;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Dictation;

// P5 S1 + S3 together in the controller: the Start route (own engine or Diduny Cloud), the live panel's engine switch
// from Diduny Cloud, the silence monitor on every route, and spoken commands only on Diduny Cloud's original text.
public sealed class DictationEngineIntegrationTests : LibraryTestBase
{
    private readonly FakeMicrophone mic = new();
    private readonly FakeDelivery delivery = new();
    private readonly FakeFeedback feedback = new();
    private readonly FakeCloud cloud = new();
    private readonly FakeDelays delays = new();
    private readonly ManualScheduler scheduler = new();
    private readonly FakeEngines switchEngines = new();
    private readonly RouteEngines routes = new();
    private readonly Monitors monitors = new();
    private readonly RecordingsLibrary library;
    private readonly DictationController controller;
    private DictationLiveSession? session;
    private int liveBegins;

    public DictationEngineIntegrationTests()
    {
        library = new RecordingsLibrary(Paths, Options());
        cloud.Clean = (text, _) => Task.FromResult(text);
        controller = new DictationController(new DictationControllerDependencies
        {
            Microphone = mic,
            Delivery = delivery,
            Feedback = feedback,
            Keyboard = new FakeKeyboard(),
            Host = new FakeHost(),
            Settings = new FakeSettings(),
            Cloud = cloud,
            Library = library,
            Recovery = new RecoveryStateManager(Paths),
            Scheduler = scheduler,
            Delay = delays.Delay,
            Clock = Clock,
            Engines = routes,
            SilenceMonitors = monitors,
            LiveOptions = new LiveOptions(start =>
            {
                liveBegins++;
                return session = new DictationLiveSession(start, new DictationLiveEnvironment
                {
                    Engines = switchEngines,
                    Cloud = cloud,
                    TranslateText = (text, target, _) => Task.FromResult($"[{target}] {text}"),
                    Delay = (wait, token) => wait == OutputPreviewScheduler.Debounce || wait == TimeSpan.Zero
                        ? Task.CompletedTask
                        : new TaskCompletionSource().Task,
                });
            }),
        });
    }

    private async Task StartRecordingAsync()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await controller.StartIfIdleAsync();
        Assert.Equal(DictationState.Recording, controller.State);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Starts_on_Cloud_switches_to_an_own_engine_and_the_silence_monitor_keeps_running()
    {
        await StartRecordingAsync();
        Assert.Equal(1, liveBegins);
        var monitor = Assert.IsType<Monitor>(monitors.Last);
        mic.Emit(Pcm.Speech());
        cloud.Session.Emit(new RealtimeToken("Привіт кома як справи", isFinal: true));
        scheduler.Advance(1);

        session!.PickEngine(MeetingEngineIds.ElevenLabs);
        await Eventually(() => session.Switcher.DidSwitch);
        Assert.True(session.Switcher.DidSwitch);
        var chunksBefore = monitor.Chunks;
        mic.Emit(Pcm.Speech());
        var own = Assert.Single(switchEngines.Live);
        Assert.True(own.Bytes > 0);
        Assert.Equal(chunksBefore + 1, monitor.Chunks); // The monitor hears the audio after the switch too.
        await Eventually(() => cloud.Session.Finalizes == 1);
        own.Say("general kenobi");

        await controller.StopIfRecordingAsync();

        Assert.True(monitor.Finished);
        Assert.Equal(DictationState.Success, controller.State);
        // A part ran on an own engine: the local lexicon only, no audio upload and no spoken commands ("кома" stays).
        var text = delivery.Deliveries.Single().Text;
        Assert.Contains("кома", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("general kenobi", text, StringComparison.Ordinal);
        Assert.Empty(cloud.Uploads);
    }

    [Fact]
    public async Task Starts_on_an_own_engine_without_a_live_session_and_without_spoken_commands()
    {
        var batch = new Batch("привіт кома як справи");
        routes.Next = new DictationEngineSession(
            new RunTimeRoute(MeetingEngineIds.Whisper, "ggml-tiny", null), null, batch, new EngineRequest(null, false, null), null);

        await StartRecordingAsync();
        var monitor = Assert.IsType<Monitor>(monitors.Last);
        mic.Emit(Pcm.Speech());
        mic.Emit(Pcm.Speech());

        await controller.StopIfRecordingAsync();

        Assert.Equal(0, liveBegins);
        Assert.Empty(cloud.Sessions);
        Assert.Equal(2, monitor.Chunks);
        Assert.True(monitor.Finished);
        Assert.Equal(1, batch.Runs);
        var text = delivery.Deliveries.Single().Text;
        Assert.Contains("кома", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(MeetingEngineIds.Whisper, Assert.Single(library.Items).GeneratedTranscriptProvenance?.Provider);
    }

    [Fact]
    public async Task Spoken_commands_apply_to_Cloud_original_text_with_a_live_session()
    {
        await StartRecordingAsync();
        Assert.Equal(1, liveBegins);
        cloud.Session.Emit(new RealtimeToken("Привіт кома як справи знак питання", isFinal: true));
        scheduler.Advance(1);

        await controller.StopIfRecordingAsync();

        Assert.Equal("привіт, як справи?", controller.LastTranscription);
        Assert.Null(Assert.Single(library.Items).GeneratedTranscriptProvenance);
    }

    [Fact]
    public async Task Spoken_commands_skip_a_picked_translation_output()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("Привіт кома як справи", isFinal: true));
        scheduler.Advance(1);
        session!.PickOutput(DictationOutput.Translation("en"));

        await controller.StopIfRecordingAsync();

        Assert.Contains("кома", delivery.Deliveries.Single().Text, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class LiveOptions(Func<DictationLiveStart, DictationLiveSession> make) : IDictationLiveOptions
    {
        public IDictationLiveSession? Begin(DictationLiveStart start) => make(start);
    }

    /// <summary>S1's Start route: Diduny Cloud unless <see cref="Next"/> names an own engine session.</summary>
    private sealed class RouteEngines : IDictationEngines
    {
        public DictationEngineSession? Next { get; set; }

        public bool CanFallBackToLocal => false;

        public DictationEngineStart Start(bool signedIn, string? translationTarget, Action<string, string> onLiveText) =>
            Next is { } own ? new DictationEngineStart(own, null) : DictationEngineStart.Cloud;

        public Task<string> TranscribeLocallyAsync(string wavPath, string? translationTarget, bool signedIn, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No local fall-back in these tests");
    }

    private sealed class Batch(string text) : IBatchTranscriber
    {
        public int Runs { get; private set; }

        public Task<EngineTranscript> TranscribeAsync(string wavPath, EngineRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult(new EngineTranscript(text, [], MeetingEngineIds.Whisper, "ggml-tiny"));
        }
    }

    private sealed class Monitors : ISilenceMonitorFactory
    {
        public Monitor? Last { get; private set; }

        public ISilenceMonitor? Create(DictationMode mode, Action<SilenceAutoStopDecision> onDecision) => Last = new Monitor();
    }

    private sealed class Monitor : ISilenceMonitor
    {
        private int chunks;

        public int Chunks => Volatile.Read(ref chunks);

        public bool Finished { get; private set; }

        public void Append(byte[] pcm16) => Interlocked.Increment(ref chunks);

        public void Finish() => Finished = true;
    }
}
