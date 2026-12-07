using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Dictation.Output;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Tests.Library;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Dictation;

/// <summary>An own live engine for the switch: ready, text on demand.</summary>
internal sealed class FakeLiveTranscriber : ILiveTranscriber
{
    public event Action<string, string>? TextChanged;

    public event Action<EngineFailure>? Failed;

    public int Bytes { get; private set; }

    public int Finishes { get; private set; }

    public Task StartAsync(EngineRequest request, CancellationToken cancellationToken) => Task.CompletedTask;

    public void Append(ReadOnlyMemory<byte> pcm16) => Bytes += pcm16.Length;

    public Task<string> FinishAsync(TimeSpan tailCap, CancellationToken cancellationToken)
    {
        Finishes++;
        return Task.FromResult(string.Empty);
    }

    public Task CancelAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void Say(string committed, string provisional = "") => TextChanged?.Invoke(committed, provisional);

    public void Fail() => Failed?.Invoke(EngineFailure.Other);
}

/// <summary>Diduny Cloud plus a ready live ElevenLabs; Whisper has no model.</summary>
internal sealed class FakeEngines : ITranscriptionEngines
{
    public List<FakeLiveTranscriber> Live { get; } = [];

    public EngineReadiness Readiness(string engineId, SttJob job) => new(engineId switch
    {
        MeetingEngineIds.ElevenLabs => EngineReadinessState.Ready,
        MeetingEngineIds.Whisper => EngineReadinessState.NotDownloaded,
        _ => EngineReadinessState.Ready,
    });

    public EngineChoice DefaultFor(SttJob job) => new(MeetingEngineIds.DidunyCloud);

    public ILiveTranscriber? CreateLive(EngineChoice choice, SttJob job)
    {
        var live = new FakeLiveTranscriber();
        Live.Add(live);
        return live;
    }

    public IBatchTranscriber? Batch(EngineChoice choice) => null;
}

// The P5 S3 controller flow: Start on Diduny Cloud, a pick of another engine, Stop composes both parts.
public sealed class DictationLiveSessionTests : LibraryTestBase
{
    private readonly FakeMicrophone mic = new();
    private readonly FakeDelivery delivery = new();
    private readonly FakeFeedback feedback = new();
    private readonly FakeCloud cloud = new();
    private readonly FakeDelays delays = new();
    private readonly ManualScheduler scheduler = new();
    private readonly FakeEngines engines = new();
    private readonly RecordingsLibrary library;
    private readonly DictationController controller;
    private readonly List<(string Text, string Target)> translations = [];
    private DictationLiveSession? session;

    private sealed class LiveOptions(Func<DictationLiveStart, DictationLiveSession> make) : IDictationLiveOptions
    {
        public IDictationLiveSession? Begin(DictationLiveStart start) => make(start);
    }

    public DictationLiveSessionTests()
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
            Scheduler = scheduler,
            Delay = delays.Delay,
            Clock = Clock,
            LiveOptions = new LiveOptions(start => session = new DictationLiveSession(start, new DictationLiveEnvironment
            {
                Engines = engines,
                Cloud = cloud,
                TranslateText = (text, target, _) =>
                {
                    translations.Add((text, target));
                    return Task.FromResult($"[{target}] {text}");
                },
                // The connect budget never runs out; the preview debounce is immediate.
                Delay = (wait, token) => wait == OutputPreviewScheduler.Debounce || wait == TimeSpan.Zero
                    ? Task.CompletedTask
                    : new TaskCompletionSource().Task,
            })),
        });
    }

    private async Task StartRecordingAsync()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await controller.StartIfIdleAsync();
        Assert.Equal(DictationState.Recording, controller.State);
        Assert.NotNull(session);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Cloud_then_an_own_engine_pastes_both_parts_in_order_without_server_cleanup()
    {
        await StartRecordingAsync();
        mic.Emit(Pcm.Speech());
        cloud.Session.Emit(new RealtimeToken("hello there", isFinal: true));
        scheduler.Advance(1);
        Assert.True(session!.CanSwitchEngine);

        session.PickEngine(MeetingEngineIds.ElevenLabs);
        await Eventually(() => session.Switcher.DidSwitch);
        Assert.True(session.Switcher.DidSwitch);
        mic.Emit(Pcm.Speech());
        var own = Assert.Single(engines.Live);
        Assert.True(own.Bytes > 0);
        await Eventually(() => cloud.Session.Finalizes == 1); // The Cloud tail finishes once.
        own.Say("general kenobi");

        await controller.StopIfRecordingAsync();

        Assert.Equal(DictationState.Success, controller.State);
        Assert.Equal("hello there general kenobi", controller.LastTranscription);
        // An own engine ran: the pasted text is not the server-cleaned one (FakeCloud prefixes "cleaned ").
        Assert.Empty(cloud.Uploads);
        Assert.Equal(1, own.Finishes);
        Assert.Equal(1, cloud.Session.Finalizes);
    }

    [Fact]
    public async Task A_pick_of_an_engine_that_is_not_ready_keeps_Cloud_with_a_reason()
    {
        await StartRecordingAsync();
        session!.PickEngine(MeetingEngineIds.Whisper);
        Assert.Empty(engines.Live);
        Assert.Equal(EngineFailure.NoModel, session.SwitchFailure);
        Assert.Equal(MeetingEngineIds.DidunyCloud, session.SelectedEngine);
    }

    [Fact]
    public async Task A_picked_output_is_pasted_and_previewed_while_recording()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("Привіт", isFinal: true));
        scheduler.Advance(1);
        session!.PickOutput(DictationOutput.Translation("en"));
        await Eventually(() => session.Store.IsShowingConvertedPreview);
        Assert.Equal("[en] Привіт", session.Store.VisibleText);

        await controller.StopIfRecordingAsync();

        Assert.Equal(DictationState.Success, controller.State);
        Assert.Contains("[en] Привіт", delivery.Deliveries.Single().Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_spoken_command_pastes_the_other_words_translated()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("Зустріч у вівторок. Translate into Spanish.", isFinal: true));
        scheduler.Advance(1);
        Assert.Equal(DictationOutput.Translation("es"), session!.Store.SelectedOutput);

        await controller.StopIfRecordingAsync();

        Assert.Contains(("Зустріч у вівторок.", "es"), translations);
        Assert.Equal("cleaned [es] Зустріч у вівторок", delivery.Deliveries.Single().Text); // Cloud: cleaned, never the command.
    }

    [Fact]
    public async Task Cancel_finishes_nothing()
    {
        await StartRecordingAsync();
        session!.PickEngine(MeetingEngineIds.ElevenLabs);
        await Eventually(() => session.Switcher.DidSwitch);

        await controller.CancelAsync();

        Assert.Empty(delivery.Deliveries);
        Assert.Equal(0, engines.Live[0].Finishes);
        Assert.False(session.CanSwitchEngine);
    }
}
