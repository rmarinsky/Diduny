using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Trim;
using Diduny.Win.Core.Logging;
using Diduny.Win.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

namespace Diduny.Win.Main.Pages.Detail;

// Port of: RecordingTrimEditorView (Diduny/Features/RecordingsLibrary/RecordingTrimEditorView.swift), spec 12 section 9.1.
/// <summary>
/// The trim editor: header, Preview / Undo / Redo, "Original hh:mm:ss", a 68 epx timeline with 33 tick lines, the
/// tinted selection and two 14 epx handles, labels at 0, ¼, ½, ¾ and the end, Start / End fields, the selected
/// duration, the note and Save / Restore original / Cancel. No waveform. Non-destructive: Save stores only the range.
/// Windows: Ctrl+Z, Ctrl+Y and Ctrl+Shift+Z; handles move ±1 s with Left / Right, ±10 s with Shift.
/// </summary>
internal sealed partial class TrimEditorView : StackPanel
{
    private const double TimelineHeight = 68;
    private const double HandleWidth = 14;
    private const int TickCount = 33;

    private readonly RecordingsPage page;
    private readonly IRecordingTools tools;
    private readonly Guid id;
    private readonly Action<bool> closed;
    private readonly AudioTrimEditorState editor;
    private readonly Canvas timeline = new() { Height = TimelineHeight };
    private readonly Rectangle track = new() { RadiusX = 6, RadiusY = 6 };
    private readonly Rectangle selection = new();
    private readonly List<Rectangle> ticks = [];
    private readonly ContentControl startHandle;
    private readonly ContentControl endHandle;
    private readonly Grid labels = new();
    private readonly TextBox startField = new() { Width = 120, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly TextBox endField = new() { Width = 120, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly TextBlock invalid = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock selected = new() { FontSize = 13, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly Button preview;
    private readonly Button undo;
    private readonly Button redo;
    private readonly Button save;
    private readonly Button restore;
    private bool updating;

    /// <param name="closed">Called after Save (true) or Cancel / Discard (false).</param>
    public TrimEditorView(RecordingsPage page, IRecordingTools tools, Recording recording, Action<bool> closed)
    {
        this.page = page;
        this.tools = tools;
        this.closed = closed;
        id = recording.Id;
        editor = new AudioTrimEditorState(recording.DurationSeconds, recording.TrimRange);
        Spacing = 8;
        AutomationProperties.SetAutomationId(this, "recordings.trim");

        var title = DetailUi.Text(S["Trim_Title"], 14, Brush("TextBrush"), semibold: true);
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
        Children.Add(title);
        Children.Add(DetailUi.Text(S["Trim_Subtitle"], 12, Brush("SecondaryTextBrush")));

        // Preview / Undo / Redo, "Original hh:mm:ss".
        var tools1 = new Grid { ColumnSpacing = 6 };
        tools1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tools1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tools1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tools1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        preview = DetailUi.Chip(S["Trim_Preview"], "recordings.trim.preview", TogglePreview);
        undo = DetailUi.Chip(S["Trim_Undo"], "recordings.trim.undo", () => Change(editor.Undo));
        redo = DetailUi.Chip(S["Trim_Redo"], "recordings.trim.redo", () => Change(editor.Redo));
        ToolTipService.SetToolTip(undo, S["Trim_UndoHelp"]);
        ToolTipService.SetToolTip(redo, S["Trim_RedoHelp"]);
        tools1.Children.Add(preview);
        Grid.SetColumn(undo, 1);
        tools1.Children.Add(undo);
        Grid.SetColumn(redo, 2);
        tools1.Children.Add(redo);
        var original = DetailUi.Text(DetailUi.Format(S["Trim_Original"], AudioTrimEditorState.Format(Math.Floor(editor.Duration))), 12, Brush("SecondaryTextBrush"));
        original.HorizontalAlignment = HorizontalAlignment.Right;
        original.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(original, 3);
        tools1.Children.Add(original);
        Children.Add(tools1);

        // Timeline.
        track.Height = TimelineHeight;
        timeline.Children.Add(track);
        for (var i = 0; i < TickCount; i++)
        {
            var tick = new Rectangle { Width = 1, Height = i % 8 == 0 ? 28 : 16 };
            ticks.Add(tick);
            timeline.Children.Add(tick);
        }

        selection.Height = TimelineHeight;
        selection.RadiusX = 4;
        selection.RadiusY = 4;
        timeline.Children.Add(selection);
        startHandle = Handle(isStart: true);
        endHandle = Handle(isStart: false);
        timeline.Children.Add(startHandle);
        timeline.Children.Add(endHandle);
        timeline.SizeChanged += (_, _) => Layout();
        Children.Add(timeline);
        for (var i = 0; i < 5; i++)
        {
            labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = new TextBlock
            {
                Text = AudioTrimEditorState.Format(Math.Floor(editor.Duration * i / 4)),
                FontSize = 10,
                Foreground = Brush("SecondaryTextBrush"),
                HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : i == 4 ? HorizontalAlignment.Right : HorizontalAlignment.Center,
            };
            Grid.SetColumn(label, i);
            labels.Children.Add(label);
        }

        Children.Add(labels);

        // Start / End fields.
        var fields = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        fields.Children.Add(Field(S["Trim_Start"], startField, isStart: true));
        fields.Children.Add(Field(S["Trim_End"], endField, isStart: false));
        Children.Add(fields);
        invalid.Text = S["Trim_InvalidTime"];
        invalid.Foreground = Brush("NoBrush");
        Children.Add(invalid);

        var duration = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        duration.Children.Add(DetailUi.Text(S["Trim_SelectedDuration"], 13, Brush("TextBrush")));
        selected.Foreground = Brush("TextBrush");
        duration.Children.Add(selected);
        Children.Add(duration);
        Children.Add(DetailUi.Text(S["Trim_Note"], 12, Brush("SecondaryTextBrush")));

        // Save (primary, left), Restore original, Cancel.
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        save = DetailUi.Accent(S["Trim_Save"], "recordings.trim.save", () => _ = SaveAsync());
        restore = DetailUi.Chip(S["Trim_Restore"], "recordings.trim.restore", () => Change(editor.RestoreOriginal));
        var cancel = DetailUi.Chip(S["Dialog_Cancel"], "recordings.trim.cancel", Cancel);
        buttons.Children.Add(save);
        buttons.Children.Add(restore);
        buttons.Children.Add(cancel);
        Children.Add(buttons);

        AddAccelerator(VirtualKey.Z, VirtualKeyModifiers.Control, () => Change(editor.Undo));
        AddAccelerator(VirtualKey.Y, VirtualKeyModifiers.Control, () => Change(editor.Redo));
        AddAccelerator(VirtualKey.Z, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => Change(editor.Redo));
        ActualThemeChanged += (_, _) => Update();
        page.Player.StateChanged += Update;
        Unloaded += (_, _) => page.Player.StateChanged -= Update;
        Update();
    }

    public bool IsDirty => editor.IsDirty;

    private Localizer S => page.Strings;

    /// <summary>Save: stores the range (full = null); a failure leaves the recording as it was and says so.</summary>
    public async Task<bool> SaveAsync()
    {
        if (!editor.CommitTimeFields() && editor.HasInvalidTime)
        {
            Update();
            return false;
        }

        if (page.Player.CurrentId == id)
        {
            page.Player.Stop();
        }

        if (!await tools.UpdateTrimRangeAsync(id, editor.RangeToSave))
        {
            Log.Ui.Warning($"trim range not saved {id}");
            await DetailUi.MessageAsync(this, S["Trim_SaveFailed"], S["Dialog_OK"]);
            return false;
        }

        Log.Ui.Info($"trim range saved {id} trimmed={editor.RangeToSave is not null}");
        closed(true);
        return true;
    }

    public void Cancel()
    {
        if (page.Player.CurrentId == id)
        {
            page.Player.Stop();
        }

        editor.Cancel();
        closed(false);
    }

    private void TogglePreview()
    {
        if (page.Services.Recordings.AudioPath(id) is string path && !editor.HasInvalidTime)
        {
            _ = page.Player.ToggleAsync(id, path, editor.Range);
        }
    }

    private void Change(Action change)
    {
        change();
        Update();
    }

    private void Update()
    {
        updating = true;
        if (startField.FocusState == FocusState.Unfocused || startField.Text.Length == 0)
        {
            startField.Text = editor.StartText;
        }

        if (endField.FocusState == FocusState.Unfocused || endField.Text.Length == 0)
        {
            endField.Text = editor.EndText;
        }

        updating = false;
        invalid.Visibility = editor.HasInvalidTime ? Visibility.Visible : Visibility.Collapsed;
        selected.Text = AudioTrimEditorState.Format(editor.Range.DurationSeconds);
        undo.IsEnabled = editor.CanUndo;
        redo.IsEnabled = editor.CanRedo;
        save.IsEnabled = editor.IsDirty && !editor.HasInvalidTime;
        restore.IsEnabled = editor.RangeToSave is not null;
        var previewing = page.Player.IsPlayingRecording(id);
        preview.Content = previewing ? S["Trim_Pause"] : S["Trim_Preview"];
        Layout();
    }

    private void Layout()
    {
        var width = timeline.ActualWidth;
        if (width <= 0 || editor.Duration <= 0)
        {
            return;
        }

        track.Width = width;
        track.Fill = DetailUi.Brush(this, "BoxBrush");
        for (var i = 0; i < ticks.Count; i++)
        {
            var tick = ticks[i];
            tick.Fill = DetailUi.Brush(this, "SeparatorBrush");
            Canvas.SetLeft(tick, HandleWidth / 2 + ((width - HandleWidth) * i / (TickCount - 1)));
            Canvas.SetTop(tick, (TimelineHeight - tick.Height) / 2);
        }

        var start = X(editor.Range.StartSeconds, width);
        var end = X(editor.Range.EndSeconds, width);
        selection.Fill = DetailUi.Brush(this, "TintBrush");
        selection.Stroke = DetailUi.Brush(this, "AccentBrush");
        selection.StrokeThickness = 1;
        selection.Width = Math.Max(1, end - start);
        Canvas.SetLeft(selection, start);
        Canvas.SetLeft(startHandle, start - (HandleWidth / 2));
        Canvas.SetLeft(endHandle, end - (HandleWidth / 2));
        ((Border)startHandle.Content).Background = DetailUi.Brush(this, "AccentFillBrush");
        ((Border)endHandle.Content).Background = DetailUi.Brush(this, "AccentFillBrush");
        AutomationProperties.SetItemStatus(startHandle, editor.StartText);
        AutomationProperties.SetItemStatus(endHandle, editor.EndText);
    }

    private double X(double seconds, double width) => (HandleWidth / 2) + ((width - HandleWidth) * seconds / editor.Duration);

    private double Seconds(double x) => Math.Clamp((x - (HandleWidth / 2)) / Math.Max(1, timeline.ActualWidth - HandleWidth), 0, 1) * editor.Duration;

    private ContentControl Handle(bool isStart)
    {
        var handle = new ContentControl
        {
            Width = HandleWidth,
            Height = TimelineHeight,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            Content = new Border { CornerRadius = new CornerRadius(4), Width = HandleWidth, Height = TimelineHeight },
        };
        AutomationProperties.SetName(handle, isStart ? S["Trim_StartHandle"] : S["Trim_EndHandle"]);
        AutomationProperties.SetAutomationId(handle, isStart ? "recordings.trim.startHandle" : "recordings.trim.endHandle");
        handle.PointerPressed += (_, e) =>
        {
            handle.CapturePointer(e.Pointer);
            handle.Focus(FocusState.Pointer);
            editor.BeginGesture();
            e.Handled = true;
        };
        handle.PointerMoved += (_, e) =>
        {
            if (handle.PointerCaptures?.Count > 0)
            {
                Move(isStart, Seconds(e.GetCurrentPoint(timeline).Position.X));
            }
        };
        handle.PointerReleased += (_, e) =>
        {
            handle.ReleasePointerCapture(e.Pointer);
            editor.EndGesture();
            Update();
        };
        handle.PointerCaptureLost += (_, _) =>
        {
            editor.EndGesture();
            Update();
        };
        handle.KeyDown += (_, e) =>
        {
            var step = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) ? 10 : 1;
            var current = isStart ? editor.Range.StartSeconds : editor.Range.EndSeconds;
            if (e.Key is VirtualKey.Left or VirtualKey.Right)
            {
                editor.BeginGesture();
                Move(isStart, current + (e.Key == VirtualKey.Left ? -step : step));
                editor.EndGesture();
                Update();
                e.Handled = true;
            }
        };
        return handle;
    }

    private void Move(bool isStart, double seconds)
    {
        if (isStart)
        {
            editor.SetStart(seconds);
        }
        else
        {
            editor.SetEnd(seconds);
        }

        Update();
    }

    private StackPanel Field(string label, TextBox box, bool isStart)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(DetailUi.Text(label, 12, Brush("SecondaryTextBrush")));
        AutomationProperties.SetName(box, label);
        AutomationProperties.SetAutomationId(box, isStart ? "recordings.trim.start" : "recordings.trim.end");
        box.GotFocus += (_, _) => editor.BeginGesture();
        box.TextChanged += (_, _) =>
        {
            if (!updating)
            {
                editor.EditTime(box.Text, isStart);
                RefreshState();
            }
        };
        box.LostFocus += (_, _) =>
        {
            editor.CommitTimeFields();
            editor.EndGesture();
            Update();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                editor.CommitTimeFields();
                Update();
                e.Handled = true;
            }
        };
        panel.Children.Add(box);
        return panel;
    }

    /// <summary>After a keystroke: everything but the fields being typed in.</summary>
    private void RefreshState()
    {
        invalid.Visibility = editor.HasInvalidTime ? Visibility.Visible : Visibility.Collapsed;
        selected.Text = AudioTrimEditorState.Format(editor.Range.DurationSeconds);
        undo.IsEnabled = editor.CanUndo;
        redo.IsEnabled = editor.CanRedo;
        save.IsEnabled = editor.IsDirty && !editor.HasInvalidTime;
        restore.IsEnabled = editor.RangeToSave is not null;
        Layout();
    }

    private void AddAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers, ScopeOwner = this };
        accelerator.Invoked += (_, e) =>
        {
            if (FocusManager.GetFocusedElement(XamlRoot) is TextBox)
            {
                return;
            }

            e.Handled = true;
            action();
        };
        KeyboardAccelerators.Add(accelerator);
    }

    private Brush Brush(string key) => DetailUi.Brush(page, key);
}
