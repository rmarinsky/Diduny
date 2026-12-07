using System.Globalization;
using Diduny.Win.Core.Shortcuts;
using Diduny.Win.Core.Typing.Pages;
using Diduny.Win.Main;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;
using TypingSensitivity = Diduny.Win.Core.Typing.Papuga.AutoFixSensitivityPreset;

namespace Diduny.Win.Typing;

// Port of: TypingSettingsView, TypingSettingsModel, TypingShortcutRows, TypingAppsPopup
// (Diduny/Features/Settings/Typing/). Spec 13 section 14. Sidebar "Mistyping", title "Layout fixes".
/// <summary>
/// Settings > Mistyping: the typing engine's switches, the apps where fixes are off, the layout shortcuts, vocabulary
/// learning and the typing speed with its Typing test sub-page. Every change is written at once; the engine host
/// follows the settings. Windows: no Accessibility row (0.2); the start-failed and administrator lines instead.
/// </summary>
public sealed partial class MistypingPage : UserControl
{
    private readonly TypingPageServices services;
    private readonly Localizer s;
    private readonly DispatcherQueue dispatcher;
    private TypingTestView? test;
    private ShortcutField? undoField;
    private TextBlock? undoWarning;
    private bool recordingUndo;
    private bool loading;

    public MistypingPage(TypingPageServices services)
    {
        this.services = services;
        s = services.Main.Strings;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        AutomationProperties.SetName(this, s["Typing_Title"]);
        services.Engine.Changed += () => dispatcher.TryEnqueue(() =>
        {
            if (test is null)
            {
                Build();
            }
        });
        Loaded += (_, _) =>
        {
            if (test is null)
            {
                Build();
            }
        };
        Unloaded += (_, _) => CancelUndoRecording();
        Build();
    }

    /// <summary>"Open Vocabulary" was clicked.</summary>
    public event Action? OpenVocabularyRequested;

    private TypingPageSettings Settings => services.Typing;

    /// <summary>Shows the Typing test sub-page (true) or the settings (false).</summary>
    public void ShowTest(bool show)
    {
        test = show ? new TypingTestView(services, () => ShowTest(false)) : null;
        if (test is null)
        {
            Build();
        }
        else
        {
            Content = test;
        }
    }

    private void Build()
    {
        CancelUndoRecording();
        loading = true;
        try
        {
            var (root, column) = Page(s["Typing_Title"], s["Typing_Subtitle"], "section.typing");
            StatusRows(column);
            FixRows(column);

            column.Children.Add(GroupHeading(s["Typing_AppsGroup"]));
            column.Children.Add(AppsRow());

            column.Children.Add(GroupHeading(s["Typing_ShortcutsGroup"]));
            column.Children.Add(ConvertRow());
            column.Children.Add(UndoRow());

            column.Children.Add(GroupHeading(s["Typing_VocabularyGroup"]));
            column.Children.Add(LearnRow());
            column.Children.Add(WordsRow());

            column.Children.Add(GroupHeading(s["Typing_SpeedGroup"]));
            column.Children.Add(SpeedRow());
            Content = root;
        }
        finally
        {
            loading = false;
        }
    }

    // MARK: Status

    private void StatusRows(StackPanel column)
    {
        if (services.Engine.State == TypingEngineState.StartFailed && Settings.Enabled)
        {
            var row = new SettingsRow { Title = s["Typing_StartFailed"] };
            var retry = new Button { Content = s["Typing_TryAgain"], Style = Style("ChipButtonStyle") };
            AutomationProperties.SetAutomationId(retry, "typing.startFailed.tryAgain");
            retry.Click += (_, _) => services.Engine.TryAgain();
            row.Controls.Add(retry);
            AutomationProperties.SetAutomationId(row, "typing.status.startFailed");
            column.Children.Add(row);
        }

        if (services.Engine.ElevatedAppInFront)
        {
            var row = new SettingsRow { Title = s["Typing_Elevated"] };
            AutomationProperties.SetAutomationId(row, "typing.status.elevated");
            column.Children.Add(row);
        }
    }

