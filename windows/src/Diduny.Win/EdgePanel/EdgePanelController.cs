using System.Numerics;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Panel;
using Diduny.Win.Core.Time;
using Diduny.Win.Native.Clipboard;
using Diduny.Win.Native.Overlay;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Diduny.Win.EdgePanel;

/// <summary>Where a header link of the home panel goes in the main window.</summary>
public enum EdgePanelPage
{
    /// <summary>"Recordings" link.</summary>
    Recordings,

    /// <summary>"Settings" link: Settings > Modes (spec 04 section 5.2).</summary>
    Settings,
}

/// <summary>
/// The P1 edge panel: command home, live dictation panel and outcome card next to the edge tab (spec 04; dictation
/// states from spec 01 section 1.3). The host owns the tab and the recording state machine and drives this class.
/// All members must be called on the UI thread. The panel never takes focus from the app the user types in.
/// <para>Wiring (AppHost): create it after the edge tab, <c>new EdgePanelController(edgeTab, strings)</c>; subscribe to
/// the events; call the Show/Set methods from the dictation state changes; <c>Dispose</c> before the tab.</para>
/// </summary>
public sealed class EdgePanelController : IDisposable
{
    /// <summary>Spec 01 section 1.3: after success the text shows, then idle after 1.5 s.
    /// OPEN-QUESTION: spec 04 section 5.5 says the outcome card closes 800 ms after a paste.</summary>
    public static readonly TimeSpan SuccessHold = TimeSpan.FromSeconds(1.5);

    /// <summary>Spec 01 section 1.3: after an error the message shows, then idle after 2.0 s.
    /// OPEN-QUESTION: spec 04 section 5.6 says 3 s.</summary>
    public static readonly TimeSpan ErrorHold = TimeSpan.FromSeconds(2.0);

    /// <summary>Default info duration (<c>showInfo</c>, spec 04 section 5.6).</summary>
    public static readonly TimeSpan InfoHold = TimeSpan.FromSeconds(1.5);

    private const double LiveHeight = 312;
    private const double HoverOutCollapseMs = 450;
    private const double LiveTextInterval = 0.1;

    // Segoe Fluent Icons: Microphone (SF "mic"), Important (SF "exclamationmark").
    private static readonly string MicGlyph = char.ConvertFromUtf32(0xE720);
    private static readonly string ErrorGlyph = char.ConvertFromUtf32(0xE171);

    // Segoe Fluent Icons: Globe (SF "globe"), the voice translation glyph.
    private static readonly string GlobeGlyph = char.ConvertFromUtf32(0xE774);

    private readonly EdgeTabWindow tab;
    private readonly Localizer strings;
    private readonly DispatcherQueue dispatcher;
    private readonly EdgePanelView view;
    private readonly EdgePanelWindow window;
    private readonly PanelMotion motion;
    private readonly LiveTextCoalescer liveText;
    private readonly DispatcherQueueTimer pointerTimer;
    private readonly DispatcherQueueTimer clockTimer;
    private readonly DispatcherQueueTimer progressTimer;
    private readonly DispatcherQueueTimer holdTimer;
    private readonly DispatcherQueueTimer infoTimer;
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle[] bars;

    private Content content = Content.None;
    private LivePhase phase = LivePhase.None;
    private bool minimized;
    private bool signedIn = true;
    private bool pointerWasInside;
    private long pointerOutsideSince;
    private int generation;
    private long recordingStartedAt;
    private long recordingStoppedAt;
    private long progressStartedAt;
    private string finalText = string.Empty;
    private string provisionalText = string.Empty;
    private bool reconnecting;
    private int? countdown;
    private string? infoMessage;
    private string? errorMessage;
    private string outcomeText = string.Empty;
    private bool liveCopied;
    private bool outcomeCopied;
    private bool disposed;
    private string? liveTranslationTarget;
    private string translateInto = PanelTranslateTarget.Fallback;
    private IReadOnlyList<string> yourLanguages = [];
    private bool menuOpen;

    public EdgePanelController(EdgeTabWindow tab, Localizer strings, bool reduceMotion = false)
    {
        this.tab = tab;
        this.strings = strings;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        view = new EdgePanelView();
        window = new EdgePanelWindow(view);
        motion = new PanelMotion(view, reduceMotion || Environment.GetCommandLineArgs().Contains("--ui-testing-reduce-motion"));
        liveText = new LiveTextCoalescer(new DispatcherDelayScheduler(dispatcher), SystemClock.Instance, LiveTextInterval, ApplyLiveText);
        bars = [view.Bar0, view.Bar1, view.Bar2, view.Bar3, view.Bar4];

        pointerTimer = Timer(50, OnPointerTick);
        clockTimer = Timer(250, UpdateTimerText);
        progressTimer = Timer(100, UpdateProgress);
        holdTimer = Timer(1000, OnHoldElapsed, repeating: false);
        infoTimer = Timer(1000, OnInfoElapsed, repeating: false);

        FillStaticText();
        WireButtons();
        tab.HoverEntered += OnTabHover;
        tab.Clicked += OnTabClick;
    }

