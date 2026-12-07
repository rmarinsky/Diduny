using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.PasteMark;
using static Diduny.Win.Core.PasteMark.PasteMarkPlan;

namespace Diduny.Win.Core.Tests.PasteMark;

// Port of: PasteMarkTests and PasteMarkFallbackTests (DidunyTests/PasteMarkTests.swift).
// Dropped: meetingNoticeStaysWithItsMessage (EdgeCommandOutcome, the meeting outcome card, not PasteMark),
// ChromiumAccessibilityTests ×4 (PasteMark at the Chromium caret is deferred, spec 10 section 0.2),
// PanelLogoEntranceTests ×2 (EdgeCommandPanelLogoEntrance, the spec 04 panel entrance).
// The pasted end is a rect on Windows (no caret index): the poll tests compare rects.
public sealed class PasteMarkTests
{
    [Fact]
    public void Meetings_always_use_the_panel_header()
    {
        Assert.Equal(Surface.PanelHeader, SurfaceFor(isMeeting: true, pasted: false, caretKnown: true));
        Assert.Equal(Surface.PanelHeader, SurfaceFor(isMeeting: true, pasted: true, caretKnown: true));
    }

    [Fact]
    public void Dictation_plays_at_the_caret_only_when_it_is_known()
    {
        Assert.Equal(Surface.Caret, SurfaceFor(isMeeting: false, pasted: true, caretKnown: true));
        Assert.Equal(Surface.PanelHeader, SurfaceFor(isMeeting: false, pasted: true, caretKnown: false));
        Assert.Equal(Surface.None, SurfaceFor(isMeeting: false, pasted: false, caretKnown: true));
    }

    [Fact]
    public void Timeline_matches_the_readme()
    {
        var timeline = TimelineFor(reduceMotion: false);
        Assert.Equal(0.18, timeline.Appear);
        Assert.Equal(0.20, timeline.RingClose);
        Assert.Equal(0.22, timeline.Glide);
        Assert.Equal(0.22, timeline.PulseStart);
        Assert.Equal(0.40, timeline.Pulse);
        Assert.Equal(0.68, timeline.FadeStart);
        Assert.True(Math.Abs(timeline.Total - 0.83) < 0.0001);
    }

    [Fact]
    public void Reduce_motion_has_no_glide_or_pulse()
    {
        var timeline = TimelineFor(reduceMotion: true);
        Assert.Equal(0, timeline.Glide);
        Assert.Equal(0, timeline.Pulse);
        Assert.Equal(0.12, timeline.RingClose);
        Assert.Equal(0.15, timeline.Fade);
        Assert.True(timeline.Total <= TimelineFor(reduceMotion: false).Total);
    }

    [Fact]
    public void Header_logo_pulses_on_appear_only_as_the_only_signal()
    {
        Assert.True(HeaderPulsesOnAppear(isMeeting: true, transcriptReady: true));
        Assert.False(HeaderPulsesOnAppear(isMeeting: true, transcriptReady: false));
        Assert.True(HeaderPulsesOnAppear(isMeeting: false, transcriptReady: false));
    }

    [Fact]
    public void Dictation_ends_without_a_result_window()
    {
        Assert.Equal(DictationEnd.CloseNow, DictationEndFor(autoPaste: true, pasted: true, caretKnown: true));
        Assert.Equal(DictationEnd.HeaderLogo, DictationEndFor(autoPaste: true, pasted: true, caretKnown: false));
        Assert.Equal(DictationEnd.HeaderLogo, DictationEndFor(autoPaste: false, pasted: false, caretKnown: false));
    }

    [Fact]
    public void A_failed_paste_keeps_the_copied_outcome() =>
        Assert.Equal(DictationEnd.CopiedOutcome, DictationEndFor(autoPaste: true, pasted: false, caretKnown: true));

    [Fact]
    public void Typing_clears_but_ctrl_chords_do_not()
    {
        Assert.True(KeyDownClears(ctrlHeld: false));
        Assert.False(KeyDownClears(ctrlHeld: true));
    }