    // MARK: Fixes

    private void FixRows(StackPanel column)
    {
        var enabledRow = new SettingsRow { Title = s["Typing_Enabled"] };
        var enabled = Switch(s["Typing_Enabled"], on =>
        {
            Settings.Enabled = on;
            Build();
        }, () => loading);
        enabled.IsOn = Settings.Enabled;
        AutomationProperties.SetAutomationId(enabled, "typing.enabled");
        enabledRow.Controls.Add(enabled);
        column.Children.Add(enabledRow);

        var optionsDisabled = !Settings.Enabled;
        var sensitivityRow = new SettingsRow { Title = s["Typing_Sensitivity"], Caption = s["Typing_SensitivityCaption"] };
        var sensitivity = new SegmentedControl();
        sensitivity.SetItems(s["Typing_Sensitivity"], [s["Typing_Careful"], s["Typing_Balanced"], s["Typing_MoreHints"]]);
        sensitivity.SelectedIndex = (int)Settings.Sensitivity;
        sensitivity.SelectionChanged += index => Settings.Sensitivity = (TypingSensitivity)index;
        AutomationProperties.SetAutomationId(sensitivity, "typing.sensitivity");
        sensitivityRow.Controls.Add(sensitivity);

        var switchRow = new SettingsRow { Title = s["Typing_SwitchLayout"] };
        var switchLayout = Switch(s["Typing_SwitchLayout"], on => Settings.SwitchLayoutAfterFix = on, () => loading);
        switchLayout.IsOn = Settings.SwitchLayoutAfterFix;
        AutomationProperties.SetAutomationId(switchLayout, "typing.switchLayoutAfterFix");
        switchRow.Controls.Add(switchLayout);

        var undoRow = new SettingsRow { Title = s["Typing_UndoHint"] };
        var undoHint = Switch(s["Typing_UndoHint"], on => Settings.UndoHintEnabled = on, () => loading);
        undoHint.IsOn = Settings.UndoHintEnabled;
        AutomationProperties.SetAutomationId(undoHint, "typing.undoHintEnabled");
        undoRow.Controls.Add(undoHint);

        foreach (var row in new[] { sensitivityRow, switchRow, undoRow })
        {
            // The row labels dim with their controls (Mac DS.Field.disabledOpacity).
            row.IsHitTestVisible = !optionsDisabled;
            row.Opacity = optionsDisabled ? 0.45 : 1;
            foreach (var control in row.Controls.OfType<Control>())
            {
                control.IsEnabled = !optionsDisabled;
            }

            column.Children.Add(row);
        }
    }

    // MARK: Apps

