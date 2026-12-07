using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Detection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Diduny.Win.EdgePanel;

// Port of: MeetingSuggestionView (Diduny/Features/EdgeCommandPanel/EdgeCommandMeetingSuggestionView.swift) and the
// prompt part of EdgeCommandPanelController (showMeetingSuggestion, dismissMeetingSuggestion). P6 S3.
/// <summary>
/// "Looks like a meeting started" in the edge panel (spec 04 section 5.3, spec 11 section 7.4). The host's
/// <see cref="CallPromptCoordinator"/> owns the suggestion; this part draws it and reports the clicks. No auto-hide,
/// no hover collapse. The panel never takes focus by itself: a click on the prompt's background (not a button)
/// activates it for Enter (Start recording) and Esc (Not now), and closing gives the foreground back.
/// </summary>
public sealed partial class EdgePanelController
{
    private const double PromptHeight = 229;

    private bool promptWired;
    private bool promptRendering;
    private nint promptSavedForeground;

    /// <summary>A segment click (applies to this meeting only).</summary>
    public event Action<MeetingSegment>? PromptSegmentPicked;

    /// <summary>An engine row of the prompt's Engine menu (this meeting only).</summary>
    public event Action<string>? PromptEnginePicked;

    /// <summary>Start recording or Enter.</summary>
    public event Action? PromptStartRequested;

    /// <summary>Not now, × or Esc.</summary>
    public event Action? PromptNotNowRequested;

    /// <summary>The "Keep suggesting" switch: writes <c>meetingSuggestionsEnabled</c> at once.</summary>
    public event Action<bool>? PromptKeepSuggestingChanged;

    /// <summary>The prompt shows now.</summary>
    public bool IsShowingMeetingPrompt => content == Content.Prompt;

    /// <summary>Shows the prompt or redraws it after a pick. Replaces home or the tab; the host never calls it while a
    /// recording runs.</summary>
    public void ShowMeetingPrompt(MeetingSuggestion suggestion, PromptEngineField field, bool keepSuggesting)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        ArgumentNullException.ThrowIfNull(field);
        WirePrompt();
        RenderPrompt(suggestion, field, keepSuggesting);
        if (content == Content.Prompt)
        {
            Place(Measure(PromptHeight));
            return;
        }

        if (minimized || content is Content.Live)
        {
            Log.Ui.Info($"edge panel prompt skipped content={content}");
            return;
        }

        var fromTab = content == Content.None;
        generation++;
        holdTimer.Stop();
        infoTimer.Stop();
        pointerTimer.Stop();
        content = Content.Prompt;
        PanelMotion.EndEntrance(view.Surface, view.EntranceLogo);
        Switch(view.Prompt);
        tab.Conceal();
        Place(Measure(PromptHeight));
        PanelMotion.Reset(view.Surface);
        if (fromTab)
        {
            motion.FadeTo(view.Surface, 1, 150);
        }