    /// <summary>Transcribe tile, or "New recording" on the outcome card: start a dictation.</summary>
    public event Action? TranscribeRequested;

    /// <summary>Stop on the live panel, or the Transcribe tile while dictation records: stop and process.</summary>
    public event Action? StopRequested;

    /// <summary>Translate tile: start a voice translation into the "Translate into" language (the code).</summary>
    public event Action<string>? TranslateRequested;

    /// <summary>"Sign in" on the sign-in notice: open Account.</summary>
    public event Action? SignInRequested;

    /// <summary>A header link of the home panel: open the main window on that page.</summary>
    public event Action<EdgePanelPage>? OpenMainWindowRequested;

    private enum Content
    {
        None,
        Home,
        Live,
        Outcome,
    }

    private enum LivePhase
    {
        None,
        Starting,
        Recording,
        Processing,
        Error,
    }

    /// <summary>The panel window handle (tests and the demo check the foreground window against it).</summary>
    public nint PanelHandle => window.Handle;

    /// <summary>Signed out shows the sign-in notice on home (spec 04 section 5.2 item 3).</summary>
    public bool IsSignedIn
    {
        get => signedIn;
        set
        {
            signedIn = value;
            view.SignInNotice.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            if (content == Content.Home)
            {
                Place(HomeHeight());
            }
        }
    }

    /// <summary>The "Translate into" field and the Translate tile caption. <paramref name="target"/>: the default
    /// translation target from Settings (English when it is not one of the 60); <paramref name="yours"/>: Your languages,
    /// the first group of the menu. A pick lives in memory only (it never writes Settings).</summary>
    public void SetTranslateInto(string target, IReadOnlyList<string> yours)
    {
        translateInto = PanelTranslateTarget.Valid(target);
        yourLanguages = yours;
        RenderTranslateInto();
    }

    /// <summary>The mode of the live panel and the outcome card: null = dictation, else a voice translation into that
    /// language (spec 04 section 5.4.1, live.translation screenshot).</summary>
    public void SetTranslationTarget(string? languageCode)
    {
        if (liveTranslationTarget == languageCode)
        {
            return;
        }

        liveTranslationTarget = languageCode;
        RenderLiveMode();
    }

    /// <summary>Opens home with the sign-in notice (for example after a dictation start while signed out). It stays
    /// open until the pointer has been in it and left, or Close.</summary>
    public void ShowSignInNotice()
    {
        IsSignedIn = false;
        if (content is Content.Live or Content.Outcome || minimized)
        {
            SetIdleCore(showTab: false);
        }

        OpenHome(pinned: true);
    }

    /// <summary>The recording runs: the live panel shows at once with the logo entrance (spec 04 section 6).</summary>
    public void ShowRecording()
    {
        var entering = content != Content.Live;
        if (phase is LivePhase.None or LivePhase.Error)
        {
            ResetLiveState();
        }

        if (phase != LivePhase.Recording)
        {
            recordingStartedAt = Environment.TickCount64;
        }

        phase = LivePhase.Recording;
        recordingStoppedAt = 0;
        clockTimer.Start();
        Log.Ui.Info($"edge panel live phase=recording");
        if (minimized)
        {
            RenderLive();
            return;
        }

        ShowLive(entering);
    }

    /// <summary>Processing: before the recorder runs (start), or after Stop (progress row, spec 04 section 5.4).</summary>
    public void ShowProcessing()
    {
        var afterRecording = phase == LivePhase.Recording;
        if (phase is LivePhase.None or LivePhase.Error)
        {
            ResetLiveState();
        }

        phase = afterRecording ? LivePhase.Processing : LivePhase.Starting;
        if (afterRecording)
        {
            recordingStoppedAt = Environment.TickCount64;
            countdown = null;
            progressStartedAt = Environment.TickCount64;
            progressTimer.Start();
        }

        Log.Ui.Info($"edge panel live phase={phase}");
        if (minimized)
        {
            RenderLive();
            return;
        }

        ShowLive(content != Content.Live);
    }

    /// <summary>Final text plus the provisional tail. Coalesced to one update per 100 ms.</summary>
    public void UpdateLiveText(string finalText, string provisional) => liveText.Push(finalText ?? string.Empty, provisional ?? string.Empty);

    /// <summary>Input level 0...1 (-60...0 dB) for the five bars (M15).</summary>
    public void SetLevel(float level)
    {
        if (phase != LivePhase.Recording || content != Content.Live)
        {
            return;
        }

        for (var i = 0; i < bars.Length; i++)
        {
            motion.ScaleBar(bars[i], (float)(LiveAudioMeter.BarHeight(i, level) / 18), 18);
            bars[i].Opacity = LiveAudioMeter.BarOpacity(i, level);
        }
    }