    [Fact]
    public void Phases_follow_the_flow()
    {
        var phase = Next(Phase.Idle, Event.Finalizing);
        Assert.Equal(Phase.Locating, phase);
        phase = Next(phase, Event.CaretFound);
        Assert.Equal(Phase.Waiting, phase);
        phase = Next(phase, Event.Pasted);
        Assert.Equal(Phase.Landing, phase);
        Assert.Equal(Phase.Idle, Next(phase, Event.Finished));
        Assert.Equal(Phase.Idle, Next(Phase.Locating, Event.CaretMissing));
        Assert.Equal(Phase.Idle, Next(Phase.Locating, Event.Pasted));
    }

    [Fact]
    public void Interruptions_clear_every_phase()
    {
        foreach (var phase in new[] { Phase.Locating, Phase.Waiting, Phase.Landing })
        {
            Assert.Equal(Phase.Idle, Next(phase, Event.Typed));
            Assert.Equal(Phase.Idle, Next(phase, Event.NewRecording));
            Assert.Equal(Phase.Idle, Next(phase, Event.NotPasted));
        }

        Assert.Equal(Phase.Locating, Next(Phase.Landing, Event.Finalizing));
    }

    [Fact]
    public void Implausible_caret_rects_fall_back_to_the_panel()
    {
        Assert.Null(PlausibleCaretRect(null));
        Assert.Null(PlausibleCaretRect(new CaretRect(0, 0, 0, 0)));
        Assert.Null(PlausibleCaretRect(new CaretRect(0, 0, 800, 600)));
        var glyph = new CaretRect(100, 200, 8, 17);
        Assert.Equal(glyph, PlausibleCaretRect(glyph));
    }

    [Fact]
    public void Pulse_plays_where_the_logo_ends()
    {
        var quick = LandingFor(0.02, reduceMotion: false);
        Assert.True(quick.Glides);
        Assert.True(Math.Abs(quick.PulseAt!.Value - 0.24) < 0.0001);
        Assert.True(Math.Abs(quick.FadeAt - 0.70) < 0.0001);
        var slow = LandingFor(0.25, reduceMotion: false);
        Assert.True(slow.Glides && Math.Abs((slow.PulseAt ?? 0) - 0.47) < 0.0001);
        var late = LandingFor(0.5, reduceMotion: false);
        Assert.True(!late.Glides && late.PulseAt == 0.22 && late.FadeAt == 0.68);
        var none = LandingFor(null, reduceMotion: false);
        Assert.True(!none.Glides && none.PulseAt == 0.22);
        var reduced = LandingFor(0.02, reduceMotion: true);
        Assert.True(!reduced.Glides && reduced.PulseAt is null);
    }

    [Fact]
    public void Header_landing_arc_while_saving_then_ring()
    {
        Assert.Equal(LogoBadgePhase.Waiting, Logo(HeaderLanding.Saving));
        Assert.Equal(LogoBadgePhase.Done, Logo(new HeaderLanding.Done("Transcribing in background")));
        Assert.Equal(0.68, HeaderLandingDismissDelay(reduceMotion: false));
        Assert.Equal(0.68, HeaderLandingDismissDelay(reduceMotion: true));
    }

