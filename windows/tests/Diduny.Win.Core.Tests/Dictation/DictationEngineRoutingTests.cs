using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Tests.Library;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Dictation;

// Spec 10 section 19.2 S1 controller checks: a Whisper engine pastes Whisper text; a cloud usage limit with a model falls
// back to it with the switching message; signed out with a model runs Whisper; a local engine that is not ready refuses.
public sealed class DictationEngineRoutingTests : LibraryTestBase
{
    private readonly FakeMicrophone mic = new();
    private readonly FakeDelivery delivery = new();
    private readonly FakeFeedback feedback = new();
    private readonly FakeCloud cloud = new();
    private readonly FakeDelays delays = new();
    private readonly FakeEngines engines = new();
    private readonly RecordingsLibrary library;
    private readonly DictationController controller;

    public DictationEngineRoutingTests()
    {
        library = new RecordingsLibrary(Paths, Options());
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
            Scheduler = new ManualScheduler(),
            Delay = delays.Delay,
            Clock = Clock,
            Engines = engines,
        });
    }

    private sealed class FakeBatch(string text) : IBatchTranscriber
    {
        public List<string> Paths { get; } = [];

        public Task<EngineTranscript> TranscribeAsync(string wavPath, EngineRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            Paths.Add(wavPath);
            Assert.True(File.Exists(wavPath));
            return Task.FromResult(new EngineTranscript(text, [], MeetingEngineIds.Whisper, "ggml-tiny"));
        }
    }

    private sealed class FakeEngines : IDictationEngines
    {
        public FakeBatch Whisper { get; } = new("whisper text");

        public Func<bool, DictationEngineStart> OnStart { get; set; } = _ => DictationEngineStart.Cloud;

        public List<bool> Starts { get; } = [];

        public bool CanFallBackToLocal { get; set; }

        public int LocalRuns { get; private set; }

        public DictationEngineSession WhisperSession() =>
            new(new RunTimeRoute(MeetingEngineIds.Whisper, "ggml-tiny", null), null, Whisper, new EngineRequest(null, false, null), null);

        public DictationEngineStart Start(bool signedIn, string? translationTarget, Action<string, string> onLiveText)
        {
            Starts.Add(signedIn);
            return OnStart(signedIn);
        }

        public Task<string> TranscribeLocallyAsync(string wavPath, string? translationTarget, bool signedIn, CancellationToken cancellationToken)
        {
            LocalRuns += 1;
            return Task.FromResult("local text");
        }
    }

    private async Task RecordAndStopAsync()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await controller.StartIfIdleAsync();
        Assert.Equal(DictationState.Recording, controller.State);
        for (var i = 0; i < 5; i++)
        {
            mic.Emit(Pcm.Speech());
        }

        await controller.StopIfRecordingAsync();
    }

    [Fact]
    public async Task Whisper_engine_pastes_Whisper_text_without_the_cloud()
    {
        engines.OnStart = _ => new DictationEngineStart(engines.WhisperSession(), null);

        await RecordAndStopAsync();

        Assert.Equal("whisper text", controller.LastTranscription);
        Assert.Equal("whisper text", delivery.Deliveries.Single().Text);
        Assert.Single(engines.Whisper.Paths);
        Assert.Empty(cloud.Uploads);
        Assert.Empty(cloud.Sessions);
        var row = Assert.Single(library.Items);
        Assert.Equal(MeetingEngineIds.Whisper, row.GeneratedTranscriptProvenance?.Provider);
    }

    [Fact]
    public async Task Cloud_usage_limit_with_a_model_falls_back_to_it()
    {
        engines.CanFallBackToLocal = true;
        cloud.Transcribe = (_, _) => throw new UsageLimitExceededException(2, 2);

        await RecordAndStopAsync();

        Assert.Contains(EngineMessageKeys.CloudLimitSwitching, feedback.InfoKeys);
        Assert.Equal(TimeSpan.FromSeconds(2.0), feedback.Infos.Single(i => i.Key == EngineMessageKeys.CloudLimitSwitching).Duration);
        Assert.Equal(1, engines.LocalRuns);
        Assert.Equal("local text", delivery.Deliveries.Single().Text);
        Assert.Equal(MeetingEngineIds.Whisper, Assert.Single(library.Items).GeneratedTranscriptProvenance?.Provider);
    }

    [Fact]
    public async Task Cloud_usage_limit_without_a_model_keeps_the_v1_error()
    {
        cloud.Transcribe = (_, _) => throw new UsageLimitExceededException(2, 2);

        await RecordAndStopAsync();

        Assert.Equal(DictationMessageKeys.CloudLimitNoLocalModel, feedback.Errors[^1]!.Key);
        Assert.Equal(0, engines.LocalRuns);
    }

    [Fact]
    public async Task Signed_out_with_a_model_runs_Whisper()
    {
        cloud.IsSignedIn = false;
        engines.OnStart = signedIn => signedIn ? DictationEngineStart.Cloud : new DictationEngineStart(engines.WhisperSession(), null);

        await RecordAndStopAsync();

        Assert.Equal([false], engines.Starts);
        Assert.Equal("whisper text", delivery.Deliveries.Single().Text);
    }

    [Theory]
    [InlineData(StartRefusal.SignedOut, DictationMessageKeys.SignInRequired)]
    [InlineData(StartRefusal.LocalEngineNotReady, EngineMessageKeys.LocalEngineNotReady)]
    [InlineData(StartRefusal.EngineUnavailable, EngineMessageKeys.EngineUnavailable)]
    public async Task A_refused_route_ends_in_error_without_recording(StartRefusal refusal, string key)
    {
        engines.OnStart = _ => new DictationEngineStart(null, refusal);
        await library.LoadAsync(TestContext.Current.CancellationToken);

        await controller.StartIfIdleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Equal(key, feedback.Errors[^1]!.Key);
        Assert.Equal(0, mic.Starts);
    }
}
