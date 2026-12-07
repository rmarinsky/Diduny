using Diduny.Win.Core.Dictation.Silence;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Shortcuts;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// Port of: ModesSettingsView, ModeRow, ModeExpander (Diduny/Features/Settings/ModesSettingsView.swift, Modes/*) and
/// ShortcutsSettingsView (Diduny/Features/Settings/Shortcuts/ShortcutsSettingsView.swift), the shipped v1 modes only
/// (spec 05 section 5, 00-plan P2):
/// Dictation, Translation and Meeting rows (Diduny Cloud only, OPEN-QUESTIONS Q3), then the other shortcuts (with Add
/// a meeting chapter, P3), then the apps Diduny ignores. Translate meeting comes with P6 (Q4), Files and URLs with P9.
/// P5 (spec 10 section 1): the signed-out notice, the Additional shortcut, "Stop, paste and send" and "Stop after silence"
/// rows of the Dictation and Translation options, and the "Stop, paste and send" and Clipboard history rows of the
/// other shortcuts. The engine menus stay Diduny Cloud until the engines land (S1). Every change is written at once;
/// the host applies it to the hook.
/// </summary>
public sealed partial class ModesPage : UserControl
{
    private const double ModeColumn = 150;
    private const double ShortcutColumn = 140;
    private const double PressesColumn = 184;
    private const double Gap = 10;
    private const double ExpanderSize = 26;
    private const double DetailIndent = ModeColumn + Gap;

    private readonly MainWindowServices services;
    private readonly Localizer s;
    private readonly DispatcherQueue dispatcher;
    private readonly StackPanel column;
    // One entry per field: the action id, or "<mode>.forceSubmit" for the copies in the mode options.
    private readonly Dictionary<string, (ShortcutField Field, TextBlock Warning, ShortcutAction Action)> fields = [];
    private readonly HashSet<ShortcutAction> expanded = [];
    private string? recording;
    private bool loading;
    private bool reloadQueued;

    public ModesPage(MainWindowServices services)
    {
        this.services = services;
        s = services.Strings;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        var (root, page) = Page(s["Modes_Title"], s["Modes_Subtitle"], "section.modes");
        column = new StackPanel();
        page.Children.Add(column);
        Content = root;
        AutomationProperties.SetName(this, s["Modes_Title"]);
        services.Settings.Changed += _ => dispatcher.TryEnqueue(QueueReload);
        services.Account.Changed += (_, _) => dispatcher.TryEnqueue(QueueReload);
        Unloaded += (_, _) => CancelRecording();
        Build();
    }

    /// <summary>The signed-out notice's "Sign in": the window opens Account.</summary>
    public event Action? OpenAccountRequested;

    private SettingsStore Settings => services.Settings;

    /// <summary>Opens the options of a mode row (Mac requestedModesExpander), for "Open Modes" on Meetings.</summary>
    public void Expand(ShortcutAction action)
    {
        if (expanded.Add(action))
        {
            Build();
        }
    }