    /// <summary>The realtime socket reconnects: status "Reconnecting".</summary>
    public void SetReconnecting(bool value)
    {
        reconnecting = value;
        RenderStatus();
    }

    /// <summary>Stop after silence: the last seconds replace the timer with "Stopping in 3s" in <c>warn</c>; null hides it.</summary>
    public void SetSilenceCountdown(int? secondsLeft)
    {
        countdown = secondsLeft;
        UpdateTimerText();
    }

    /// <summary>The preferred mic was missing at start: the warning line names the fallback device. Null hides it.
    /// The device name shows in the panel only; it is never logged.</summary>
    public void SetMicFallbackWarning(string? deviceName)
    {
        view.MicNotice.Text = deviceName is null ? string.Empty : strings.Format("Live_MicFallback", deviceName);
        view.MicNotice.Visibility = deviceName is null ? Visibility.Collapsed : Visibility.Visible;
        if (content == Content.Live)
        {
            Place(LiveHeightNow());
        }
    }

    /// <summary>Esc ×3 progress: "Press Esc 2 more times to cancel" for 1.5 s.</summary>
    public void ShowEscapeProgress(int pressesLeft)
    {
        var key = strings["Live_EscKey"];
        ShowInfo(pressesLeft == 1 ? strings.Format("Live_EscProgressOne", key) : strings.Format("Live_EscProgressMany", key, pressesLeft), InfoHold);
    }

    /// <summary>Success: the outcome card with the text. Pasted closes after <see cref="SuccessHold"/>; "Copied" (not
    /// pasted) stays until Close, New recording or the next recording (spec 04 section 5.5).</summary>
    public void ShowSuccess(string text, bool pasted = true)
    {
        var seconds = recordingStartedAt == 0 ? 0 : (int)Math.Round(((recordingStoppedAt == 0 ? Environment.TickCount64 : recordingStoppedAt) - recordingStartedAt) / 1000.0);
        StopLiveTimers();
        phase = LivePhase.None;
        Log.Ui.Info($"edge panel outcome pasted={pasted} seconds={seconds}");
        if (minimized)
        {
            // Minimized and done: close to the idle tab, no stuck red dot (spec 04 section 6).
            SetIdleCore(showTab: true);
            return;
        }

        outcomeText = text ?? string.Empty;
        outcomeCopied = false;
        var translated = liveTranslationTarget is not null;
        view.OutcomeTitle.Text = strings[!pasted ? "Outcome_Copied" : translated ? "Outcome_TranslatedPasted" : "Outcome_DictatedPasted"];
        view.OutcomeSubtitle.Text = translated
            ? strings.Format("Outcome_TranslatedSubtitle", LanguageName(liveTranslationTarget!), seconds)
            : strings.Format("Outcome_Subtitle", seconds);
        view.OutcomeSubtitle.Visibility = Visibility.Visible;
        view.ResultText.Text = outcomeText;
        view.ResultBox.Visibility = Visibility.Visible;
        view.OutcomeButtons.Visibility = Visibility.Visible;
        RenderOutcomeCopy();
        ShowOutcome(LogoKind.Done);
        if (pasted)
        {
            Hold(SuccessHold);
        }
    }

    /// <summary>Error: on the live panel the status turns <c>no</c> and the circle shows "!"; otherwise an error card.
    /// Back to idle after <see cref="ErrorHold"/>.</summary>
    public void ShowError(string message)
    {
        StopLiveTimers();
        infoMessage = null;
        infoTimer.Stop();
        Log.Ui.Info($"edge panel error");
        if (content == Content.Live && !minimized)
        {
            phase = LivePhase.Error;
            errorMessage = message;
            RenderLive();
        }
        else
        {
            if (minimized)
            {
                minimized = false;
                tab.Live = false;
            }

            phase = LivePhase.None;
            ShowCard(message, LogoKind.Error);
        }

        Hold(ErrorHold);
    }

    /// <summary>Info: plain status for <paramref name="duration"/>, then the earlier status if a recording runs. While
    /// minimized it does not restore the panel. When nothing records, a short card shows and closes.</summary>
    public void ShowInfo(string message, TimeSpan duration)
    {
        if (minimized)
        {
            Log.Ui.Debug($"edge panel info while minimized");
            return;
        }

        if (content == Content.Live && phase is LivePhase.Starting or LivePhase.Recording or LivePhase.Processing)
        {
            infoMessage = message;
            RenderStatus();
            infoTimer.Interval = duration;
            infoTimer.Start();
            return;
        }

        ShowCard(message, LogoKind.Info);
        Hold(duration);
    }

