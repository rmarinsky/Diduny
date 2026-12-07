using System.Numerics;
using Diduny.Win.Core.Dictation.Output;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Engine;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Panel;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Time;
using Diduny.Win.Native.Clipboard;
using Diduny.Win.Native.Overlay;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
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

    /// <summary>"Providers..." in the live panel's Engine menu: Engines > Providers.</summary>
    Providers,
}

/// <summary>
/// The P1 edge panel: command home, live dictation panel and outcome card next to the edge tab (spec 04; dictation
/// states from spec 01 section 1.3). The host owns the tab and the recording state machine and drives this class.
/// All members must be called on the UI thread. The panel never takes focus from the app the user types in.
/// <para>Wiring (AppHost): create it after the edge tab, <c>new EdgePanelController(edgeTab, strings)</c>; subscribe to
/// the events; call the Show/Set methods from the dictation state changes; <c>Dispose</c> before the tab.</para>
/// </summary>
public sealed partial class EdgePanelController : IDisposable // P6 S2: partial (EdgePanelController.TranslateMeeting.cs)
{
    /// <summary>Spec 01 section 1.3: after success the text shows, then idle after 1.5 s.
    /// OPEN-QUESTION: spec 04 section 5.5 says the outcome card closes 800 ms after a paste.</summary>
    public static readonly TimeSpan SuccessHold = TimeSpan.FromSeconds(1.5);

    /// <summary>Spec 01 section 1.3: after an error the message shows, then idle after 2.0 s.
    /// OPEN-QUESTION: spec 04 section 5.6 says 3 s.</summary>
    public static readonly TimeSpan ErrorHold = TimeSpan.FromSeconds(2.0);

    /// <summary>Default info duration (<c>showInfo</c>, spec 04 section 5.6).</summary>
    public static readonly TimeSpan InfoHold = TimeSpan.FromSeconds(1.5);

    /// <summary>Spec 03 section 1.3: a meeting outcome goes to idle after 2.0 s.</summary>
    public static readonly TimeSpan MeetingSuccessHold = TimeSpan.FromSeconds(2.0);

    private const double LiveHeight = 312;
    private const double MeetingLiveHeight = 417;
    private const double HoverOutCollapseMs = 450;
    private const double LiveTextInterval = 0.1;

    // Segoe Fluent Icons: Microphone (SF "mic"), Important (SF "exclamationmark").
    private static readonly string MicGlyph = char.ConvertFromUtf32(0xE720);
    private static readonly string ErrorGlyph = char.ConvertFromUtf32(0xE171);

    // Segoe Fluent Icons: Globe (SF "globe"), the voice translation glyph.
    private static readonly string GlobeGlyph = char.ConvertFromUtf32(0xE774);

    // Segoe Fluent Icons: Laptop (SF "laptopcomputer"), the meeting live panel glyph.
    private static readonly string LaptopGlyph = char.ConvertFromUtf32(0xE7F8);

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
    private DictationLiveSession? liveSession;
    private MeetingLiveMode? meetingMode;
    private IReadOnlyList<MeetingLiveLine> meetingTurns = [];
    private string? statusDetail;
    private Guid? outcomeRecordingId;

    // P6 S1: the meeting engine switch (spec 11 sections 2 and 3). Null segment: the P3 look (Cloud or Record only).
    private MeetingSegment? meetingSegment;
    private string? meetingEngine;
    private IReadOnlySet<MeetingSegment> meetingAvailable = new HashSet<MeetingSegment> { MeetingSegment.Cloud, MeetingSegment.RecordOnly };
    private string? meetingLine;
    private (string Text, MeetingLineAction Action)? meetingLineLink;
    private IReadOnlyList<MeetingPanelNote> meetingMarkers = [];
    private string? meetingStopLine;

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
        WireHeaderDrag();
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

    /// <summary>The meeting toggle (spec 03 section 1.1): the Record meeting tile, Stop on the meeting live panel and
    /// "New recording" on the meeting outcome. The controller decides: idle → start, recording → stop.</summary>
    public event Action? MeetingToggleRequested;

    /// <summary>"Open recording" on the meeting outcome: open that recording in Recordings.</summary>
    public event Action<Guid>? OpenRecordingRequested;

    /// <summary>P9: the "Batch files &amp; URLs" link, or files dropped on it (Q99): open the batch composer.</summary>
    // Port of: EdgeCommandExpandedView batch link (commandPanel.batch)
    public event Action<IReadOnlyList<string>?>? BatchRequested;

    private enum Content
    {
        None,
        Home,
        Live,
        Outcome,
        Prompt, // P6 S3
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

    // ---- Live pickers (P5, spec 10 sections 10, 11, 5.2; spec 04 section 5.4.1) ----

    /// <summary>The live session of the dictation that starts now: its Engine and Output fields are menus while it
    /// records, and its switch line, voice command and preview show here. Null: static fields (today's look).</summary>
    public void AttachLiveSession(DictationLiveSession? session)
    {
        if (liveSession is not null)
        {
            liveSession.Changed -= OnLiveSessionChanged;
        }

        liveSession = session;
        if (session is not null)
        {
            session.Changed += OnLiveSessionChanged;
        }

        RenderLiveMode();
    }

    private void OnLiveSessionChanged() => dispatcher.TryEnqueue(() =>
    {
        RenderLiveMode();
        if (content == Content.Live && !minimized)
        {
            Place(LiveHeightNow());
        }
    });

    /// <summary>Engine names are not localized (spec 10 section 10.2), but they are UI text, so they live in Strings.</summary>
    private string EngineName(string engine) => strings[engine switch
    {
        MeetingEngineIds.ElevenLabs => "Live_EngineElevenLabs",
        MeetingEngineIds.Whisper => "Live_EngineWhisper",
        MeetingEngineIds.Parakeet => "Live_EngineParakeet",
        _ => "Panel_EngineDidunyCloud",
    }];