    private void QueueReload()
    {
        // A recording field keeps its state; the rest is rebuilt from the settings after every write.
        if (reloadQueued || recording is not null)
        {
            return;
        }

        reloadQueued = true;
        dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            reloadQueued = false;
            Build();
        });
    }

    private void Build()
    {
        loading = true;
        try
        {
            column.Children.Clear();
            fields.Clear();
            if (!services.Account.SignedIn)
            {
                column.Children.Add(SignedOutNotice());
            }

            var uniform = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 0, 0, 16) };
            uniform.Children.Add(Body(s["Modes_UseOneEngine"]));
            var allEngines = PickerField(null, s["Modes_EngineCloud"], CloudMenu(), s["Modes_UseOneEngine"]);
            allEngines.Width = 220;
            uniform.Children.Add(allEngines);
            column.Children.Add(uniform);

            column.Children.Add(Header(s["Modes_HeaderMode"], s["Modes_HeaderEngine"], null, s["Modes_HeaderShortcut"], modeHeader: true));
            AddModeRow(ShortcutAction.Dictation, "", s["Modes_Dictation"], s["Modes_DictationCaption"], null);
            AddModeRow(ShortcutAction.VoiceTranslation, "", s["Modes_Translation"], s["Modes_TranslationCaption"], IntoField());

            // Meeting (P3): person.2. OPEN-QUESTION: the Mac "From calendar" field next to the engine is P7, not shown.
            AddModeRow(ShortcutAction.Meeting, "", s["Modes_Meeting"], s["Modes_MeetingCaption"], null);
            AddTranslateMeetingRow(); // P6 S2

            var other = Header(s["Modes_HeaderOther"], null, s["Modes_HeaderPresses"], s["Modes_HeaderShortcut"], modeHeader: false);
            other.Margin = new Thickness(0, 16, 0, 0);
            column.Children.Add(other);
            AddShortcutRow(ShortcutAction.Cancel, s["Modes_CancelRecording"], null);
            AddKeepAudioRow();
            AddShortcutRow(ShortcutAction.ForceSubmit, s["Modes_ForceSubmit"], s["Modes_ForceSubmitCaption"]);
            AddShortcutRow(ShortcutAction.TranslateSelectedText, s["Modes_TranslateSelectedText"], s["Modes_TranslateSelectedTextCaption"]);
            AddShortcutRow(ShortcutAction.TranslateInPlace, s["Modes_ReplaceWithTranslation"], s["Modes_ReplaceWithTranslationCaption"]);
            AddShortcutRow(ShortcutAction.SwapSelectionLayout, s["Modes_SwapLayout"], s["Modes_SwapLayoutCaption"]);

            // OPEN-QUESTION: placed after Swap layout and before Add a chapter (spec 10 section 1.3, unverified Mac order).
            AddShortcutRow(ShortcutAction.HistoryPalette, s["Modes_HistoryPalette"], s["Modes_HistoryPaletteCaption"]);

            // Ctrl+Alt+B works only while a meeting records (shortcuts.json activeOnlyWhile).
            AddShortcutRow(ShortcutAction.AddChapter, s["Modes_AddChapter"], null);

            AddPassThroughGroup();
        }
        finally
        {
            loading = false;
        }
    }

    // MARK: Grid

    /// <summary>Mode 150 | Engine 1.1 fr | second 1 fr | Shortcut 162 | expander 26, gap 10 (ModesGrid).</summary>
    private static Grid Columns()
    {
        var grid = new Grid { ColumnSpacing = Gap };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ModeColumn) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // Fixed: the press counts and the switch (about 176 epx) must fit at the 1000 px minimum window width.
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PressesColumn) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ShortcutColumn) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ExpanderSize) });
        return grid;
    }

    private static T At<T>(T element, int col, int span = 1)
        where T : FrameworkElement
    {
        Grid.SetColumn(element, col);
        Grid.SetColumnSpan(element, span);
        return element;
    }

    private static StackPanel Header(string first, string? engine, string? second, string shortcut, bool modeHeader)
    {
        var grid = Columns();
        TextBlock Caption(string text) => new() { Text = text, Style = Style("MetaTextStyle"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        grid.Children.Add(At(Caption(first), 0, modeHeader ? 1 : 2));
        if (engine is not null)
        {
            grid.Children.Add(At(Caption(engine), 1));
        }

        if (second is not null)
        {
            grid.Children.Add(At(Caption(second), 2));
        }

        grid.Children.Add(At(Caption(shortcut), 3));
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(grid);
        panel.Children.Add(Line());
        return panel;
    }

    // MARK: Mode rows (Dictation, Translation)

    private void AddModeRow(ShortcutAction action, string glyph, string title, string caption, FrameworkElement? second, Func<StackPanel>? options = null) // P6 S2: options
    {
        var grid = Columns();
        grid.Padding = new Thickness(0, 10, 0, 10);

        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top, MinHeight = 30 };
        var icon = new FontIcon { Glyph = glyph, FontSize = 16, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily"), VerticalAlignment = VerticalAlignment.Center };
        icon.Loaded += (_, _) => icon.Foreground = ThemeBrushes.Get(icon, "AccentBrush");
        name.Children.Add(icon);
        var titleText = Body(title, strong: true);
        titleText.FontSize = Res<double>("HeadlineFontSize");
        AutomationProperties.SetHeadingLevel(titleText, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        name.Children.Add(titleText);
        grid.Children.Add(At(name, 0));

        // OPEN-QUESTION: cloud only in v1 (OPEN-QUESTIONS Q3): the engine menu holds Diduny Cloud alone.
        // OPEN-QUESTION: Cancel and Keep audio moved here from General; in-place and swap take modifier pairs only
        // (the Mac also takes a chord for in-place); meeting, history and chapter keys have no rows until P3.
        var engine = new StackPanel { Spacing = 3 };
        engine.Children.Add(PickerField(null, s["Modes_EngineCloud"], CloudMenu(), s["Modes_HeaderEngine"] + ", " + title));
        engine.Children.Add(Meta(caption, wrap: false));
        grid.Children.Add(At(engine, 1));

        if (second is not null)
        {
            second.VerticalAlignment = VerticalAlignment.Top;
            grid.Children.Add(At(second, 2));
        }

        grid.Children.Add(At(KeysField(action, title), 3));

        var isOpen = expanded.Contains(action);
        var expander = new Button
        {
            Content = new FontIcon { Glyph = isOpen ? "" : "", FontSize = 10, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily") },
            Width = ExpanderSize,
            Height = ExpanderSize,
            Padding = new Thickness(0),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
        };
        AutomationProperties.SetName(expander, s.Format("Modes_Options", title));
        AutomationProperties.SetAutomationId(expander, "modes." + action.Id() + ".expand");
        expander.Click += (_, _) =>
        {
            if (!expanded.Remove(action))
            {
                expanded.Add(action);
            }

            Build();
        };
        grid.Children.Add(At(expander, 4));

        column.Children.Add(grid);
        column.Children.Add(Warning(action.Id()));
        if (isOpen)
        {
            column.Children.Add(options?.Invoke() ?? ModeOptions(action)); // P6 S2
        }

        column.Children.Add(Line());
    }

    private MenuFlyout CloudMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem(s["Modes_EngineCloud"], chosen: true, () => { }));
        return menu;
    }

    /// <summary>"Into": the target of voice translation, Your languages first (DictationTranslationTargetLanguage).</summary>
    private Button IntoField()
    {
        var current = Settings.EffectiveDictationTranslationTargetLanguage;
        var menu = new MenuFlyout();
        var yours = Settings.YourLanguages.Where(c => SupportedLanguage.NormalizedCode(c) == c).ToList();
        foreach (var code in yours)
        {
            menu.Items.Add(MenuItem(ShortcutText.Language(s, code), code == current, () => Settings.DictationTranslationTargetLanguage = code));
        }

        var others = SupportedLanguage.CloudLanguageCodes.Except(yours).OrderBy(c => ShortcutText.Language(s, c), StringComparer.CurrentCulture).ToList();
        if (yours.Count > 0 && others.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        foreach (var code in others)
        {
            menu.Items.Add(MenuItem(ShortcutText.Language(s, code), code == current, () => Settings.DictationTranslationTargetLanguage = code));
        }

        var field = PickerField(s["Modes_Into"], ShortcutText.Language(s, current), menu, s["Modes_Into"]);
        AutomationProperties.SetAutomationId(field, "modes.dictationTranslation.into");
        return field;
    }

    // P6 S1 (spec 11 section 1.2): one Modes › Meeting engine row. The pick writes sttJobDefault.meeting.<segment>
    // (ModeDefaults). One engine, or no engine services: a static field. ElevenLabs needs the own key.
    private SettingsRow MeetingEngineRow(MeetingSegment segment, string title, string caption, string automationId, IReadOnlyList<(string? Header, string[] Engines)> groups)
    {
        var row = new SettingsRow { Title = title, Caption = caption };
        var modes = services.Engines?.Modes;
        var current = modes?.Selection(segment).ProviderId ?? ModeDefaults.NewInstallEngine(segment);
        var count = groups.Sum(g => g.Engines.Length);
        MenuFlyout? menu = null;
        if (modes is not null && count > 1)
        {
            menu = new MenuFlyout();
            foreach (var (header, engines) in groups)
            {
                if (header is not null)
                {
                    if (menu.Items.Count > 0)
                    {
                        menu.Items.Add(new MenuFlyoutSeparator());
                    }

                    menu.Items.Add(new MenuFlyoutItem { Text = header, IsEnabled = false });
                }

                foreach (var engine in engines)
                {
                    var item = MenuItem(MeetingEngineName(engine), engine == current, () =>
                    {
                        if (!loading)
                        {
                            modes.SetSelection(new JobProviderSelection(engine), segment);
                        }
                    });
                    item.IsEnabled = engine != MeetingEngineIds.ElevenLabs || services.Engines!.Keys.HasKey(MeetingEngineIds.ElevenLabs) || engine == current;
                    menu.Items.Add(item);
                }
            }
        }

        var field = PickerField(null, MeetingEngineName(current), menu, title);
        field.Width = 200;
        AutomationProperties.SetAutomationId(field, automationId);
        row.Controls.Add(field);
        return row;
    }

    /// <summary>Engine names are not localized (spec 10 section 10.2); they live in Strings as UI text.</summary>
    private string MeetingEngineName(string engine) => s[engine switch
    {
        MeetingEngineIds.ElevenLabs => "Live_EngineElevenLabs",
        MeetingEngineIds.Whisper => "Live_EngineWhisper",
        MeetingEngineIds.Parakeet => "Live_EngineParakeet",
        _ => "Panel_EngineDidunyCloud",
    }];

    /// <summary>The options under an open mode row (ModeExpander), indented 160.</summary>
    private StackPanel ModeOptions(ShortcutAction action)
    {
        var panel = new StackPanel { Margin = new Thickness(DetailIndent, 0, 0, 10) };
        if (action == ShortcutAction.Meeting)
        {
            // Port of: ModeExpanders, meeting (Modes/ModeExpanders.swift). P6 S1 (spec 11 section 1.2): Local engine,
            // Engine in Cloud, Transcript for Record only, then Suggest recording (P6 S3) and Stop after silence.
            // Parakeet stays hidden (OPEN-QUESTION Q20), so Local offers Whisper alone and shows a static field.
            panel.Children.Add(MeetingEngineRow(MeetingSegment.ThisPc, s["MeetingEngine_ModesLocal"], s["MeetingEngine_ModesLocalCaption"],
                "modes.meeting.engine.localLive", [(null, [MeetingEngineIds.Whisper])]));
            panel.Children.Add(MeetingEngineRow(MeetingSegment.Cloud, s["Modes_EngineInCloud"], s["Modes_EngineInCloudCaption"],
                "modes.meeting.engine.cloudLive", [(null, [MeetingEngineIds.DidunyCloud, MeetingEngineIds.ElevenLabs])]));
            panel.Children.Add(MeetingEngineRow(MeetingSegment.RecordOnly, s["MeetingEngine_ModesRecordOnly"], s["MeetingEngine_ModesRecordOnlyCaption"],
                "modes.meeting.engine.recordOnly",
                [(s["MeetingEngine_ModesGroupPc"], [MeetingEngineIds.Whisper]), (s["MeetingEngine_ModesGroupCloud"], [MeetingEngineIds.DidunyCloud, MeetingEngineIds.ElevenLabs])]));
            panel.Children.Add(Meetings.SuggestRecordingRow.Create(services, () => loading)); // P6 S3
            panel.Children.Add(MeetingsPage.SilenceRow(services, () => loading, last: true));
            return panel;
        }

        var key = action == ShortcutAction.Dictation ? Settings.PushToTalkKey : Settings.TranslationPushToTalkKey;
        var toggleOn = action == ShortcutAction.Dictation ? Settings.PushToTalkToggleEnabled : Settings.TranslationPushToTalkToggleEnabled;

        var taps = new SegmentedControl();
        taps.SetItems(s["Modes_TapToStartStop"], [s["Modes_Off"], s.Format("Modes_PressCount", 2), s.Format("Modes_PressCount", 3)]);
        taps.SelectedIndex = toggleOn ? Settings.ShortcutPressCount(action) - 1 : 0;
        taps.SelectionChanged += index =>
        {
            if (loading)
            {
                return;
            }

            if (action == ShortcutAction.Dictation)
            {
                Settings.PushToTalkToggleEnabled = index > 0;
            }
            else
            {
                Settings.TranslationPushToTalkToggleEnabled = index > 0;
            }

            if (index > 0)
            {
                Settings.SetShortcutPressCount(action, index + 1);
            }
        };
        var tapsRow = new SettingsRow { Title = s["Modes_TapToStartStop"] };
        tapsRow.Controls.Add(taps);
        panel.Children.Add(tapsRow);

        if (action != ShortcutAction.Dictation)
        {
            AddModeShortcutRows(panel, action);
            return panel;
        }

        // A Shift key never holds on Windows (Filter Keys); the switch then reads off and is disabled.
        var holdAllowed = ShortcutRules.HoldAllowed(key);
        var hold = Switch(s["Modes_HoldToRecord"], on => Settings.PushToTalkHoldEnabled = on, () => loading);
        hold.IsOn = holdAllowed && Settings.PushToTalkHoldEnabled;
        hold.IsEnabled = holdAllowed;
        var holdRow = new SettingsRow { Title = s["Modes_HoldToRecord"], Caption = holdAllowed ? null : s["Modes_HoldShiftCaption"] };
        holdRow.Controls.Add(hold);
        panel.Children.Add(holdRow);

        var delay = Settings.PushToTalkHoldStartDelaySeconds;
        var value = new TextBlock { Text = s.Format("Modes_HoldForValue", delay), Style = Style("MetaTextStyle"), Width = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider { Minimum = 0.5, Maximum = 2.0, StepFrequency = 0.1, Width = 140, Value = delay, IsEnabled = hold.IsOn, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, s["Modes_HoldFor"]);
        slider.ValueChanged += (_, e) =>
        {
            value.Text = s.Format("Modes_HoldForValue", e.NewValue);
            if (!loading)
            {
                Settings.PushToTalkHoldStartDelaySeconds = Math.Round(e.NewValue, 1);
            }
        };
        var holdForRow = new SettingsRow { Title = s["Modes_HoldFor"], Caption = s["Modes_HoldForCaption"] };
        holdForRow.Controls.Add(slider);
        holdForRow.Controls.Add(value);
        panel.Children.Add(holdForRow);
        AddModeShortcutRows(panel, action);
        return panel;
    }

    /// <summary>
    /// Port of: ModeExpander.pushToTalkRows (Additional shortcut, Stop, paste and send) and silenceRow
    /// (Diduny/Features/Settings/Modes/ModeExpanders.swift) for Dictation and Translation.
    /// </summary>
    private void AddModeShortcutRows(StackPanel panel, ShortcutAction action)
    {
        // OPEN-QUESTION Q28: the row shows, empty by default (v4 gives no dictation chord).
        var additional = action == ShortcutAction.Dictation ? ShortcutAction.ToggleRecording : ShortcutAction.ToggleTranslation;
        var additionalRow = new SettingsRow { Title = s["Modes_AdditionalShortcut"] };
        additionalRow.Controls.Add(KeysField(additional, s["Modes_AdditionalShortcut"]));
        if (Settings.ShortcutKeysFor(additional) is not null)
        {
            var clear = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 11, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily") }, Style = Style("ChipButtonStyle") };
            AutomationProperties.SetName(clear, s.Format("Modes_ClearShortcut", s["Modes_AdditionalShortcut"]));
            clear.Click += (_, _) => Settings.ClearShortcutKeys(additional);
            additionalRow.Controls.Add(clear);
        }

        panel.Children.Add(additionalRow);
        panel.Children.Add(OptionWarning(additional.Id()));

        // The same stored keys as the "Stop, paste and send" row of the other shortcuts.
        var slot = action.Id() + ".forceSubmit";
        var sendRow = new SettingsRow { Title = s["Modes_ForceSubmit"], Caption = s["Modes_ForceSubmitCaption"] };
        var send = KeysField(ShortcutAction.ForceSubmit, s["Modes_ForceSubmit"], slot);
        send.IsEnabled = Settings.IsShortcutEnabled(ShortcutAction.ForceSubmit);
        sendRow.Controls.Add(send);
        panel.Children.Add(sendRow);
        panel.Children.Add(OptionWarning(slot));

        panel.Children.Add(SilenceRow(action == ShortcutAction.VoiceTranslation));
    }

    private TextBlock OptionWarning(string key)
    {
        var warning = Warning(key);
        warning.Margin = new Thickness(0, 0, 0, 8);
        return warning;
    }

    /// <summary>"Stop after silence": a switch and 3 / 5 / 10 s (plus a stored value), the seconds disabled while off.
    /// Translation without its own value shows the dictation value (SettingsStore.TranslationSilenceAutoStop*).</summary>
    private SettingsRow SilenceRow(bool translation)
    {
        var title = s["Modes_StopAfterSilence"];
        var enabled = translation ? Settings.TranslationSilenceAutoStopEnabled : Settings.DictationSilenceAutoStopEnabled;
        var stored = translation ? Settings.TranslationSilenceAutoStopSeconds : Settings.DictationSilenceAutoStopSeconds;
        var row = new SettingsRow { Title = title, ShowsHairline = false };
        var toggle = Switch(
            title,
            on =>
            {
                if (translation)
                {
                    Settings.TranslationSilenceAutoStopEnabled = on;
                }
                else
                {
                    Settings.DictationSilenceAutoStopEnabled = on;
                }
            },
            () => loading);
        toggle.IsOn = enabled;
        var mode = translation ? "dictationTranslation" : "dictation";
        AutomationProperties.SetAutomationId(toggle, "modes." + mode + ".silence");
        var options = SilenceAutoStopOptions.Dictation(stored);
        var seconds = new ComboBox { IsEnabled = enabled, VerticalAlignment = VerticalAlignment.Center, MinWidth = 90 };
        foreach (var option in options)
        {
            seconds.Items.Add(s.Format("Modes_SilenceSeconds", (int)option));
        }

        seconds.SelectedIndex = options.ToList().IndexOf(stored);
        AutomationProperties.SetName(seconds, title);
        AutomationProperties.SetAutomationId(seconds, "modes." + mode + ".silenceSeconds");
        seconds.SelectionChanged += (_, _) =>
        {
            if (loading || seconds.SelectedIndex < 0)
            {
                return;
            }

            if (translation)
            {
                Settings.TranslationSilenceAutoStopSeconds = options[seconds.SelectedIndex];
            }
            else
            {
                Settings.DictationSilenceAutoStopSeconds = options[seconds.SelectedIndex];
            }
        };
        row.Controls.Add(toggle);
        row.Controls.Add(seconds);
        return row;
    }

    /// <summary>Port of: the signed-out notice of ModesSettingsView: the text and "Sign in" (opens Account).</summary>
    private Border SignedOutNotice()
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = Body(s["Modes_SignedOutNotice"]);
        text.TextWrapping = TextWrapping.Wrap;
        grid.Children.Add(text);
        var signIn = new Button { Content = s["Modes_SignIn"], Style = Style("ChipButtonStyle"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(signIn, "modes.signIn");
        signIn.Click += (_, _) => OpenAccountRequested?.Invoke();
        Grid.SetColumn(signIn, 1);
        grid.Children.Add(signIn);
        var card = new Border
        {
            Child = grid,
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = Res<CornerRadius>("CardRadius"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 16),
        };
        void Restyle()
        {
            card.Background = ThemeBrushes.Get(card, "TintBrush");
            card.BorderBrush = ThemeBrushes.Get(card, "TintBorderBrush");
        }

        card.Loaded += (_, _) => Restyle();
        card.ActualThemeChanged += (_, _) => Restyle();
        return card;
    }

    // MARK: Other shortcuts

    private void AddShortcutRow(ShortcutAction action, string title, string? caption)
    {
        var grid = Columns();
        grid.Padding = new Thickness(0, 10, 0, 10);
        grid.MinHeight = 30;

        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, Style = Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap });
        if (caption is not null)
        {
            text.Children.Add(Meta(caption));
        }

        grid.Children.Add(At(text, 0, 2));

        var on = Settings.IsShortcutEnabled(action);
        var counts = ShortcutRules.PressCounts(action);
        var presses = new SegmentedControl { VerticalAlignment = VerticalAlignment.Center };
        // 1x is shown but not offered for a modifier-only gesture (ShortcutPressCountPicker disabledCounts).
        presses.SetItems(s["Modes_HeaderPresses"] + ", " + title, [.. Enumerable.Range(1, 3).Select(n => s.Format("Modes_PressCount", n))]);
        presses.SelectedIndex = Settings.ShortcutPressCount(action) - 1;
        presses.SelectionChanged += index =>
        {
            if (loading)
            {
                return;
            }

            if (counts.Contains(index + 1))
            {
                Settings.SetShortcutPressCount(action, index + 1);
            }
            else
            {
                presses.SelectedIndex = Settings.ShortcutPressCount(action) - 1;
            }
        };
        presses.IsHitTestVisible = on;
        presses.Opacity = on ? 1 : 0.45;
        var toggle = Switch(title, value => Settings.SetShortcutEnabled(action, value), () => loading);
        toggle.IsOn = on;
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        controls.Children.Add(presses);
        controls.Children.Add(toggle);
        grid.Children.Add(At(controls, 2));

        var field = KeysField(action, title);
        // Off keeps the keys: the field is dimmed and does not record (spec 05 section 2.5).
        field.IsEnabled = on;
        field.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(At(field, 3));

        column.Children.Add(grid);
        column.Children.Add(Warning(action.Id()));
        column.Children.Add(Line());
    }

    private void AddKeepAudioRow()
    {
        var grid = Columns();
        grid.Padding = new Thickness(0, 10, 0, 10);
        grid.Children.Add(At(new TextBlock { Text = s["Modes_KeepAudio"], Style = Style("BodyTextStyle"), VerticalAlignment = VerticalAlignment.Center }, 0, 2));
        var toggle = Switch(s["Modes_KeepAudio"], on => Settings.EscapeCancelSaveAudio = on, () => loading);
        toggle.IsOn = Settings.EscapeCancelSaveAudio;
        grid.Children.Add(At(toggle, 2));
        column.Children.Add(grid);
        column.Children.Add(Line());
    }

    // MARK: Recorder

    private ShortcutField KeysField(ShortcutAction action, string title, string? slot = null)
    {
        var key = slot ?? action.Id();
        var field = new ShortcutField();
        field.SetTexts(ShortcutText.Keys(s, Settings.ShortcutKeysFor(action)), s["Shortcut_PressKeys"], s.Format("Shortcut_Field", title));
        AutomationProperties.SetAutomationId(field, "shortcuts." + key + ".keys");
        field.RecordRequested += () => StartRecording(key);
        field.CancelRequested += CancelRecording;
        var warning = new TextBlock { Style = Style("MetaTextStyle"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(DetailIndent, 0, 0, 8) };
        warning.Loaded += (_, _) => warning.Foreground = ThemeBrushes.Get(warning, "AccentTextBrush");
        AutomationProperties.SetLiveSetting(warning, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        fields[key] = (field, warning, action);
        return field;
    }

    private TextBlock Warning(string key) => fields[key].Warning;

    private void StartRecording(string key)
    {
        CancelRecording();
        var (field, warning, action) = fields[key];
        recording = key;
        field.IsRecording = true;
        warning.Visibility = Visibility.Collapsed;
        services.ShortcutRecorder.Begin(action.Kind(), output => OnCaptured(key, output));
    }

    private void CancelRecording()
    {
        if (recording is not { } key)
        {
            return;
        }

        services.ShortcutRecorder.Cancel();
        Finish(key);
    }

    private void Finish(string key)
    {
        recording = null;
        if (fields.TryGetValue(key, out var entry))
        {
            entry.Field.IsRecording = false;
        }
    }

    private void OnCaptured(string key, CaptureOutput output)
    {
        if (recording != key || !fields.TryGetValue(key, out var entry))
        {
            return;
        }

        var action = entry.Action;

        string? message = null;
        switch (output)
        {
            case CaptureOutput.Reject reject:
                Show(entry.Warning, s[reject.Reason == CaptureRejection.ModifiersOnly ? "Shortcut_ModifiersOnly" : "Shortcut_NeedsModifier"]);
                return;
            case CaptureOutput.Commit commit:
                var result = Settings.TrySetShortcutKeys(action, commit.Keys);
                message = result.Status switch
                {
                    ShortcutSaveStatus.Duplicate => s.Format("Shortcut_Duplicate", ShortcutText.Action(s, result.Other!.Value)),
                    ShortcutSaveStatus.SystemShortcut => s["Shortcut_System"],
                    _ => null,
                };
                Core.Logging.Log.App.Info($"shortcut recorded action={action.Id()} result={result.Status}");
                break;
        }

        Finish(key);
        if (message is not null)
        {
            Show(entry.Warning, message);
        }
        else
        {
            Build();
        }
    }

    private static void Show(TextBlock warning, string text)
    {
        warning.Text = text;
        warning.Visibility = Visibility.Visible;
    }

    // MARK: Pass-through apps

    private void AddPassThroughGroup()
    {
        var heading = GroupHeading(s["Modes_PassThroughTitle"]);
        heading.Margin = new Thickness(0, 22, 0, 4);
        column.Children.Add(heading);
        column.Children.Add(Meta(s["Modes_PassThroughCaption"]));

        var apps = Settings.ShortcutPassThroughApps;
        if (apps.Count == 0)
        {
            var empty = Meta(s["Modes_PassThroughEmpty"]);
            empty.Margin = new Thickness(0, 9, 0, 9);
            column.Children.Add(empty);
        }

        foreach (var app in apps)
        {
            var row = new Grid { Padding = new Thickness(0, 6, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Body(app));
            var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 11, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily") }, Style = Style("ChipButtonStyle") };
            AutomationProperties.SetName(remove, s.Format("Modes_RemoveApp", app));
            remove.Click += (_, _) => Settings.ShortcutPassThroughApps = [.. Settings.ShortcutPassThroughApps.Where(a => a != app)];
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            column.Children.Add(row);
            column.Children.Add(Line());
        }

        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var taken = Settings.ShortcutPassThroughApps;
            var running = services.RunningApps().Except(taken).ToList();
            if (running.Count == 0)
            {
                menu.Items.Add(new MenuFlyoutItem { Text = s["Modes_NoRunningApps"], IsEnabled = false });
            }

            foreach (var app in running)
            {
                var item = new MenuFlyoutItem { Text = app };
                item.Click += (_, _) => Settings.ShortcutPassThroughApps = [.. Settings.ShortcutPassThroughApps, app];
                menu.Items.Add(item);
            }
        };
        var add = new Button { Content = s["Modes_AddApp"], Style = Style("ChipButtonStyle"), Flyout = menu, Margin = new Thickness(0, 9, 0, 9) };
        AutomationProperties.SetAutomationId(add, "shortcuts.passThrough.add");
        column.Children.Add(add);
    }
}
