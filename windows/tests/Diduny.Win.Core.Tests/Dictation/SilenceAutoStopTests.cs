using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Dictation.Silence;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.Library;
using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Tests.Dictation;

// Port of: SilenceAutoStopTests (DidunyTests/SilenceAutoStopTests.swift)
// The two monitor tests run against a fake ISileroVad and a manual clock: the bundled-model run belongs to the native
// binding (S1). Added: the Modes options, the settings factory, and the controller's decision handling.
public sealed class SilenceAutoStopTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(double seconds) => Start.AddSeconds(seconds);

    // MARK: - SpeechProbabilityGate

    [Fact]
    public void Gate_opens_above_the_on_threshold_and_closes_only_below_the_off_threshold()
    {
        var gate = new SpeechProbabilityGate(onThreshold: 0.5f, offThreshold: 0.35f);

        Assert.False(gate.Update(0.4f));
        Assert.True(gate.Update(0.6f));
        Assert.True(gate.Update(0.4f));
        Assert.False(gate.Update(0.3f));
        Assert.False(gate.Update(0.45f));
    }

    // MARK: - SilenceAutoStopTimer

    [Fact]
    public void Stops_after_the_timeout_with_a_countdown_in_the_last_three_seconds()
    {
        var timer = new SilenceAutoStopTimer(TimeSpan.FromSeconds(5));

        Assert.Equal(SilenceAutoStopDecision.KeepRecording, timer.Update(true, At(0)));
        Assert.Equal(SilenceAutoStopDecision.KeepRecording, timer.Update(false, At(1.9)));
        Assert.Equal(SilenceAutoStopDecision.Countdown(3), timer.Update(false, At(2)));
        Assert.Equal(SilenceAutoStopDecision.Countdown(2), timer.Update(false, At(3.5)));
        Assert.Equal(SilenceAutoStopDecision.Countdown(1), timer.Update(false, At(4.2)));
        Assert.Equal(SilenceAutoStopDecision.Stop, timer.Update(false, At(5)));
    }

    [Fact]
    public void Stop_is_reported_only_once()
    {
        var timer = new SilenceAutoStopTimer(TimeSpan.FromSeconds(2));

        timer.Update(true, At(0));
        Assert.Equal(SilenceAutoStopDecision.Stop, timer.Update(false, At(2)));
        Assert.Equal(SilenceAutoStopDecision.KeepRecording, timer.Update(false, At(3)));
        Assert.Equal(SilenceAutoStopDecision.KeepRecording, timer.Update(true, At(4)));
    }

    [Fact]
    public void Never_stops_before_the_first_speech()
    {
        var timer = new SilenceAutoStopTimer(TimeSpan.FromSeconds(1));

        Assert.Equal(SilenceAutoStopDecision.KeepRecording, timer.Update(false, At(0)));
        Assert.Equal(SilenceAutoStopDecision.KeepRecording, timer.Update(false, At(60)));
    }

    [Fact]
    public void Speech_during_the_countdown_cancels_it()
    {
        var timer = new SilenceAutoStopTimer(TimeSpan.FromSeconds(5));

        timer.Update(true, At(0));
        Assert.Equal(SilenceAutoStopDecision.Countdown(2), timer.Update(false, At(3)));
        Assert.Equal(SilenceAutoStopDecision.KeepRecording, timer.Update(true, At(3.5)));
        Assert.Equal(SilenceAutoStopDecision.KeepRecording, timer.Update(false, At(5)));
        Assert.Equal(SilenceAutoStopDecision.Stop, timer.Update(false, At(8.5)));
    }

    [Fact]
    public void Pauses_shorter_than_the_timeout_never_stop()
    {
        var timer = new SilenceAutoStopTimer(TimeSpan.FromSeconds(5));

        for (var second = 0.0; second <= 60; second += 4.5)
        {
            Assert.Equal(SilenceAutoStopDecision.KeepRecording, timer.Update(true, At(second)));
            Assert.NotEqual(SilenceAutoStopDecision.Stop, timer.Update(false, At(second + 4.4)));
        }
    }

    [Fact]
    public void A_short_timeout_counts_down_the_whole_window()
    {
        var timer = new SilenceAutoStopTimer(TimeSpan.FromSeconds(2));

        timer.Update(true, At(0));
        Assert.Equal(SilenceAutoStopDecision.Countdown(2), timer.Update(false, At(0.1)));
        Assert.Equal(SilenceAutoStopDecision.Countdown(1), timer.Update(false, At(1.5)));
    }

    // MARK: - SilenceAutoStopMonitor

    [Fact]
    public async Task Monitor_stops_after_speech_then_silence()
    {
        var clock = new ManualWallClock(Start);
        var decisions = new List<SilenceAutoStopDecision>();
        var vad = new FakeVad();
        var monitor = new SilenceAutoStopMonitor(vad, TimeSpan.FromSeconds(1), decisions.Add, clock);

        monitor.Append(Frames(0.5f, 4));
        await monitor.IdleAsync();
        for (var i = 0; i < 30 && !decisions.Contains(SilenceAutoStopDecision.Stop); i++)
        {
            clock.UtcNow = clock.UtcNow.AddMilliseconds(100);
            monitor.Append(Frames(0, 3));
            await monitor.IdleAsync();
        }

        Assert.Equal(SilenceAutoStopDecision.Countdown(1), decisions[0]);
        Assert.Equal(SilenceAutoStopDecision.Stop, decisions[^1]);
        Assert.Equal(2, decisions.Count);

        monitor.Finish();
        await monitor.IdleAsync();
        Assert.True(vad.Disposed);
    }

    [Fact]
    public async Task Monitor_never_stops_on_silence_alone()
    {
        var clock = new ManualWallClock(Start);
        var decisions = new List<SilenceAutoStopDecision>();
        var monitor = new SilenceAutoStopMonitor(new FakeVad(), TimeSpan.FromSeconds(1), decisions.Add, clock);

        for (var i = 0; i < 15; i++)
        {
            clock.UtcNow = clock.UtcNow.AddMilliseconds(100);
            monitor.Append(Frames(0, 3));
            await monitor.IdleAsync();
        }

        Assert.Empty(decisions);
    }

    [Fact]
    public async Task Monitor_buffers_partial_frames_and_reads_pcm16()
    {
        var vad = new FakeVad();
        var monitor = new SilenceAutoStopMonitor(vad, TimeSpan.FromSeconds(1), _ => { }, new ManualWallClock(Start));

        monitor.Append(new byte[300 * 2]);
        monitor.Append(new byte[300 * 2]);
        await monitor.IdleAsync();

        Assert.Equal([512], vad.Calls);
    }

    // MARK: - Options and factory

    [Fact]
    public void Dictation_options_are_3_5_10_plus_a_stored_value()
    {
        Assert.Equal([3, 5, 10], SilenceAutoStopOptions.Dictation(5));
        Assert.Equal([3, 5, 7, 10], SilenceAutoStopOptions.Dictation(7));
    }

    [Fact]
    public void Factory_follows_each_mode_switch_and_a_missing_model()
    {
        var dir = Path.Combine(Path.GetTempPath(), "diduny-silence-" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = SettingsStore.Load(Path.Combine(dir, "settings.json"));
            settings.DictationSilenceAutoStopEnabled = true;
            settings.TranslationSilenceAutoStopEnabled = false;
            var factory = new SettingsSilenceMonitorFactory(settings, () => new FakeVad());

            Assert.NotNull(factory.Create(DictationMode.Voice, _ => { }));
            Assert.Null(factory.Create(DictationMode.Translation, _ => { }));
            Assert.Null(new SettingsSilenceMonitorFactory(settings, () => null).Create(DictationMode.Voice, _ => { }));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private static float[] Frames(float value, int count) => Enumerable.Repeat(value, count * SilenceAutoStopMonitor.FrameSize).ToArray();

    internal sealed class ManualWallClock(DateTimeOffset now) : IWallClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    /// <summary>Speech when any sample of the frame is louder than -60 dBFS.</summary>
    internal sealed class FakeVad : ISileroVad
    {
        public List<int> Calls { get; } = [];

        public bool Disposed { get; private set; }

        public IReadOnlyList<float>? DetectSpeech(ReadOnlySpan<float> samples)
        {
            Calls.Add(samples.Length);
            var result = new List<float>();
            for (var i = 0; i < samples.Length; i += SilenceAutoStopMonitor.FrameSize)
            {
                var frame = samples.Slice(i, Math.Min(SilenceAutoStopMonitor.FrameSize, samples.Length - i));
                var loud = false;
                foreach (var sample in frame)
                {
                    loud |= Math.Abs(sample) > 0.001f;
                }

                result.Add(loud ? 0.9f : 0.1f);
            }

            return result;
        }

        public void Dispose() => Disposed = true;
    }
}

/// <summary>The controller's side of "Stop after silence" (applySilenceDecision in AppDelegate+SilenceAutoStop.swift).</summary>
public sealed class SilenceAutoStopControllerTests : LibraryTestBase
{
    private readonly FakeMicrophone mic = new();
    private readonly FakeDelivery delivery = new();
    private readonly FakeFeedback feedback = new();
    private readonly FakeKeyboard keyboard = new();
    private readonly FakeCloud cloud = new();
    private readonly FakeMonitors monitors = new();
    private readonly RecordingsLibrary library;
    private readonly DictationController controller;

    public SilenceAutoStopControllerTests()
    {
        library = new RecordingsLibrary(Paths, Options());
        controller = new DictationController(new DictationControllerDependencies
        {
            Microphone = mic,
            Delivery = delivery,
            Feedback = feedback,
            Keyboard = keyboard,
            Host = new FakeHost(),
            Settings = new FakeSettings(),
            Cloud = cloud,
            Library = library,
            Recovery = new RecoveryStateManager(Paths),
            Scheduler = new ManualScheduler(),
            Delay = new FakeDelays().Delay,
            Clock = Clock,
            SilenceMonitors = monitors,
        });
    }

    private async Task StartRecordingAsync()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await controller.StartIfIdleAsync();
        Assert.Equal(DictationState.Recording, controller.State);
    }

    [Fact]
    public async Task The_monitor_gets_the_microphone_audio()
    {
        await StartRecordingAsync();
        mic.Emit(Pcm.Speech());

        Assert.Equal(DictationMode.Voice, monitors.Mode);
        Assert.Single(monitors.Monitor!.Chunks);
    }

    [Fact]
    public async Task Five_seconds_of_silence_after_speech_stop_the_recording()
    {
        var clock = new SilenceAutoStopTests.ManualWallClock(Clock.UtcNow);
        SilenceAutoStopMonitor? monitor = null;
        monitors.Real = onDecision => monitor = new SilenceAutoStopMonitor(new SilenceAutoStopTests.FakeVad(), TimeSpan.FromSeconds(5), onDecision, clock);
        await StartRecordingAsync();

        mic.Emit(Pcm.Speech(2048));
        cloud.Session.Emit(new RealtimeToken("hello", isFinal: true));
        await monitor!.IdleAsync();
        for (var i = 0; i < 10 && controller.State == DictationState.Recording; i++)
        {
            clock.UtcNow = clock.UtcNow.AddSeconds(0.5);
            mic.Emit(Pcm.Silence(2048));
            await monitor.IdleAsync();
        }

        await Wait.Until(() => controller.State == DictationState.Success);
        Assert.Equal(DictationState.Success, controller.State);
        Assert.Equal([3, 2, 1, null], feedback.SilenceCountdowns.Take(4));
        Assert.Contains("handsFree", keyboard.Calls);
    }

    [Fact]
    public async Task Countdown_goes_to_the_panel_and_stop_ends_the_recording()
    {
        await StartRecordingAsync();
        mic.Emit(Pcm.Speech());

        monitors.Decide(SilenceAutoStopDecision.Countdown(2));
        Assert.Equal([2], feedback.SilenceCountdowns);

        monitors.Decide(SilenceAutoStopDecision.Stop);
        Assert.NotEqual(DictationState.Recording, controller.State);
        Assert.Contains("handsFree", keyboard.Calls);
        Assert.True(monitors.Monitor!.Finished);
        Assert.Null(feedback.SilenceCountdowns[^1]);
    }

    [Fact]
    public async Task A_held_hold_to_record_key_keeps_recording()
    {
        await StartRecordingAsync();
        keyboard.IsHoldingToRecord = true;

        monitors.Decide(SilenceAutoStopDecision.Stop);

        Assert.Equal(DictationState.Recording, controller.State);
        Assert.DoesNotContain("handsFree", keyboard.Calls);
    }

    [Fact]
    public async Task A_decision_after_the_stop_is_ignored()
    {
        await StartRecordingAsync();
        await controller.CancelAsync();
        var countdowns = feedback.SilenceCountdowns.Count;

        monitors.Decide(SilenceAutoStopDecision.Countdown(1));

        Assert.Equal(countdowns, feedback.SilenceCountdowns.Count);
    }

    private sealed class FakeMonitors : ISilenceMonitorFactory
    {
        private Action<SilenceAutoStopDecision>? onDecision;

        public DictationMode? Mode { get; private set; }

        public FakeMonitor? Monitor { get; private set; }

        public Func<Action<SilenceAutoStopDecision>, ISilenceMonitor>? Real { get; set; }

        public ISilenceMonitor? Create(DictationMode mode, Action<SilenceAutoStopDecision> onDecision)
        {
            Mode = mode;
            this.onDecision = onDecision;
            if (Real is not null)
            {
                return Real(onDecision);
            }

            Monitor = new FakeMonitor();
            return Monitor;
        }

        public void Decide(SilenceAutoStopDecision decision) => onDecision!(decision);
    }

    private sealed class FakeMonitor : ISilenceMonitor
    {
        public List<byte[]> Chunks { get; } = [];

        public bool Finished { get; private set; }

        public void Append(byte[] pcm16) => Chunks.Add(pcm16);

        public void Finish() => Finished = true;
    }
}