    /// <summary>Back to the idle tab: the panel folds away (content fade, then the tab shows).</summary>
    public void SetIdle()
    {
        Log.Ui.Info($"edge panel idle");
        SetIdleCore(showTab: true);
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        tab.HoverEntered -= OnTabHover;
        tab.Clicked -= OnTabClick;
        foreach (var t in new[] { pointerTimer, clockTimer, progressTimer, holdTimer, infoTimer })
        {
            t.Stop();
        }

        liveText.Reset();
        window.Dispose();
    }

    // ---- Tab ----

    private void OnTabHover()
    {
        // Hover over the idle tab opens home; the red-dot tab ignores hover (spec 04 section 4).
        if (!minimized && content == Content.None)
        {
            OpenHome(pinned: false);
        }
    }

    private void OnTabClick()
    {
        if (minimized)
        {
            minimized = false;
            tab.Live = false;
            Log.Ui.Info($"edge panel live restored");
            ShowLive(entering: true, entrance: false);
            return;
        }

        if (content == Content.None)
        {
            OpenHome(pinned: false);
        }
    }

    // ---- Content ----

    private void OpenHome(bool pinned)
    {
        if (content == Content.Home)
        {
            return;
        }

        generation++;
        content = Content.Home;
        pointerWasInside = !pinned;
        pointerOutsideSince = 0;
        Switch(view.Home);
        tab.Conceal();
        Place(HomeHeight());
        PanelMotion.Reset(view.Surface);
        motion.FadeTo(view.Surface, 1, 150);
        motion.SlideIn(view.Home, tab.CurrentDock.Edge);
        pointerTimer.Start();
        Log.Ui.Info($"edge panel home signedIn={signedIn}");
    }

    private void ShowLive(bool entering, bool entrance = true)
    {
        generation++;
        holdTimer.Stop();
        pointerTimer.Stop();
        content = Content.Live;
        minimized = false;
        tab.Live = false;
        Switch(view.Live);
        RenderLive();
        tab.Conceal();
        Place(LiveHeightNow());
        if (!entering)
        {
            return;
        }

        PanelMotion.Reset(view.Surface);
        if (entrance)
        {
            motion.LogoEntrance(view.Surface, view.EntranceLogo, new Vector2(364, (float)LiveHeightNow()), 8);
        }
        else
        {
            motion.FadeTo(view.Surface, 1, 150);
        }

        motion.Reveal(view.LiveHeader, view.LiveContent, phase == LivePhase.Processing ? view.ProgressRow : view.LiveControls);
    }

    private void ShowOutcome(LogoKind logo)
    {
        var fromLive = content == Content.Live;
        generation++;
        pointerTimer.Stop();
        content = Content.Outcome;
        PanelMotion.EndEntrance(view.Surface, view.EntranceLogo);
        Switch(view.Outcome);
        SetLogo(logo);
        tab.Conceal();
        Place(OutcomeHeight());
        PanelMotion.Reset(view.Surface);
        if (!fromLive)
        {
            // Live -> outcome swaps at once (spec 04 section 8); from elsewhere M1.
            motion.SlideIn(view.Outcome, tab.CurrentDock.Edge);
        }

        motion.LogoAppear(view.LogoBadge, pulse: logo == LogoKind.Done);
    }

    private void ShowCard(string message, LogoKind logo)
    {
        view.OutcomeTitle.Text = message;
        view.OutcomeSubtitle.Visibility = Visibility.Collapsed;
        view.ResultBox.Visibility = Visibility.Collapsed;
        view.OutcomeButtons.Visibility = Visibility.Collapsed;
        ShowOutcome(logo);
    }

    private void SetIdleCore(bool showTab)
    {
        StopLiveTimers();
        holdTimer.Stop();
        infoTimer.Stop();
        pointerTimer.Stop();
        liveText.Reset();
        phase = LivePhase.None;
        infoMessage = null;
        errorMessage = null;
        var wasMinimized = minimized;
        minimized = false;
        tab.Live = false;
        if (content == Content.None)
        {
            if (showTab && wasMinimized)
            {
                tab.Show();
            }

            return;
        }

        content = Content.None;
        var token = ++generation;
        PanelMotion.EndEntrance(view.Surface, view.EntranceLogo);
        if (!showTab)
        {
            window.Hide();
            return;
        }

        // Shrinking (spec 04 section 8.3): the content fades out, then the window goes and the tab shows.
        motion.FadeTo(view.Surface, 0, 150, () =>
        {
            if (token != generation)
            {
                return;
            }

            window.Hide();
            tab.Show();
        });
    }

    private void Minimize()
    {
        if (content != Content.Live)
        {
            return;
        }

        Log.Ui.Info($"edge panel live minimized");
        minimized = true;
        content = Content.None;
        generation++;
        PanelMotion.EndEntrance(view.Surface, view.EntranceLogo);
        window.Hide();
        tab.Live = true;
        tab.Show();
    }