    private string OutputName(DictationOutput output) => output.TargetLanguage is { } code ? LanguageName(code) : strings["Live_Original"];

    /// <summary>The pickers, the caption with "Set by voice · Undo" and the switch line of a dictation live session.</summary>
    private void RenderLivePickers(bool translation)
    {
        var session = meetingMode is null ? liveSession : null;
        var canEngine = session?.CanSwitchEngine == true;
        var canOutput = session?.CanPickOutput == true;
        StylePicker(view.LiveEngineField, view.LiveEngineValue, view.LiveEngineChevron, canEngine);
        StylePicker(view.OutputField, view.OutputValue, view.OutputChevron, canOutput);
        view.UndoVoiceLink.Visibility = Visibility.Collapsed;
        view.SwitchLine.Visibility = Visibility.Collapsed;
        if (session is null)
        {
            return;
        }

        var store = session.Store;
        var translating = store.IsTranslating;
        view.LiveTitle.Text = strings[translating ? "Live_TitleTranslation" : "Live_TitleDictation"];
        view.LiveIconGlyph.Glyph = translating ? GlobeGlyph : MicGlyph;
        view.OutputValue.Text = OutputName(store.DisplayedOutput);
        view.LiveEngineValue.Text = EngineName(session.SelectedEngine);
        AutomationProperties.SetItemStatus(view.OutputField, view.OutputValue.Text);
        AutomationProperties.SetItemStatus(view.LiveEngineField, view.LiveEngineValue.Text);
        if (store.VoiceCommand is not null && canOutput)
        {
            view.LiveCaption.Text = strings["Live_SetByVoice"];
            view.UndoVoiceLink.Visibility = Visibility.Visible;
        }
        else if (store.PreviewPastLimit)
        {
            view.LiveCaption.Text = strings["Live_TranslationAfterStop"];
        }
        else if (translating != translation)
        {
            view.LiveCaption.Text = strings[translating ? "Live_CaptionTranslation" : "Live_Caption"];
        }

        if (SwitchLineText(session) is { } line)
        {
            view.SwitchLine.Text = line;
            view.SwitchLine.Visibility = Visibility.Visible;
        }
    }

    // Port of: LiveDictationSwitchInputs.dictationSwitchLine and MeetingSwitchText (Diduny/App/LiveDictationSwitchInputs.swift).
    private string? SwitchLineText(DictationLiveSession session)
    {
        if (phase != LivePhase.Recording)
        {
            return null;
        }

        if (session.ConnectingEngine is { } connecting)
        {
            return strings.Format("Live_SwitchConnecting", EngineName(connecting));
        }

        if (session.SwitchFailure is { } failure)
        {
            var key = failure switch
            {
                EngineFailure.NoInternet => "Live_SwitchNoInternet",
                EngineFailure.NoModel => "Live_SwitchNoModel",
                EngineFailure.NoQuota => "Live_SwitchNoQuota",
                EngineFailure.SignedOut => "Live_SwitchSignedOut",
                EngineFailure.NeedsKey => "Live_SwitchNeedsKey",
                _ => "Live_SwitchFailed",
            };
            return strings.Format(key, EngineName(session.SelectedEngine));
        }

        return session.RestComesAfterStop ? strings["Live_SwitchRestAfterStop"]
            : session.RestTranslatedAfterStop ? strings["Live_SwitchRestTranslated"]
            : null;
    }

    /// <summary>Spec 04 picker field: tint, accent value and chevron when it opens a menu; else the static grey field.</summary>
    private void StylePicker(Button field, TextBlock value, FontIcon chevron, bool interactive)
    {
        field.IsHitTestVisible = interactive;
        field.IsTabStop = interactive;
        field.Background = (Brush)ThemeResources.Get(view, interactive ? "TintBrush" : "BoxBrush");
        value.Foreground = (Brush)ThemeResources.Get(view, interactive ? "AccentTextBrush" : "TextBrush");
        chevron.Visibility = interactive ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A menu that keeps the panel open while it shows (spec 10 section 13: an open menu is an open surface).</summary>
    private MenuFlyout PanelMenu()
    {
        var menu = new MenuFlyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = false,
        };
        menu.Opened += (_, _) => menuOpen = true;
        menu.Closed += (_, _) =>
        {
            menuOpen = false;
            pointerOutsideSince = 0;
        };
        return menu;
    }

    private static MenuFlyoutItem Header(string text) => new() { Text = text, IsEnabled = false };

    private static ToggleMenuFlyoutItem Row(string text, string? subline, bool chosen, bool enabled, Action pick)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = chosen, IsEnabled = enabled };
        if (subline is not null)
        {
            ToolTipService.SetToolTip(item, subline);
            AutomationProperties.SetHelpText(item, subline);
        }