        motion.SlideIn(view.Prompt, tab.CurrentDock.Edge);
        Log.Ui.Info($"edge panel prompt shown");
    }

    /// <summary>Closes the prompt (Not now, Start, the call ended, a recording started). Gives the foreground back if
    /// the prompt took it for the keyboard.</summary>
    public void CloseMeetingPrompt()
    {
        if (content != Content.Prompt)
        {
            promptSavedForeground = 0;
            return;
        }

        RestorePromptForeground();
        Log.Ui.Info($"edge panel prompt closed");
        SetIdleCore(showTab: true);
    }

    private void RenderPrompt(MeetingSuggestion suggestion, PromptEngineField field, bool keepSuggesting)
    {
        promptRendering = true;
        try
        {
            void Paint(Button button, TextBlock text, MeetingSegment segment)
            {
                var selected = suggestion.SelectedSegment == segment;
                var enabled = suggestion.IsSelectable(segment);
                button.IsEnabled = enabled;
                button.Background = selected ? (Brush)ThemeResources.Get(view, "AccentFillBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                text.Foreground = (Brush)ThemeResources.Get(view, selected ? "OnAccentBrush" : enabled ? "TextBrush" : "SecondaryTextBrush");
                text.Opacity = enabled ? 1 : 0.6;
                AutomationProperties.SetName(button, text.Text);
            }

            Paint(view.PromptLocal, view.PromptLocalText, MeetingSegment.ThisPc);
            Paint(view.PromptCloud, view.PromptCloudText, MeetingSegment.Cloud);
            Paint(view.PromptRecordOnly, view.PromptRecordOnlyText, MeetingSegment.RecordOnly);

            view.PromptEngineLabel.Text = strings[suggestion.IsEngineAfterStop ? "Live_TranscriptAfterStop" : "Panel_Engine"];
            view.PromptEngineValue.Text = EngineName(field.Engine);
            var menu = !field.IsStatic;
            view.PromptEngineField.IsHitTestVisible = menu;
            view.PromptEngineField.IsTabStop = menu;
            view.PromptEngineField.Background = (Brush)ThemeResources.Get(view, menu ? "TintBrush" : "BoxBrush");
            view.PromptEngineValue.Foreground = (Brush)ThemeResources.Get(view, menu ? "AccentTextBrush" : "TextBrush");
            view.PromptEngineChevron.Visibility = menu ? Visibility.Visible : Visibility.Collapsed;
            view.PromptEngineField.Tag = field;
            AutomationProperties.SetName(view.PromptEngineField, view.PromptEngineLabel.Text);
            AutomationProperties.SetItemStatus(view.PromptEngineField, view.PromptEngineValue.Text);
            view.PromptKeepSwitch.IsOn = keepSuggesting;
        }
        finally
        {
            promptRendering = false;
        }
    }

    private void WirePrompt()
    {
        if (promptWired)
        {
            return;
        }

        promptWired = true;
        view.PromptTitle.Text = strings["Prompt_Title"];
        view.PromptStatus.Text = strings["Prompt_Status"];
        view.PromptLocalText.Text = strings["Live_SegmentLocal"];
        view.PromptCloudText.Text = strings["Live_SegmentCloud"];
        view.PromptRecordOnlyText.Text = strings["Live_SegmentRecordOnly"];
        view.PromptKeepText.Text = strings["Prompt_KeepSuggesting"];
        view.PromptNotNowLabel.Text = strings["Prompt_NotNow"];
        view.PromptStartLabel.Text = strings["Prompt_Start"];
        AutomationProperties.SetName(view.Prompt, strings["Prompt_Name"]);
        AutomationProperties.SetName(view.PromptKeepSwitch, strings["Prompt_KeepSuggesting"]);
        AutomationProperties.SetName(view.PromptNotNow, strings["Prompt_NotNow"]);
        AutomationProperties.SetName(view.PromptStart, strings["Prompt_Start"]);
        AutomationProperties.SetName(view.PromptClose, strings["Panel_Close"]);
        foreach (var button in new Button[] { view.PromptNotNow, view.PromptStart, view.PromptEngineField })
        {
            motion.AttachPress(button);
        }

        view.PromptClose.Click += (_, _) => PromptNotNowRequested?.Invoke();
        view.PromptNotNow.Click += (_, _) => PromptNotNowRequested?.Invoke();
        view.PromptStart.Click += (_, _) => PromptStartRequested?.Invoke();
        view.PromptLocal.Click += (_, _) => PromptSegmentPicked?.Invoke(MeetingSegment.ThisPc);
        view.PromptCloud.Click += (_, _) => PromptSegmentPicked?.Invoke(MeetingSegment.Cloud);
        view.PromptRecordOnly.Click += (_, _) => PromptSegmentPicked?.Invoke(MeetingSegment.RecordOnly);
        view.PromptEngineField.Click += (_, _) =>
        {
            if (view.PromptEngineField.Tag is PromptEngineField { IsStatic: false } field)
            {
                PromptEngineMenu(field).ShowAt(view.PromptEngineField);
            }
        };
        view.PromptKeepSwitch.Toggled += (_, _) =>
        {
            if (!promptRendering)
            {
                PromptKeepSuggestingChanged?.Invoke(view.PromptKeepSwitch.IsOn);
            }
        };

        // Keyboard activation (spec 04 section 7): only a click on the background, never a button click.
        view.Prompt.PointerPressed += (_, _) => ActivatePromptForKeyboard();
        view.Prompt.PreviewKeyDown += OnPromptKey;
    }

    private MenuFlyout PromptEngineMenu(PromptEngineField field)
    {
        var menu = new MenuFlyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = false,
        };
        var grouped = field.Rows.Select(r => r.IsLocalGroup).Distinct().Count() > 1;
        bool? group = null;
        foreach (var row in field.Rows)
        {
            if (grouped && group != row.IsLocalGroup)
            {
                if (group is not null)
                {
                    menu.Items.Add(new MenuFlyoutSeparator());
                }

                group = row.IsLocalGroup;
                menu.Items.Add(new MenuFlyoutItem { Text = strings[row.IsLocalGroup ? "Live_EngineGroupLocal" : "Live_EngineGroupCloud"], IsEnabled = false });
            }

            var item = new ToggleMenuFlyoutItem { Text = EngineName(row.Engine), IsChecked = row.Engine == field.Engine, IsEnabled = row.IsEnabled };
            var engine = row.Engine;
            item.Click += (_, _) => PromptEnginePicked?.Invoke(engine);
            menu.Items.Add(item);
        }

        return menu;
    }

    private void OnPromptKey(object sender, KeyRoutedEventArgs e)
    {
        if (content != Content.Prompt)
        {
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            PromptStartRequested?.Invoke();
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            PromptNotNowRequested?.Invoke();
        }
    }

    private void ActivatePromptForKeyboard()
    {
        if (content != Content.Prompt || promptSavedForeground != 0)
        {
            return;
        }

        var front = GetForegroundWindow();
        if (front == window.Handle)
        {
            return;
        }

        promptSavedForeground = front;
        TakeForeground(window.Handle);
        view.PromptStart.Focus(FocusState.Pointer);
        Log.Ui.Debug($"edge panel prompt activated for keyboard");
    }

    private void RestorePromptForeground()
    {
        var saved = promptSavedForeground;
        promptSavedForeground = 0;
        if (saved != 0 && GetForegroundWindow() == window.Handle)
        {
            TakeForeground(saved);
        }
    }

    /// <summary>The user clicked into the panel, so Windows lets it take the foreground; joining the input queue of the
    /// window in front makes the call reliable (as the history palette does).</summary>
    private static void TakeForeground(nint hwnd)
    {
        var front = GetWindowThreadProcessId(GetForegroundWindow(), 0);
        var own = GetCurrentThreadId();
        var attached = front != 0 && front != own && AttachThreadInput(own, front, true);
        try
        {
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(own, front, false);
            }
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, nint processId);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool attach);
}