    private void Switch(UIElement visible)
    {
        foreach (var part in new UIElement[] { view.Home, view.Live, view.Outcome })
        {
            part.Visibility = part == visible ? Visibility.Visible : Visibility.Collapsed;
            PanelMotion.Reset(part);
        }
    }

    private void Place(double heightEpx) => window.ShowAt(tab.PanelFrame(364, heightEpx));

    private double HomeHeight() => Measure(signedIn ? 326 : 250);

    private double OutcomeHeight() => Measure(169);

    private double LiveHeightNow() => Math.Max(LiveHeight, Measure(LiveHeight));

    /// <summary>Content height at the panel width plus the 1 epx border on each side; the fallback until the content
    /// can measure (spec 04 section 2).</summary>
    private double Measure(double fallback)
    {
        view.InvalidateMeasure();
        view.Measure(new Windows.Foundation.Size(364, double.PositiveInfinity));
        var h = view.DesiredSize.Height;
        return h > 0 ? Math.Ceiling(h) : fallback;
    }

    // ---- Live rendering ----

    private void ResetLiveState()
    {
        liveText.Reset();
        finalText = string.Empty;
        provisionalText = string.Empty;
        reconnecting = false;
        countdown = null;
        infoMessage = null;
        errorMessage = null;
        liveCopied = false;
        recordingStartedAt = 0;
        recordingStoppedAt = 0;
        view.MicNotice.Visibility = Visibility.Collapsed;
        ApplyLiveText(string.Empty, string.Empty);
    }

    private void ApplyLiveText(string final, string provisional)
    {
        if (final != finalText || provisional != provisionalText)
        {
            liveCopied = false;
        }

        finalText = final;
        provisionalText = provisional;
        var empty = final.Length == 0 && provisional.Length == 0;
        // The Mac draws the provisional tail in the same style as the final text (LiveDictationOverlayStore.composedText).
        // OPEN-QUESTION: spec 07 says "show them as provisional"; no style is specified, so the tail matches the Mac.
        view.FinalRun.Text = empty ? strings["Live_Listening"] : final;
        view.ProvisionalRun.Text = empty ? string.Empty : provisional;
        view.Transcript.Foreground = (Brush)ThemeResources.Get(view, empty ? "SecondaryTextBrush" : "TextBrush");
        view.TranscriptScroll.UpdateLayout();
        view.TranscriptScroll.ChangeView(null, view.TranscriptScroll.ScrollableHeight, null, disableAnimation: true);
        RenderCopy();
    }

    private void RenderLive()
    {
        var recording = phase == LivePhase.Recording;
        view.Meter.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        view.PhaseGlyph.Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
        view.PhaseGlyph.Glyph = phase == LivePhase.Error ? ErrorGlyph : liveTranslationTarget is null ? MicGlyph : GlobeGlyph;
        if (!recording)
        {
            foreach (var bar in bars)
            {
                motion.ScaleBar(bar, 4f / 18, 18);
            }
        }

        var progress = phase == LivePhase.Processing;
        view.LiveControls.Visibility = progress ? Visibility.Collapsed : Visibility.Visible;
        view.ProgressRow.Visibility = progress ? Visibility.Visible : Visibility.Collapsed;
        view.StopButton.IsEnabled = phase is LivePhase.Starting or LivePhase.Recording;
        if (progress)
        {
            UpdateProgress();
        }

        RenderStatus();
        UpdateTimerText();
        RenderCopy();
    }