        item.Click += (_, _) => pick();
        return item;
    }

    // Port of: CommandHome.engineMenu (Diduny/Features/EdgeCommandPanel/EdgeCommandHome.swift), spec 04 section 5.2.
    // OPEN-QUESTION: a MenuFlyout has no sublines; "Each mode uses its own default" and the other sublines are tooltips.
    private MenuFlyout EngineMenu(DictationLiveSession session)
    {
        var menu = PanelMenu();
        menu.Items.Add(Row(strings["Live_EngineAsInSettings"], strings["Live_EngineAsInSettingsSubline"], chosen: false, enabled: true,
            () => session.PickEngine(DictationEngineMenu.AsInSettingsRowId)));
        foreach (var (header, engines) in new[] { ("Live_EngineGroupCloud", DictationEngineMenu.CloudEngines), ("Live_EngineGroupLocal", DictationEngineMenu.LocalEngines) })
        {
            var rows = DictationEngineMenu.Rows(engines, session.Readiness);
            if (rows.Count == 0)
            {
                continue;
            }

            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Header(strings[header]));
            foreach (var row in rows)
            {
                var reason = row.Enabled ? null : strings[row.Readiness.State == EngineReadinessState.NoQuota ? "Live_EngineNoQuota" : "Live_EngineNotOnThisPc"];
                menu.Items.Add(Row(EngineName(row.EngineId), reason, row.EngineId == session.SelectedEngine, row.Enabled, () => session.PickEngine(row.EngineId)));
            }
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Row(strings["Live_EngineProviders"], strings["Live_EngineProvidersSubline"], chosen: false, enabled: true, () =>
        {
            // The recording goes on: the panel stays.
            Log.Ui.Info($"edge panel engine menu providers");
            OpenMainWindowRequested?.Invoke(EdgePanelPage.Providers);
        }));
        return menu;
    }

    // Port of: DictationOutputMenu.model (Diduny/Features/DictationOverlay/LivePanelState.swift), spec 04 section 5.4.1.
    // OPEN-QUESTION: the Mac menu has a search field; a MenuFlyout has none (as the Translate into menu).
    private MenuFlyout OutputMenu(DictationLiveSession session)
    {
        var menu = PanelMenu();
        var comparer = StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo(strings.Language), ignoreCase: true);
        var selected = session.Store.SelectedOutput;
        foreach (var (group, rows) in DictationOutputMenu.Groups(yourLanguages, LanguageName, comparer))
        {
            if (rows.Count == 0)
            {
                continue;
            }

            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                menu.Items.Add(Header(strings[group == "yourLanguages" ? "Live_OutputYourLanguages" : "Panel_AllLanguages"]));
            }

            foreach (var rowId in rows)
            {
                if (DictationOutputMenu.Output(rowId) is not { } output || !session.Store.OutputOptions.Contains(output))
                {
                    continue;
                }

                var subline = output.IsOriginal ? strings["Live_OriginalSubline"] : null;
                menu.Items.Add(Row(OutputName(output), subline, output == selected, enabled: true, () => session.PickOutput(output)));
            }
        }

        return menu;
    }

    // ---- Meeting (P3, spec 03 section 1, spec 04 sections 5.2, 5.4.2, 5.5) ----

    /// <summary>The Record meeting tile caption: "System + mic" or "System audio". Call at start and when the setting changes.</summary>
    public void SetMeetingAudioSource(MeetingAudioSource source)
    {
        view.RecordMeetingCaption.Text = strings[MeetingPresentation.TileCaptionKey(source)];
        AutomationProperties.SetName(view.RecordMeetingTile, $"{strings["Panel_TileMeeting"]}, {view.RecordMeetingCaption.Text}");
    }

    /// <summary>The live panel shows a meeting in this mode; null = dictation or voice translation. Call before
    /// <see cref="ShowProcessing"/> / <see cref="ShowRecording"/> of each meeting; idle clears it.</summary>
    public void SetMeetingMode(MeetingLiveMode? mode)
    {
        if (meetingMode == mode)
        {
            return;
        }

        meetingMode = mode;
        if (mode is null)
        {
            ResetMeetingSwitch();
        }

        RenderLiveMode();
    }

    /// <summary>The live meeting text as speaker segments (any order of arrival; consecutive segments of one speaker
    /// join). A bare speaker number shows as "Speaker N". The text shows in the panel only; it is never logged.</summary>
    public void UpdateMeetingTranscript(IReadOnlyList<MeetingLiveLine> segments)
    {
        var turns = MeetingPresentation.Turns(segments ?? []);
        if (!turns.SequenceEqual(meetingTurns))
        {
            liveCopied = false;
        }

        meetingTurns = turns;
        RenderMeetingTranscript();
        RenderCopy();
    }

    /// <summary>A plain status that replaces "Recording live" while set, for example "Reconnecting…" or "Live transcript
    /// interrupted — audio still recording" (keys <c>Meeting_DetailReconnecting</c>, <c>Meeting_DetailLiveLost</c>). Null clears it.</summary>
    public void SetMeetingStatusDetail(string? detail)
    {
        statusDetail = string.IsNullOrEmpty(detail) ? null : detail;
        RenderStatus();
    }

    // ---- Meeting engine switch (P6 S1, spec 11 sections 2.2-2.4 and 3.3) ----

    /// <summary>A click on a segment that can be reached now.</summary>
    public event Action<MeetingSegment>? MeetingSegmentRequested;

    /// <summary>The link after the meeting line ("Try again", "Use Local", "Use Cloud").</summary>
    public event Action<MeetingLineAction>? MeetingLineActionRequested;

    /// <summary>The running segment and its engine; the caption, the engine field and the calm box follow it.</summary>
    public void SetMeetingSegment(MeetingSegment segment, string engineId)
    {
        meetingSegment = segment;
        meetingEngine = engineId;
        meetingMode = segment == MeetingSegment.RecordOnly ? MeetingLiveMode.RecordOnly : MeetingLiveMode.Cloud;
        RenderLiveMode();
    }

    /// <summary>The segments a click can switch to now.</summary>
    public void SetMeetingAvailableSegments(IReadOnlySet<MeetingSegment> segments)
    {
        meetingAvailable = segments;
        RenderSegments();
    }

    /// <summary>The warning, connecting or switch-failure line with its optional link; null text hides it.</summary>
    public void SetMeetingLine(string? text, string? linkText, MeetingLineAction action)
    {
        meetingLine = string.IsNullOrEmpty(text) ? null : text;
        meetingLineLink = meetingLine is not null && linkText is not null && action != MeetingLineAction.None ? (linkText, action) : null;
        RenderMeetingLineAndPlace();
    }

    /// <summary>The switch markers and gap notes (panel only; Copy never includes them).</summary>
    public void SetMeetingMarkers(IReadOnlyList<MeetingPanelNote> markers)
    {
        meetingMarkers = markers ?? [];
        RenderMeetingTranscript();
    }

    /// <summary>The hand-off line after Stop ("The live text stays. Whisper transcribes only the parts…"); null hides it.</summary>
    public void SetMeetingStopLine(string? text)
    {
        meetingStopLine = string.IsNullOrEmpty(text) ? null : text;
        RenderMeetingLineAndPlace();
    }

    private void ResetMeetingSwitch()
    {
        meetingSegment = null;
        meetingEngine = null;
        meetingAvailable = new HashSet<MeetingSegment> { MeetingSegment.Cloud, MeetingSegment.RecordOnly };
        meetingLine = null;
        meetingLineLink = null;
        meetingMarkers = [];
        meetingStopLine = null;
    }

    // Port of: MeetingPanelState.caption (EngineCaptions.meetingPanelCaption), Windows engines only.
    private string MeetingCaption()
    {
        var engine = meetingEngine ?? MeetingEngineIds.DidunyCloud;
        var onThisPc = engine is MeetingEngineIds.Whisper or MeetingEngineIds.Parakeet;
        return meetingMode == MeetingLiveMode.RecordOnly
            ? strings[onThisPc ? "MeetingEngine_CaptionRecordOnlyPc" : "Live_MeetingCaptionRecordOnly"]
            : strings[onThisPc ? "MeetingEngine_CaptionPreviewNoLabels" : engine == MeetingEngineIds.ElevenLabs ? "MeetingEngine_CaptionLiveNoLabels" : "Live_MeetingCaptionCloud"];
    }

    /// <summary>The meeting line while recording, the stop line while processing (the Mac shows it under the progress row;
    /// the Windows progress row has a fixed height, so it takes the switch line's place).</summary>
    private void RenderMeetingLine()
    {
        if (meetingMode is null)
        {
            view.MeetingLineLink.Visibility = Visibility.Collapsed;
            return;
        }

        var text = phase == LivePhase.Processing ? meetingStopLine : phase == LivePhase.Recording ? meetingLine : null;
        view.SwitchLine.Text = text ?? string.Empty;
        view.SwitchLine.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        var link = phase == LivePhase.Recording ? meetingLineLink : null;
        view.MeetingLineLink.Content = link?.Text;
        view.MeetingLineLink.Visibility = link is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RenderMeetingLineAndPlace()
    {
        RenderMeetingLine();
        if (content == Content.Live && !minimized)
        {
            Place(LiveHeightNow());
        }
    }

    private void OnSegmentTapped(MeetingSegment segment)
    {
        if (meetingSegment is null || phase != LivePhase.Recording || segment == meetingSegment || !meetingAvailable.Contains(segment))
        {
            return;
        }

        Log.Ui.Info($"edge panel meeting segment {Log.Public(segment.ToString())}");
        MeetingSegmentRequested?.Invoke(segment);
    }

    /// <summary>"Chapter N added" for 1.0 s (spec 03 section 1.4).</summary>
    public void ShowChapterAdded(int number) =>
        ShowInfo(strings.Format("Meeting_ChapterAdded", number), MeetingPresentation.ChapterAddedDuration);

    /// <summary>A meeting message for its spec duration (spec 03 section 1.3). <paramref name="deviceName"/> only for
    /// <see cref="MeetingNotice.MicrophoneFallback"/>; it shows in the panel and is never logged.</summary>
    public void ShowMeetingNotice(MeetingNotice notice, string? deviceName = null)
    {
        var text = notice switch
        {
            MeetingNotice.StopCurrentRecordingFirst => strings["Meeting_StopCurrentFirst"],
            MeetingNotice.SystemAudioInterrupted => strings["Meeting_SystemAudioInterrupted"],
            MeetingNotice.SystemAudioReconnected => strings["Meeting_SystemAudioReconnected"],
            MeetingNotice.MicrophoneChanged => strings["Meeting_MicChanged"],
            MeetingNotice.MicrophoneReconnected => strings["Meeting_MicReconnected"],
            MeetingNotice.MicrophoneFallback => strings.Format("Meeting_MicFallback", deviceName ?? string.Empty),
            MeetingNotice.MicrophoneUnavailable => strings["Meeting_MicUnavailable"],
            MeetingNotice.TranscribingInBackground => strings["Meeting_TranscribingInBackground"],
            _ => strings["Meeting_WokeAfterSleep"],
        };
        Log.Ui.Info($"edge panel meeting notice={notice}");
        ShowInfo(text, MeetingPresentation.Duration(notice));
    }

    /// <summary>The meeting outcome card (spec 04 section 5.5): "Meeting ended and pasted" or "Meeting saved", subtitle
    /// "6 min 22 s · making the transcript..." or "· transcript ready", "Open recording" and "New recording". Pasted
    /// closes after <see cref="MeetingSuccessHold"/>; saved stays until closed. Call again when the transcript is ready.</summary>
    public void ShowMeetingSuccess(TimeSpan duration, bool pasted, Guid? recordingId, bool transcriptReady)
    {
        StopLiveTimers();
        phase = LivePhase.None;
        Log.Ui.Info($"edge panel meeting outcome pasted={pasted} ready={transcriptReady} seconds={(int)duration.TotalSeconds}");
        if (minimized)
        {
            SetIdleCore(showTab: true);
            return;
        }

        var (minutes, seconds) = MeetingPresentation.DurationParts(duration);
        var length = minutes > 0 ? strings.Format("Outcome_DurationMinutes", minutes, seconds) : strings.Format("Outcome_DurationSeconds", seconds);
        outcomeRecordingId = recordingId;
        view.OutcomeTitle.Text = strings[pasted ? "Outcome_MeetingPasted" : "Outcome_MeetingSaved"];
        view.OutcomeSubtitle.Text = strings.Format(transcriptReady ? "Outcome_MeetingReady" : "Outcome_MeetingMaking", length);
        view.OutcomeSubtitle.Visibility = Visibility.Visible;
        view.ResultBox.Visibility = Visibility.Collapsed;
        view.OutcomeButtons.Visibility = Visibility.Visible;
        view.OutcomeCopy.Visibility = Visibility.Collapsed;
        view.OpenRecording.Visibility = Visibility.Visible;
        view.OpenRecording.IsEnabled = recordingId is not null;
        var logo = transcriptReady ? LogoKind.Done : LogoKind.Info;
        if (content == Content.Outcome)
        {
            SetLogo(logo);
            Place(OutcomeHeight());
        }
        else
        {
            ShowOutcome(logo);
        }

        if (pasted)
        {
            Hold(MeetingSuccessHold);
        }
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

    /// <summary>The recording runs: the live panel shows at once with the logo entrance (spec 04 section 6).
    /// <paramref name="elapsed"/>: time already recorded (a meeting that started earlier); the timer counts from it.</summary>
    public void ShowRecording(TimeSpan? elapsed = null)
    {
        var entering = content != Content.Live;
        if (phase is LivePhase.None or LivePhase.Error)
        {
            ResetLiveState();
        }

        if (phase != LivePhase.Recording || elapsed is not null)
        {
            recordingStartedAt = Environment.TickCount64 - (long)(elapsed ?? TimeSpan.Zero).TotalMilliseconds;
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
        view.OutcomeCopy.Visibility = Visibility.Visible;
        view.OpenRecording.Visibility = Visibility.Collapsed;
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

    /// <summary>PasteMark with no caret (spec 10 section 14.3, P5 S5): the header alone with the logo's rim arc while
    /// saving, then the ring and one pulse with the outcome title; the panel goes when the landing fades (0.68 s).</summary>
    public void ShowHeaderLanding(bool done, bool pasted)
    {
        StopLiveTimers();
        phase = LivePhase.None;
        infoMessage = null;
        infoTimer.Stop();
        Log.Ui.Info($"edge panel header landing done={done}");
        if (minimized)
        {
            // Minimized: no header on screen; done closes to the idle tab (no stuck red dot).
            if (done)
            {
                SetIdleCore(showTab: true);
            }

            return;
        }

        var translated = liveTranslationTarget is not null;
        ShowCard(
            strings[!done ? "Live_SavingRecording" : !pasted ? "Outcome_Copied" : translated ? "Outcome_TranslatedPasted" : "Outcome_DictatedPasted"],
            done ? LogoKind.Done : LogoKind.Waiting);
        if (done)
        {
            Hold(TimeSpan.FromSeconds(Core.PasteMark.PasteMarkPlan.HeaderLandingDismissDelay(motion.Reduced)));
        }
        else
        {
            holdTimer.Stop();
        }
    }

    /// <summary>Back to the idle tab: the panel folds away (content fade, then the tab shows).</summary>
    /// <summary>
    /// The setup guide's panel preview (Mac OnboardingProductionPanelPreview): a new home view with this panel's current
    /// texts (Translate into, the meeting captions), in the signed-in look so the tiles read as active. It has no window
    /// and no handlers: the caller decides what a click does. Nothing here changes the real panel.
    /// </summary>
    public EdgePanelView CreateHomePreview()
    {
        var preview = new EdgePanelView();
        foreach (var part in new UIElement[] { preview.Live, preview.Outcome, preview.Prompt })
        {
            part.Visibility = Visibility.Collapsed;
        }

        preview.Home.Visibility = Visibility.Visible;
        preview.SignInNotice.Visibility = Visibility.Collapsed;
        foreach (var (from, to) in new (TextBlock From, TextBlock To)[]
        {
            (view.HomeTitle, preview.HomeTitle),
            (view.HomeEngineLabel, preview.HomeEngineLabel),
            (view.HomeEngineValue, preview.HomeEngineValue),
            (view.TranslateIntoLabel, preview.TranslateIntoLabel),
            (view.TranslateIntoValue, preview.TranslateIntoValue),
            (view.TranscribeTitle, preview.TranscribeTitle),
            (view.TranscribeCaption, preview.TranscribeCaption),
            (view.TranslateTitle, preview.TranslateTitle),
            (view.TranslateCaption, preview.TranslateCaption),
            (view.RecordMeetingTitle, preview.RecordMeetingTitle),
            (view.RecordMeetingCaption, preview.RecordMeetingCaption),
            (view.TranslateMeetingTitle, preview.TranslateMeetingTitle),
            (view.TranslateMeetingCaption, preview.TranslateMeetingCaption),
        })
        {
            to.Text = from.Text;
        }

        foreach (var (from, to) in new (Button From, Button To)[]
        {
            (view.RecordingsLink, preview.RecordingsLink),
            (view.SettingsLink, preview.SettingsLink),
            (view.BatchLink, preview.BatchLink),
            (view.HomeClose, preview.HomeClose),
            (view.TranslateIntoField, preview.TranslateIntoField),
            (view.TranscribeTile, preview.TranscribeTile),
            (view.TranslateTile, preview.TranslateTile),
            (view.RecordMeetingTile, preview.RecordMeetingTile),
            (view.TranslateMeetingTile, preview.TranslateMeetingTile),
        })
        {
            if (from.Content is string text)
            {
                to.Content = text;
            }

            AutomationProperties.SetName(to, AutomationProperties.GetName(from));
        }

        AutomationProperties.SetName(preview.Home, AutomationProperties.GetName(view.Home));
        return preview;
    }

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
        statusDetail = null;
        if (meetingMode is not null)
        {
            // A meeting ended: the next recording is a dictation unless the host sets the meeting mode again.
            meetingMode = null;
            RenderLiveMode();
        }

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
        foreach (var part in new UIElement[] { view.Home, view.Live, view.Outcome, view.Prompt })
        {
            part.Visibility = part == visible ? Visibility.Visible : Visibility.Collapsed;
            PanelMotion.Reset(part);
        }
    }

    private void Place(double heightEpx)
    {
        placedHeightEpx = heightEpx;

        // Spec 04 section 3.3: phase updates do not move the window during a header drag; the drop places it.
        if (!headerDrag.IsDragging)
        {
            window.ShowAt(tab.PanelFrame(364, heightEpx));
        }
    }

    private double HomeHeight() => Measure(signedIn ? 326 : 250);

    private double OutcomeHeight() => Measure(meetingMode is null ? 169 : 117);

    private double LiveHeightNow()
    {
        var height = meetingMode is null ? LiveHeight : MeetingLiveHeight;
        return Math.Max(height, Measure(height));
    }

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
        statusDetail = null;
        meetingTurns = [];
        RenderMeetingTranscript();
        ApplyLiveText(string.Empty, string.Empty);
    }

    /// <summary>Speaker turns in the meeting box (spec 04 section 5.4.2 item 4); the calm box on Record only with no text.</summary>
    private void RenderMeetingTranscript()
    {
        var blocks = view.MeetingTranscript.Blocks;
        blocks.Clear();
        var meeting = meetingMode is not null;
        var calm = meetingMode == MeetingLiveMode.RecordOnly && meetingTurns.Count == 0 && meetingMarkers.Count == 0;
        view.CalmBox.Visibility = calm ? Visibility.Visible : Visibility.Collapsed;
        view.TranscriptScroll.Visibility = calm ? Visibility.Collapsed : Visibility.Visible;
        if (!meeting || calm)
        {
            return;
        }

        if (meetingTurns.Count == 0 && meetingMarkers.Count == 0)
        {
            var listening = new Paragraph();
            listening.Inlines.Add(new Run { Text = strings["Live_Listening"], Foreground = (Brush)ThemeResources.Get(view, "SecondaryTextBrush") });
            blocks.Add(listening);
            return;
        }

        // P6 S1 (spec 11 section 2.3): a marker and its gap note sit after the turns before the switch, in caption secondary.
        void AddMarkers(Func<MeetingPanelNote, bool> where)
        {
            foreach (var marker in meetingMarkers.Where(where))
            {
                var note = new Paragraph { Margin = new Thickness(0, 2, 0, 4) };
                var brush = (Brush)ThemeResources.Get(view, "SecondaryTextBrush");
                var size = (double)Application.Current.Resources["CaptionFontSize"];
                note.Inlines.Add(new Run { Text = marker.Marker, FontSize = size, Foreground = brush });
                if (marker.Gap is { } gap)
                {
                    note.Inlines.Add(new LineBreak());
                    note.Inlines.Add(new Run { Text = gap, FontSize = size, Foreground = brush });
                }

                blocks.Add(note);
            }
        }

        var index = 0;
        foreach (var turn in meetingTurns)
        {
            var before = index++;
            AddMarkers(m => Math.Max(m.AfterTurnCount, 0) == before);
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
            if (SpeakerLabel(turn.Speaker) is { } label)
            {
                paragraph.Inlines.Add(new Run
                {
                    Text = label,
                    FontSize = (double)Application.Current.Resources["CaptionFontSize"],
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = (Brush)ThemeResources.Get(view, "AccentTextBrush"),
                });
                paragraph.Inlines.Add(new LineBreak());
            }

            paragraph.Inlines.Add(new Run { Text = turn.Text });
            blocks.Add(paragraph);
        }

        var count = meetingTurns.Count;
        // The panel joins one speaker's turns, so a count past the shown turns lands at the end.
        AddMarkers(m => m.AfterTurnCount >= count);
        view.TranscriptScroll.UpdateLayout();
        view.TranscriptScroll.ChangeView(null, view.TranscriptScroll.ScrollableHeight, null, disableAnimation: true);
    }

    private string? SpeakerLabel(string? speaker) => speaker is null
        ? null
        : MeetingPresentation.SpeakerNumber(speaker) is int n ? strings.Format("Live_Speaker", n) : speaker;

    private void ApplyLiveText(string final, string provisional)
    {
        // Spec 10 section 12: "Copied" stays until the next recording (ResetLiveState), as the Mac CopyButton.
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
        view.PhaseGlyph.Glyph = phase == LivePhase.Error ? ErrorGlyph : ModeGlyph();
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
        RenderMeetingLine();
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
        else if (phase == LivePhase.Recording && statusDetail is not null)
        {
            text = statusDetail;
        }
        else if (phase == LivePhase.Recording && TranslateMeetingStatus() is { } translateStatus) // P6 S2
        {
            text = translateStatus;
        }
        else if (phase == LivePhase.Recording && meetingMode == MeetingLiveMode.RecordOnly)
        {
            text = strings["Live_StatusMeetingNoLiveText"];
        }
        else if (phase == LivePhase.Recording && meetingMode is null && liveSession is { RunningHasLiveText: false })
        {
            // After a switch to an engine without live text (spec 04 section 5.4 status table).
            text = strings["Live_StatusNoLiveText"];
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
        view.LiveCopy.IsEnabled = meetingMode is null ? finalText.Length + provisionalText.Length > 0 : meetingTurns.Count > 0;
        view.LiveCopy.IsEnabled = IsTranslateMeeting ? TranslateMeetingHasText : view.LiveCopy.IsEnabled; // P6 S2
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

        /// <summary>PasteMark header landing while saving: the rim arc spins.</summary>
        Waiting,
    }

    private void SetLogo(LogoKind kind)
    {
        view.LogoCheck.Visibility = kind == LogoKind.Done ? Visibility.Visible : Visibility.Collapsed;
        view.LogoRing.Visibility = kind is LogoKind.Info or LogoKind.Waiting ? Visibility.Collapsed : Visibility.Visible;
        view.LogoArc.IsActive = kind == LogoKind.Waiting;
        view.LogoArc.Visibility = kind == LogoKind.Waiting ? Visibility.Visible : Visibility.Collapsed;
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
        if (headerDrag.IsPressed)
        {
            // A drag never collapses the panel (spec 04 section 3.3): close after the drop.
            holdTimer.Start();
            return;
        }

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

        if (menuOpen || headerDrag.IsPressed || window.ContainsCursor())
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
        view.BatchLink.Content = strings["Batch_PanelLink"];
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
        view.RecordMeetingTitle.Text = strings["Panel_TileMeeting"];
        SetMeetingAudioSource(MeetingAudioSource.SystemPlusMicrophone);
        view.LiveTextGroupLabel.Text = strings["Live_SegmentLiveText"];
        view.AfterStopGroupLabel.Text = strings["Live_SegmentAfterStop"];
        view.LocalSegmentText.Text = strings["Live_SegmentLocal"];
        view.CloudSegmentText.Text = strings["Live_SegmentCloud"];
        view.RecordOnlySegmentText.Text = strings["Live_SegmentRecordOnly"];
        AutomationProperties.SetName(view.MeetingSegments, strings["Live_SegmentLiveText"]);
        view.MeetingEngineValue.Text = strings["Panel_EngineDidunyCloud"];
        view.CalmTitle.Text = strings["Live_CalmTitle"];
        view.CalmDetail.Text = strings["Live_CalmDetailRecordOnly"];
        view.OpenRecordingLabel.Text = strings["Outcome_OpenRecording"];
        Name(view.OpenRecording, "Outcome_OpenRecording");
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
        view.UndoVoiceLink.Content = strings["Live_Undo"];
        AutomationProperties.SetHelpText(view.UndoVoiceLink, strings["Live_UndoHelp"]);
        Name(view.OutputField, "Live_Output");
        Name(view.LiveEngineField, "Panel_Engine");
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
        FillTranslateMeetingText(); // P6 S2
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

    private string ModeGlyph() => meetingMode is not null ? LaptopGlyph : liveTranslationTarget is null ? MicGlyph : GlobeGlyph;

    /// <summary>Title, glyphs, Output value, caption and Stop keycap of the live panel for the current mode.</summary>
    private void RenderLiveMode()
    {
        var translation = liveTranslationTarget is not null;
        var meeting = meetingMode is not null;
        var recordOnly = meetingMode == MeetingLiveMode.RecordOnly;
        view.LiveTitle.Text = strings[meeting ? "Live_TitleMeeting" : translation ? "Live_TitleTranslation" : "Live_TitleDictation"];
        view.LiveIconGlyph.Glyph = ModeGlyph();
        view.OutputValue.Text = translation ? LanguageName(liveTranslationTarget!) : strings["Live_Original"];
        view.LiveCaption.Text = meeting ? MeetingCaption() : strings[translation ? "Live_CaptionTranslation" : "Live_Caption"];
        AutomationProperties.SetAutomationId(view.Live, meeting ? "livePanel.meeting" : translation ? "livePanel.dictationTranslation" : "livePanel.dictation");
        RenderLivePickers(translation);
        RenderMeetingLine();
        view.MeetingEngineValue.Text = EngineName(meetingEngine ?? MeetingEngineIds.DidunyCloud);

        view.DictationFields.Visibility = meeting ? Visibility.Collapsed : Visibility.Visible;
        view.MeetingSegments.Visibility = meeting ? Visibility.Visible : Visibility.Collapsed;
        view.MeetingEngineField.Visibility = meeting ? Visibility.Visible : Visibility.Collapsed;
        view.MeetingEngineLabel.Text = strings[recordOnly ? "Live_TranscriptAfterStop" : "Panel_Engine"];
        view.TranscriptBox.Height = (double)Application.Current.Resources[meeting ? "TranscriptMeetingHeight" : "TranscriptDictationHeight"];
        view.Transcript.Visibility = meeting ? Visibility.Collapsed : Visibility.Visible;
        view.MeetingTranscript.Visibility = meeting ? Visibility.Visible : Visibility.Collapsed;
        view.ProgressLine.Text = strings[meeting ? "Live_SavingRecording" : "Live_Finishing"];
        RenderSegments();
        RenderMeetingTranscript();
        RenderTranslateMeetingMode(); // P6 S2

        // OPEN-QUESTION: the keycap shows the default chord, as the dictation keycap does; a rebind is not reflected yet.
        var keycap = strings[meeting ? "Hint_Meeting" : translation ? "Live_StopKeycapTranslation" : "Live_StopKeycap"];
        view.StopKeycap.Text = keycap;
        AutomationProperties.SetHelpText(view.StopButton, strings.Format("Live_StopHelp", keycap, strings["Live_CancelKeys"]));
        if (content == Content.Live)
        {
            RenderLive();
        }
    }

    /// <summary>The meeting segments show this meeting's mode: Cloud or Record only selected; Local is not in v1.</summary>
    private void RenderSegments()
    {
        void Paint(Border segment, TextBlock text, bool selected, bool available)
        {
            segment.Background = selected ? (Brush)ThemeResources.Get(view, "AccentFillBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            text.Foreground = (Brush)ThemeResources.Get(view, selected ? "OnAccentBrush" : available ? "TextBrush" : "SecondaryTextBrush");
            text.Opacity = available ? 1 : 0.6;
        }

        // P6 S1: the running segment is selected; a segment the switch cannot reach now is dimmed.
        var selected = meetingSegment ?? (meetingMode == MeetingLiveMode.RecordOnly ? MeetingSegment.RecordOnly : MeetingSegment.Cloud);
        Paint(view.LocalSegment, view.LocalSegmentText, selected == MeetingSegment.ThisPc, meetingAvailable.Contains(MeetingSegment.ThisPc));
        Paint(view.CloudSegment, view.CloudSegmentText, selected == MeetingSegment.Cloud, meetingAvailable.Contains(MeetingSegment.Cloud));
        Paint(view.RecordOnlySegment, view.RecordOnlySegmentText, selected == MeetingSegment.RecordOnly, meetingAvailable.Contains(MeetingSegment.RecordOnly));
        AutomationProperties.SetItemStatus(view.MeetingSegments, strings[selected switch
        {
            MeetingSegment.ThisPc => "Live_SegmentLocal",
            MeetingSegment.RecordOnly => "Live_SegmentRecordOnly",
            _ => "Live_SegmentCloud",
        }]);
    }

    private void WireButtons()
    {
        foreach (var button in new Button[] { view.TranscribeTile, view.TranslateTile, view.RecordMeetingTile, view.TranslateIntoField, view.LiveCopy, view.StopButton, view.OutcomeCopy, view.OpenRecording, view.NewRecording, view.SignInButton })
        {
            motion.AttachPress(button);
        }

        view.HomeClose.Click += (_, _) => SetIdleCore(showTab: true);
        view.RecordingsLink.Click += (_, _) => OpenMainWindow(EdgePanelPage.Recordings);
        view.SettingsLink.Click += (_, _) => OpenMainWindow(EdgePanelPage.Settings);
        view.BatchLink.Click += (_, _) => RequestBatch(null);
        Main.Pages.Batches.BatchFiles.AttachDrop(view.BatchLink, RequestBatch);
        view.SignInButton.Click += (_, _) =>
        {
            Log.Ui.Info($"edge panel sign in requested");
            SetIdleCore(showTab: true);
            SignInRequested?.Invoke();
        };
        view.TranscribeTile.Click += (_, _) =>
        {
            // A tile click while that mode records stops it (spec 04 section 5.2). During a meeting the host answers
            // "Stop current recording first".
            var recording = meetingMode is null && phase is LivePhase.Recording or LivePhase.Starting;
            Log.Ui.Info($"edge panel tile transcribe recording={recording}");
            (recording ? StopRequested : TranscribeRequested)?.Invoke();
        };
        view.TranslateTile.Click += (_, _) =>
        {
            var recording = meetingMode is null && phase is LivePhase.Recording or LivePhase.Starting;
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
        view.LiveEngineField.Click += (_, _) =>
        {
            if (liveSession is { CanSwitchEngine: true } session)
            {
                EngineMenu(session).ShowAt(view.LiveEngineField);
            }
        };
        view.OutputField.Click += (_, _) =>
        {
            if (liveSession is { CanPickOutput: true } session)
            {
                OutputMenu(session).ShowAt(view.OutputField);
            }
        };
        view.UndoVoiceLink.Click += (_, _) => liveSession?.UndoVoiceCommand();
        view.LocalSegment.Tapped += (_, _) => OnSegmentTapped(MeetingSegment.ThisPc); // P6 S1
        view.CloudSegment.Tapped += (_, _) => OnSegmentTapped(MeetingSegment.Cloud); // P6 S1
        view.RecordOnlySegment.Tapped += (_, _) => OnSegmentTapped(MeetingSegment.RecordOnly); // P6 S1
        view.MeetingLineLink.Click += (_, _) =>
        {
            if (meetingLineLink is { } link)
            {
                Log.Ui.Info($"edge panel meeting line action {Log.Public(link.Action.ToString())}");
                MeetingLineActionRequested?.Invoke(link.Action);
            }
        };
        view.MinimizeButton.Click += (_, _) => Minimize();
        view.RecordMeetingTile.Click += (_, _) =>
        {
            Log.Ui.Info($"edge panel tile meeting");
            MeetingToggleRequested?.Invoke();
        };
        view.StopButton.Click += (_, _) =>
        {
            Log.Ui.Info($"edge panel stop meeting={meetingMode is not null}");
            (IsTranslateMeeting ? TranslateMeetingToggleRequested : meetingMode is null ? StopRequested : MeetingToggleRequested)?.Invoke(); // P6 S2
        };
        view.LiveCopy.Click += (_, _) =>
        {
            // OPEN-QUESTION: the Mac meeting panel has a "Copy new" split button (spec 04 section 5.1); the
            // live.meeting.cloud screenshot shows a plain "Copy", which Windows follows (it copies all turns).
            var text = IsTranslateMeeting ? TranslateMeetingCopyText() // P6 S2
                : meetingMode is null
                ? (finalText + provisionalText).Trim()
                : MeetingPresentation.PlainText(meetingTurns.Select(turn => (SpeakerLabel(turn.Speaker), turn.Text)));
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
            // OPEN-QUESTION: "New recording" on the meeting outcome starts a new meeting (the mode of the card).
            var meeting = meetingMode is not null;
            SetIdleCore(showTab: true);
            (meeting ? MeetingToggleRequested : TranscribeRequested)?.Invoke();
        };
        view.OpenRecording.Click += (_, _) =>
        {
            if (outcomeRecordingId is Guid id)
            {
                Log.Ui.Info($"edge panel open recording");
                SetIdleCore(showTab: true);
                OpenRecordingRequested?.Invoke(id);
            }
        };
        WireTranslateMeeting(); // P6 S2
    }

    private void RequestBatch(IReadOnlyList<string>? files)
    {
        Log.Ui.Info($"edge panel batch requested files={files?.Count ?? 0}");
        SetIdleCore(showTab: true);
        BatchRequested?.Invoke(files);
    }

    private void OpenMainWindow(EdgePanelPage page)
    {
        Log.Ui.Info($"edge panel open main window page={page}");
        SetIdleCore(showTab: true);
        OpenMainWindowRequested?.Invoke(page);
    }
}