    private SettingsRow AppsRow()
    {
        var apps = services.RunningApps();
        var chosen = Settings.DisabledApps;
        string Name(string image) => apps.FirstOrDefault(a => a.ImageName == image)?.Name ?? image;
        var row = new SettingsRow
        {
            Title = s["Typing_Apps"],
            Caption = chosen.Count == 0 ? s["Typing_AppsEmpty"] : string.Join(", ", chosen.Select(Name)),
        };
        var change = new Button { Content = s["Typing_Change"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(change, "typing.apps.change");
        change.Flyout = TypingAppsFlyout.Create(s, () => (Settings.DisabledApps, services.RunningApps()), Toggle, () => Build());
        row.Controls.Add(change);
        AutomationProperties.SetAutomationId(row, "typing.apps");
        return row;
    }

    /// <summary>Port of: TypingSettingsModel.toggleApp: a tick adds at the end, an untick removes; saved at once.</summary>
    private void Toggle(string image)
    {
        var chosen = Settings.DisabledApps.ToList();
        if (!chosen.Remove(image))
        {
            chosen.Add(image);
        }

        Settings.DisabledApps = chosen;
    }

    // MARK: Shortcuts

    private SettingsRow ConvertRow()
    {
        // Windows has only Ctrl+Shift (DECISIONS v4): no "Keys to convert" menu; the caption names the pair [Win text].
        var row = new SettingsRow { Title = s["Typing_Convert"], Caption = s["Typing_ConvertCaption"] };
        var counts = new SegmentedControl();
        counts.SetItems(s["Typing_Convert"], ["1×", "2×", "3×"]);
        counts.SelectedIndex = Settings.ConvertPressCount - 1;
        counts.SelectionChanged += index =>
        {
            if (index == 0)
            {
                // 1× is off for a modifier pair.
                counts.SelectedIndex = Settings.ConvertPressCount - 1;
                return;
            }

            Settings.ConvertPressCount = index + 1;
        };
        counts.IsHitTestVisible = Settings.ConvertEnabled;
        counts.Opacity = Settings.ConvertEnabled ? 1 : 0.45;
        counts.Loaded += (_, _) =>
        {
            if (counts.Children is [StackPanel { Children: [RadioButton one, ..] }])
            {
                one.IsEnabled = false;
                one.Opacity = 0.45;
            }
        };
        AutomationProperties.SetAutomationId(counts, "shortcuts.convertLayout.pressCount");
        row.Controls.Add(counts);
        var enabled = Switch(s["Typing_Convert"], on =>
        {
            Settings.ConvertEnabled = on;
            Build();
        }, () => loading);
        enabled.IsOn = Settings.ConvertEnabled;
        AutomationProperties.SetAutomationId(enabled, "shortcuts.convertLayout.enabled");
        row.Controls.Add(enabled);
        return row;
    }

    private StackPanel UndoRow()
    {
        var isOn = Settings.UndoHotkeyEnabled;
        var row = new SettingsRow { Title = s["Typing_UndoShortcut"], Caption = s["Typing_UndoShortcutCaption"], ShowsHairline = false };
        var field = new ShortcutField { IsEnabled = isOn };
        var keys = ShortcutKeys.Parse(Settings.UndoShortcutKeys);
        field.SetTexts(keys is null ? string.Empty : ShortcutText.Keys(s, keys), s["Shortcut_PressKeys"], s.Format("Shortcut_Field", s["Typing_UndoShortcut"]));
        field.MinWidth = 58;
        AutomationProperties.SetAutomationId(field, "shortcuts.undoLayoutFix.keys");
        field.RecordRequested += StartUndoRecording;
        field.CancelRequested += CancelUndoRecording;
        row.Controls.Add(field);
        var enabled = Switch(s["Typing_UndoShortcut"], on =>
        {
            Settings.UndoHotkeyEnabled = on;
            Build();
        }, () => loading);
        enabled.IsOn = isOn;
        AutomationProperties.SetAutomationId(enabled, "shortcuts.undoLayoutFix.enabled");
        row.Controls.Add(enabled);

        undoField = field;
        undoWarning = new TextBlock { Style = Style("MetaTextStyle"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
        undoWarning.Loaded += (_, _) => undoWarning.Foreground = ThemeBrushes.Get(undoWarning, "AccentTextBrush");
        AutomationProperties.SetLiveSetting(undoWarning, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var panel = new StackPanel();
        panel.Children.Add(row);
        panel.Children.Add(undoWarning);
        return panel;
    }

    private void StartUndoRecording()
    {
        CancelUndoRecording();
        if (undoField is null)
        {
            return;
        }

        recordingUndo = true;
        undoField.IsRecording = true;
        undoWarning!.Visibility = Visibility.Collapsed;
        services.Main.ShortcutRecorder.Begin(ShortcutKind.KeyChord, OnUndoCaptured);
    }

    private void CancelUndoRecording()
    {
        if (!recordingUndo)
        {
            return;
        }

        recordingUndo = false;
        services.Main.ShortcutRecorder.Cancel();
        if (undoField is not null)
        {
            undoField.IsRecording = false;
        }
    }

    // INTEGRATION (P8): ShortcutAction has no UndoLayoutFix yet; the keys are stored as "undoLayoutFixShortcutKeys" and
    // checked here against the system shortcuts and the other actions, as TrySetShortcutKeys does.
    private void OnUndoCaptured(CaptureOutput output)
    {
        if (!recordingUndo || undoWarning is null)
        {
            return;
        }

        switch (output)
        {
            case CaptureOutput.Reject reject:
                ShowWarning(s[reject.Reason == CaptureRejection.ModifiersOnly ? "Shortcut_ModifiersOnly" : "Shortcut_NeedsModifier"]);
                return;
            case CaptureOutput.Commit commit:
                recordingUndo = false;
                if (ShortcutRules.IsSystemShortcut(commit.Keys))
                {
                    undoField!.IsRecording = false;
                    ShowWarning(s["Shortcut_System"]);
                    return;
                }

                if (services.Main.Settings.AllShortcutKeys().FirstOrDefault(p => Equals(p.Value, commit.Keys)) is { Value: not null } other)
                {
                    undoField!.IsRecording = false;
                    ShowWarning(s.Format("Shortcut_Duplicate", ShortcutText.Action(s, other.Key)));
                    return;
                }

                Settings.UndoShortcutKeys = commit.Keys.Serialize();
                Core.Logging.Log.App.Info($"shortcut recorded action=undoLayoutFix result=Saved");
                Build();
                return;
            default:
                CancelUndoRecording();
                return;
        }
    }

    private void ShowWarning(string message)
    {
        undoWarning!.Text = message;
        undoWarning.Visibility = Visibility.Visible;
    }

    // MARK: Vocabulary

    private SettingsRow LearnRow()
    {
        var row = new SettingsRow { Title = s["Typing_Learn"], Caption = s["Typing_LearnCaption"] };
        var learn = Switch(s["Typing_Learn"], on =>
        {
            Settings.LearnVocabulary = on;
            if (!on)
            {
                services.ClearTypedEvidence?.Invoke();
            }
        }, () => loading);
        learn.IsOn = Settings.LearnVocabulary;
        AutomationProperties.SetAutomationId(learn, "typing.learnVocabulary");
        row.Controls.Add(learn);
        return row;
    }

    private SettingsRow WordsRow()
    {
        var row = new SettingsRow { Title = s["Typing_Words"] };
        var terms = services.Main.Settings.SpeechVocabularyTerms.Count;
        var waiting = services.PendingVocabularyCount();
        row.Controls.Add(MetaValue(waiting == 0 ? s.Format("Typing_WordsCount", terms) : s.Format("Typing_WordsCountWaiting", terms, waiting)));
        var open = new Button { Content = s["Typing_OpenVocabulary"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(open, "typing.openVocabulary");
        open.Click += (_, _) => OpenVocabularyRequested?.Invoke();
        row.Controls.Add(open);
        return row;
    }

    // MARK: Typing speed

    private SettingsRow SpeedRow()
    {
        var row = new SettingsRow { Title = s["Typing_Speed"], Caption = s["Typing_SpeedCaption"], ShowsHairline = false };
        var value = MetaValue(s.Format("Typing_Wpm", Settings.TypingSpeedWordsPerMinute.ToString("0", CultureInfo.CurrentCulture)));
        AutomationProperties.SetAutomationId(value, "typing.typingSpeed");
        row.Controls.Add(value);
        var testButton = new Button { Content = s["Typing_TypingTest"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(testButton, "typing.typingTest");
        testButton.Click += (_, _) => ShowTest(true);
        row.Controls.Add(testButton);
        return row;
    }

    private static TextBlock MetaValue(string text)
    {
        var block = Meta(text, wrap: false);
        block.VerticalAlignment = VerticalAlignment.Center;
        return block;
    }
}