    private void RenderStatus()
    {
        string text;
        var live = false;
        var brushKey = "SecondaryTextBrush";
        if (phase == LivePhase.Error)
        {
            text = errorMessage ?? string.Empty;
            brushKey = "NoBrush";
        }
        else if (infoMessage is not null)
        {
            text = infoMessage;
        }
        else
        {
            switch (phase)
            {
                case LivePhase.Recording when reconnecting:
                    text = strings["Live_StatusReconnecting"];
                    break;
                case LivePhase.Recording:
                    // OPEN-QUESTION: spec 01 section 1.3 names the state "Recording..."; the Mac live panel shows
                    // "Recording live" with the dot (spec 04 section 5.4, live.dictation screenshot). The panel follows the Mac.
                    text = strings["Live_StatusRecordingLive"];
                    live = true;
                    brushKey = "TextBrush";
                    break;
                default:
                    text = strings["Live_StatusProcessing"];
                    break;
            }
        }

        view.StatusText.Text = text;
        view.StatusText.Foreground = (Brush)ThemeResources.Get(view, brushKey);
        view.StatusDot.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTimerText()
    {
        if (countdown is int left && phase == LivePhase.Recording)
        {
            view.TimerText.Text = strings.Format("Live_StoppingIn", left);
            view.TimerText.Foreground = (Brush)ThemeResources.Get(view, "WarnBrush");
            return;
        }

        var end = recordingStoppedAt != 0 ? recordingStoppedAt : Environment.TickCount64;
        var seconds = recordingStartedAt == 0 ? 0 : (end - recordingStartedAt) / 1000.0;
        view.TimerText.Text = PanelTimerText.Elapsed(seconds);
        view.TimerText.Foreground = (Brush)ThemeResources.Get(view, "SecondaryTextBrush");
    }

    private void UpdateProgress()
    {
        var elapsed = (Environment.TickCount64 - progressStartedAt) / 1000.0;
        var fraction = Math.Min(StopProgressTiming.DictationFraction(elapsed, textArrived: false), StopProgressTiming.WaitingCap);
        motion.ProgressTo(view.ProgressFill, (float)fraction);
    }

    private void RenderCopy()
    {
        view.LiveCopyLabel.Text = strings[liveCopied ? "Live_Copied" : "Live_Copy"];
        view.LiveCopy.IsEnabled = finalText.Length + provisionalText.Length > 0;
    }

    private void RenderOutcomeCopy() => view.OutcomeCopyLabel.Text = strings[outcomeCopied ? "Live_Copied" : "Live_Copy"];

    private void StopLiveTimers()
    {
        clockTimer.Stop();
        progressTimer.Stop();
    }

    // ---- Logo badge ----

    private enum LogoKind
    {
        Done,
        Error,
        Info,
    }

    private void SetLogo(LogoKind kind)
    {
        view.LogoCheck.Visibility = kind == LogoKind.Done ? Visibility.Visible : Visibility.Collapsed;
        view.LogoRing.Visibility = kind == LogoKind.Info ? Visibility.Collapsed : Visibility.Visible;
        view.LogoRing.Stroke = (Brush)ThemeResources.Get(view, kind == LogoKind.Error ? "LiveRedBrush" : "LogoRingBrush");
    }

    // ---- Timers ----

    private DispatcherQueueTimer Timer(int ms, Action tick, bool repeating = true)
    {
        var timer = dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(ms);
        timer.IsRepeating = repeating;
        timer.Tick += (_, _) => tick();
        return timer;
    }

    /// <summary>Demo harness only: outcome, error and info cards stay until closed, so they can be screenshotted.</summary>
    internal bool PinOutcomes { get; set; }

    /// <summary>Demo harness only: light or dark regardless of the Windows app theme (parity screenshots).</summary>
    internal void SetTheme(ElementTheme theme)
    {
        view.RequestedTheme = theme;
        window.UpdateBackdrop();
    }

    private void Hold(TimeSpan duration)
    {
        holdTimer.Stop();
        if (PinOutcomes)
        {
            return;
        }

        holdTimer.Interval = duration;
        holdTimer.Start();
    }

    private void OnHoldElapsed()
    {
        holdTimer.Stop();
        SetIdleCore(showTab: true);
    }

    private void OnInfoElapsed()
    {
        infoTimer.Stop();
        infoMessage = null;
        RenderStatus();
    }

    /// <summary>Hover-out collapse of home (spec 04 section 6): the pointer is outside for 450 ms. Polled with
    /// GetCursorPos, which also covers the case where no leave event comes.</summary>
    private void OnPointerTick()
    {
        if (content != Content.Home)
        {
            pointerTimer.Stop();
            return;
        }

        if (menuOpen || window.ContainsCursor())
        {
            pointerWasInside = true;
            pointerOutsideSince = 0;
            return;
        }

        if (!pointerWasInside)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (pointerOutsideSince == 0)
        {
            pointerOutsideSince = now;
        }
        else if (now - pointerOutsideSince >= HoverOutCollapseMs)
        {
            Log.Ui.Debug($"edge panel home collapsed on hover out");
            SetIdleCore(showTab: true);
        }
    }

    // ---- Static text and buttons ----

    private void FillStaticText()
    {
        view.HomeTitle.Text = strings["AppName"];
        view.RecordingsLink.Content = strings["Panel_Recordings"];
        view.SettingsLink.Content = strings["Panel_Settings"];
        Name(view.HomeClose, "Panel_Close");
        ToolTipService.SetToolTip(view.HomeClose, strings["Panel_HideQuickActions"]);
        view.HomeEngineLabel.Text = strings["Panel_Engine"];
        view.HomeEngineValue.Text = strings["Panel_EngineDidunyCloud"];
        view.SignInText.Text = strings["Panel_SignInNotice"];
        view.SignInButton.Content = strings["Panel_SignIn"];
        view.TranscribeTitle.Text = strings["Panel_TileTranscribe"];
        view.TranscribeCaption.Text = strings["Panel_TileTranscribeCaption"];
        AutomationProperties.SetName(view.TranscribeTile, $"{strings["Panel_TileTranscribe"]}, {strings["Panel_TileTranscribeCaption"]}");
        view.TranslateTitle.Text = strings["Panel_TileTranslate"];
        view.TranslateIntoLabel.Text = strings["Panel_TranslateInto"];
        RenderTranslateInto();
        AutomationProperties.SetName(view.Home, strings["Panel_HomeName"]);

        view.LiveTitle.Text = strings["Live_TitleDictation"];
        Name(view.MinimizeButton, "Live_Minimize");
        ToolTipService.SetToolTip(view.MinimizeButton, strings["Live_MinimizeTooltip"]);
        view.OutputLabel.Text = strings["Live_Output"];
        view.OutputValue.Text = strings["Live_Original"];
        view.LiveEngineLabel.Text = strings["Panel_Engine"];
        view.LiveEngineValue.Text = strings["Panel_EngineDidunyCloud"];
        view.LiveCaption.Text = strings["Live_Caption"];
        Name(view.Waveform, "Live_AudioLevel");
        Name(view.LiveCopy, "Live_Copy");
        ToolTipService.SetToolTip(view.LiveCopy, strings["Live_CopyTooltip"]);
        view.StopLabel.Text = strings["Live_Stop"];
        var cancel = strings["Live_CancelKeys"];
        var keycap = strings["Live_StopKeycap"];
        view.CancelHint.Text = strings.Format("Live_CancelHint", cancel);
        view.StopKeycap.Text = keycap;
        Name(view.StopButton, "Live_Stop");
        AutomationProperties.SetHelpText(view.StopButton, strings.Format("Live_StopHelp", keycap, cancel));
        view.ProgressLine.Text = strings["Live_Finishing"];
        // The cancel hint must not be cut (spec 04 check 24). The Windows keycap ("R-Alt ×2") is wider than the Mac
        // "⌥⌘D"; when both do not fit, the keycap goes and the Stop help text still names the gesture.
        // OPEN-QUESTION (spec 04 Q5): keycap text on Windows.
        view.CancelHint.IsTextTrimmedChanged += (_, _) =>
        {
            if (view.CancelHint.IsTextTrimmed)
            {
                view.StopKeycapBox.Visibility = Visibility.Collapsed;
            }
        };

        Name(view.OutcomeClose, "Panel_Close");
        Name(view.OutcomeCopy, "Live_Copy");
        view.NewRecordingLabel.Text = strings["Outcome_NewRecording"];
        Name(view.NewRecording, "Outcome_NewRecording");

        var logo = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "logo-64.png")));
        view.LogoImage.Source = logo;
        view.EntranceLogoImage.Source = logo;
        view.SignInNotice.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Name(DependencyObject element, string key) => AutomationProperties.SetName(element, strings[key]);

    /// <summary>The language name in the app language (Mac <c>Locale.localizedString(forLanguageCode:)</c>).</summary>
    private string LanguageName(string code) => strings["Lang_" + code];

    private void RenderTranslateInto()
    {
        var name = LanguageName(translateInto);
        view.TranslateIntoValue.Text = name;
        AutomationProperties.SetName(view.TranslateIntoField, $"{strings["Panel_TranslateInto"]}, {name}");
        view.TranslateCaption.Text = strings.Format("Panel_TileTranslateCaption", name);
        AutomationProperties.SetName(view.TranslateTile, $"{strings["Panel_TileTranslate"]}, {view.TranslateCaption.Text}");
    }

    // Port of: CommandHome.translateIntoMenu / PickerMenuModel.languages (Diduny/Features/EdgeCommandPanel/EdgeCommandHome.swift,
    // Diduny/Features/DesignSystem/PickerMenu.swift): "Your languages", then all 60 A-Z.
    // OPEN-QUESTION: the Mac menu has a search field (more than 8 rows); a MenuFlyout has none, so Windows lists the rows.
    private MenuFlyout TranslateIntoMenu()
    {
        var all = SupportedLanguage.CloudLanguageCodes
            .Select(code => (Code: code, Name: LanguageName(code)))
            .OrderBy(l => l.Name, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo(strings.Language), ignoreCase: true))
            .ToList();
        var menu = new MenuFlyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight,
            ShouldConstrainToRootBounds = false,
        };
        // The menu is a popup outside the panel bounds: home must not collapse on hover-out while it is open.
        menu.Opened += (_, _) => menuOpen = true;
        menu.Closed += (_, _) =>
        {
            menuOpen = false;
            pointerOutsideSince = 0;
        };
        foreach (var group in PanelTranslateTarget.MenuGroups([.. all.Select(l => l.Code)], yourLanguages))
        {
            if (group.Header is { } header)
            {
                if (menu.Items.Count > 0)
                {
                    menu.Items.Add(new MenuFlyoutSeparator());
                }

                menu.Items.Add(new MenuFlyoutItem { Text = strings[header == PanelTranslateTarget.YourLanguagesGroup ? "Panel_YourLanguages" : "Panel_AllLanguages"], IsEnabled = false });
            }

            foreach (var code in group.Codes)
            {
                var item = new ToggleMenuFlyoutItem { Text = LanguageName(code), IsChecked = code == translateInto };
                item.Click += (_, _) =>
                {
                    translateInto = PanelTranslateTarget.Valid(code);
                    Log.Ui.Info($"edge panel translate into={Log.Public(translateInto)}");
                    RenderTranslateInto();
                };
                menu.Items.Add(item);
            }
        }

        return menu;
    }

    /// <summary>Title, glyphs, Output value, caption and Stop keycap of the live panel for the current mode.</summary>
    private void RenderLiveMode()
    {
        var translation = liveTranslationTarget is not null;
        view.LiveTitle.Text = strings[translation ? "Live_TitleTranslation" : "Live_TitleDictation"];
        view.LiveIconGlyph.Glyph = translation ? GlobeGlyph : MicGlyph;
        view.OutputValue.Text = translation ? LanguageName(liveTranslationTarget!) : strings["Live_Original"];
        view.LiveCaption.Text = strings[translation ? "Live_CaptionTranslation" : "Live_Caption"];
        AutomationProperties.SetAutomationId(view.Live, translation ? "livePanel.dictationTranslation" : "livePanel.dictation");
        var keycap = strings[translation ? "Live_StopKeycapTranslation" : "Live_StopKeycap"];
        view.StopKeycap.Text = keycap;
        AutomationProperties.SetHelpText(view.StopButton, strings.Format("Live_StopHelp", keycap, strings["Live_CancelKeys"]));
        if (content == Content.Live)
        {
            RenderLive();
        }
    }

    private void WireButtons()
    {
        foreach (var button in new Button[] { view.TranscribeTile, view.TranslateTile, view.TranslateIntoField, view.LiveCopy, view.StopButton, view.OutcomeCopy, view.NewRecording, view.SignInButton })
        {
            motion.AttachPress(button);
        }

        view.HomeClose.Click += (_, _) => SetIdleCore(showTab: true);
        view.RecordingsLink.Click += (_, _) => OpenMainWindow(EdgePanelPage.Recordings);
        view.SettingsLink.Click += (_, _) => OpenMainWindow(EdgePanelPage.Settings);
        view.SignInButton.Click += (_, _) =>
        {
            Log.Ui.Info($"edge panel sign in requested");
            SetIdleCore(showTab: true);
            SignInRequested?.Invoke();
        };
        view.TranscribeTile.Click += (_, _) =>
        {
            // A tile click while that mode records stops it (spec 04 section 5.2).
            var recording = phase is LivePhase.Recording or LivePhase.Starting;
            Log.Ui.Info($"edge panel tile transcribe recording={recording}");
            (recording ? StopRequested : TranscribeRequested)?.Invoke();
        };
        view.TranslateTile.Click += (_, _) =>
        {
            var recording = phase is LivePhase.Recording or LivePhase.Starting;
            Log.Ui.Info($"edge panel tile translate recording={recording}");
            if (recording)
            {
                StopRequested?.Invoke();
            }
            else
            {
                TranslateRequested?.Invoke(translateInto);
            }
        };
        view.TranslateIntoField.Click += (_, _) => TranslateIntoMenu().ShowAt(view.TranslateIntoField);
        view.MinimizeButton.Click += (_, _) => Minimize();
        view.StopButton.Click += (_, _) =>
        {
            Log.Ui.Info($"edge panel stop");
            StopRequested?.Invoke();
        };
        view.LiveCopy.Click += (_, _) =>
        {
            var text = (finalText + provisionalText).Trim();
            if (text.Length > 0 && ClipboardWriter.SetText(text))
            {
                liveCopied = true;
                RenderCopy();
                motion.FadeTo(view.LiveCopyLabel, 1, 160);
            }
        };
        view.OutcomeClose.Click += (_, _) => SetIdleCore(showTab: true);
        view.OutcomeCopy.Click += (_, _) =>
        {
            if (outcomeText.Length > 0 && ClipboardWriter.SetText(outcomeText))
            {
                outcomeCopied = true;
                RenderOutcomeCopy();
            }
        };
        view.NewRecording.Click += (_, _) =>
        {
            SetIdleCore(showTab: true);
            TranscribeRequested?.Invoke();
        };
    }

    private void OpenMainWindow(EdgePanelPage page)
    {
        Log.Ui.Info($"edge panel open main window page={page}");
        SetIdleCore(showTab: true);
        OpenMainWindowRequested?.Invoke(page);
    }
}