    [Fact]
    public async Task Poll_finds_the_end_of_the_pasted_text()
    {
        var end = new CaretRect(300, 200, 1, 17);
        var geometry = new FakeCaretGeometry(new CaretRect(100, 200, 1, 17), null, end);
        var found = await PollPastedEndAsync(geometry, new CaretRect(100, 200, 1, 17), interval: TimeSpan.FromMilliseconds(1),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(end, found);
    }

    [Fact]
    public async Task Poll_gives_up_when_the_caret_never_moves()
    {
        var still = new CaretRect(100, 200, 1, 17);
        var found = await PollPastedEndAsync(new FakeCaretGeometry(still), still, TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(5),
            TestContext.Current.CancellationToken);
        Assert.Null(found);
    }

    // Windows additions: the rect comparison of the poll and the window placement.
    [Fact]
    public void The_caret_moved_past_when_right_of_it_or_on_a_later_line()
    {
        var before = new CaretRect(100, 200, 1, 17);
        Assert.True(MovedPast(before, new CaretRect(140, 200, 1, 17)));
        Assert.True(MovedPast(before, new CaretRect(20, 217, 1, 17)));
        Assert.False(MovedPast(before, before));
        Assert.False(MovedPast(before, new CaretRect(60, 200, 1, 17)));
    }

    [Fact]
    public void The_disc_sits_right_of_the_caret_centred_on_its_line_and_flips_at_the_edge()
    {
        var work = new CaretRect(0, 0, 1920, 1040);
        var frame = WindowFrame(new CaretRect(500, 300, 1, 20), work, scale: 1.5);
        Assert.Equal(76 * 1.5, frame.Width);
        Assert.Equal(Math.Round(501 + (6 * 1.5) - (17 * 1.5)), frame.X);
        Assert.Equal(Math.Round(310 - (21 * 1.5) - (17 * 1.5)), frame.Y);

        var right = WindowFrame(new CaretRect(1900, 300, 1, 20), work, scale: 1);
        Assert.Equal(1900 - 6 - 42 - 17, right.X);
    }
}

// Port of: PasteMarkFallbackTests.noCaretHandsTheLandingToTheHeader.
public sealed class PasteMarkControllerTests
{
    [Fact]
    public async Task No_caret_hands_the_landing_to_the_header()
    {
        var surface = new FakeSurface();
        var controller = new PasteMarkController(new FakeCaretGeometry((CaretRect?)null), surface);

        var missing = new TaskCompletionSource();
        controller.BeginWaiting(() => missing.TrySetResult());
        var known = new TaskCompletionSource<bool>();
        controller.Land(caretKnown => known.TrySetResult(caretKnown));

        await missing.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(await known.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(Phase.Idle, controller.Phase);
        Assert.DoesNotContain("show", surface.Calls);
        Assert.Equal(DictationEnd.HeaderLogo, DictationEndFor(autoPaste: true, pasted: true, caretKnown: false));
    }

    [Fact]
    public async Task A_known_caret_shows_the_disc_and_lands_there()
    {
        var surface = new FakeSurface();
        var done = new TaskCompletionSource();
        surface.Landed = () => done.TrySetResult();
        var controller = new PasteMarkController(new FakeCaretGeometry(new CaretRect(100, 200, 1, 17)), surface);

        controller.BeginWaiting(() => Assert.Fail("caret is known"));
        var known = new TaskCompletionSource<bool>();
        controller.Land(caretKnown => known.TrySetResult(caretKnown));

        Assert.True(await known.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        // The completion fires before the landing starts; wait for Done, not for the completion.
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(["show", "watch:True", "done"], surface.Calls.SkipWhile(c => c != "show").Take(3));
    }

    [Fact]
    public async Task Typing_clears_the_waiting_disc_a_ctrl_chord_does_not()
    {
        var surface = new FakeSurface();
        var controller = new PasteMarkController(new FakeCaretGeometry(new CaretRect(100, 200, 1, 17)), surface);
        var shown = new TaskCompletionSource();
        surface.Shown = () => shown.TrySetResult();
        controller.BeginWaiting(() => { });
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        controller.OnKeyDown(ctrlHeld: true);
        Assert.Equal(Phase.Waiting, controller.Phase);
        controller.OnKeyDown(ctrlHeld: false);
        Assert.Equal(Phase.Idle, controller.Phase);
        Assert.Equal("hide", surface.Calls[^1]);
    }

    private sealed class FakeSurface : IPasteMarkSurface
    {
        public List<string> Calls { get; } = [];

        public Action? Shown { get; set; }

        public bool ReduceMotion => true;

        public void Show(CaretRect caret)
        {
            Calls.Add("show");
            Shown?.Invoke();
        }

        public Action? Landed { get; set; }

        public void Done()
        {
            Calls.Add("done");
            Landed?.Invoke();
        }

        public void Glide(CaretRect caret, TimeSpan duration) => Calls.Add("glide");

        public void Pulse() => Calls.Add("pulse");

        public void FadeOut(TimeSpan duration) => Calls.Add("fade");

        public void Hide() => Calls.Add("hide");

        public void WatchTyping(bool on) => Calls.Add($"watch:{on}");
    }
}

/// <summary>The four DictationEnd cases through the dictation presenter (spec 10 section 14.2, Q29).</summary>
public sealed class PasteMarkPresenterTests
{
    private readonly List<string> calls = [];
    private DeliveryOutcome? outcome = DeliveryOutcome.Pasted;
    private bool autoPaste = true;

    private DictationPanelPresenter Presenter(bool caretKnown) =>
        new(new Panel(calls), () => outcome) { PasteMark = new FakeMark(caretKnown, calls), AutoPaste = () => autoPaste };

    private static void Stop(DictationPanelPresenter presenter, string text = "hi")
    {
        presenter.ShowState(DictationState.Recording, null, null);
        presenter.ShowState(DictationState.Processing, null, null);
        presenter.ShowState(DictationState.Success, null, text);
    }

    [Fact]
    public void Pasted_at_a_known_caret_closes_the_panel_with_no_card()
    {
        Stop(Presenter(caretKnown: true));
        Assert.Equal(["mark:clear", "recording", "processing", "mark:wait", "mark:land", "idle"], calls);
    }

    [Fact]
    public void Pasted_with_no_caret_lands_in_the_header()
    {
        Stop(Presenter(caretKnown: false));
        Assert.Equal(["mark:clear", "recording", "processing", "mark:wait", "header:False:False", "mark:land", "header:True:True"], calls);
    }

    [Fact]
    public void A_failed_paste_keeps_the_copied_card()
    {
        outcome = DeliveryOutcome.ForegroundChanged;
        Stop(Presenter(caretKnown: true));
        Assert.Equal(["mark:clear", "success:hi:False"], calls[^2..]);
    }

    [Fact]
    public void Auto_paste_off_shows_the_header_logo_and_no_caret_disc()
    {
        autoPaste = false;
        outcome = DeliveryOutcome.Copied;
        Stop(Presenter(caretKnown: true));
        Assert.DoesNotContain("mark:wait", calls);
        Assert.Equal("header:True:False", calls[^1]);
    }

    [Fact]
    public void An_error_clears_a_waiting_mark()
    {
        var presenter = Presenter(caretKnown: true);
        presenter.ShowState(DictationState.Recording, null, null);
        presenter.ShowState(DictationState.Processing, null, null);
        presenter.ShowState(DictationState.Error, new DictationMessage(DictationMessageKeys.NetworkError), null);
        Assert.Contains("mark:clearIfWaiting", calls);
    }

    private sealed class FakeMark(bool caretKnown, List<string> calls) : IPasteMark
    {
        public void BeginWaiting(Action onCaretMissing)
        {
            calls.Add("mark:wait");
            if (!caretKnown)
            {
                onCaretMissing();
            }
        }

        public void Land(Action<bool> completion)
        {
            calls.Add("mark:land");
            completion(caretKnown);
        }

        public void ClearIfWaiting() => calls.Add("mark:clearIfWaiting");

        public void Clear() => calls.Add("mark:clear");
    }

    private sealed class Panel(List<string> calls) : IDictationPanel
    {
        public void ShowProcessing() => calls.Add("processing");

        public void ShowRecording() => calls.Add("recording");

        public void ShowLiveText(string finalText, string provisionalText)
        {
        }

        public void SetLevel(float level)
        {
        }

        public void SetReconnecting(bool reconnecting)
        {
        }

        public void ShowSuccess(string text, bool pasted) => calls.Add($"success:{text}:{pasted}");

        public void ShowError(DictationMessage message) => calls.Add("error");

        public void ShowSignInNotice()
        {
        }

        public void ShowInfo(DictationMessage message)
        {
        }

        public void ShowToast(DictationMessage message)
        {
        }

        public void SetMicFallbackWarning(string? deviceName)
        {
        }

        public void SetTranslationTarget(string? languageCode)
        {
        }

        public void SetIdle() => calls.Add("idle");

        public void PlayCompletionSound()
        {
        }

        public void ShowHeaderLanding(bool done, bool pasted) => calls.Add($"header:{done}:{pasted}");
    }
}

/// <summary>Answers in order, then repeats the last answer.</summary>
internal sealed class FakeCaretGeometry(params CaretRect?[] answers) : ICaretGeometry
{
    private readonly Lock gate = new();
    private readonly Queue<CaretRect?> queue = new(answers);

    public CaretRect? Caret()
    {
        lock (gate)
        {
            return queue.Count > 1 ? queue.Dequeue() : queue.Peek();
        }
    }
}
