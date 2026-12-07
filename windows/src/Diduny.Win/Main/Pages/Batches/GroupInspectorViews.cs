using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Presentation.Batches;
using Diduny.Win.Main.Pages.Recordings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using VirtualKey = Windows.System.VirtualKey;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// Port of: RecordingsInspectorShell (Diduny/Features/RecordingsLibrary/RecordingsInspectorParts.swift): header (title or
/// the group name field, More menu, close), optional subtitle, and a scrolling body with padding 16.
/// </summary>
public abstract partial class InspectorShell : Grid
{
    protected InspectorShell(RecordingsPage page)
    {
        Page = page;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        HeaderLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        HeaderLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        HeaderLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var header = new StackPanel { Spacing = 2, Padding = new Thickness(16, 16, 16, 10) };
        header.Children.Add(HeaderLine);
        header.Children.Add(Subtitle);
        Children.Add(header);
        var close = BatchUi.IconButton(BatchUi.GlyphClose, page.Strings["Group_Close"], "recordings.inspector.close", Close, 28);
        SetColumn(close, 2);
        HeaderLine.Children.Add(close);
        var scroller = new ScrollViewer { Content = Body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        SetRow(scroller, 1);
        Children.Add(scroller);
        KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        ActualThemeChanged += (_, _) => Render();
    }

    protected RecordingsPage Page { get; }

    protected Grid HeaderLine { get; } = new() { ColumnSpacing = 8 };

    protected TextBlock Subtitle { get; } = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };

    protected StackPanel Body { get; } = new() { Spacing = 4, Padding = new Thickness(16, 6, 16, 16) };

    public abstract void Render();

    protected abstract void Close();

    /// <summary>One recording: the name opens it, "time, m:ss", an action at the end (Mac RecordingsInspectorLine).</summary>
    protected Grid Line(RecordingRowItem row, string title, UIElement? trailing)
    {
        var line = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 5, 0, 5) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var open = new HyperlinkButton { Padding = new Thickness(0), MinHeight = 0, HorizontalAlignment = HorizontalAlignment.Left };
        open.Content = BatchUi.Text(title, 13, BatchUi.Brush(this, "TextBrush"), maxLines: 1);
        open.Click += (_, _) => Page.OpenDetail(row.Id);
        line.Children.Add(open);
        var meta = BatchUi.Text($"{Page.TimeText(row.CreatedAt)}, {RecordingRowRules.DurationText(row.DurationSeconds)}", 11, BatchUi.Brush(this, "SecondaryTextBrush"), maxLines: 1);
        meta.VerticalAlignment = VerticalAlignment.Center;
        SetColumn(meta, 1);
        line.Children.Add(meta);
        if (trailing is not null)
        {
            SetColumn((FrameworkElement)trailing, 2);
            line.Children.Add(trailing);
        }

        return line;
    }

    protected void AddFlash()
    {
        if (Page.FlashRow(this) is { } flash)
        {
            Body.Children.Add(flash);
        }
    }
}

/// <summary>
/// Port of: RecordingsLibraryView.groupInspector (spec 14 section 10.3): the name (rename in place), "%d recordings, %@
/// in total", More (Ungroup, keep recordings; Delete all %d recordings…), the parts, Transcribe and Copy all, the
/// Transcript section and the foot note.
/// </summary>
public sealed partial class GroupInspectorView : InspectorShell
{
    private readonly BatchUiServices services;
    private readonly TextBox name = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0), Padding = new Thickness(0), MinHeight = 0, Background = null };
    private readonly DropDownButton more = new() { FontSize = 12, Padding = new Thickness(8, 3, 6, 4), MinHeight = 0, VerticalAlignment = VerticalAlignment.Top };

    public GroupInspectorView(RecordingsPage page, BatchUiServices services, Guid groupId, bool focusTitle)
        : base(page)
    {
        this.services = services;
        GroupId = groupId;
        AutomationProperties.SetAutomationId(this, "recordings.groupInspector");
        AutomationProperties.SetAutomationId(name, "recordings.group.name");
        AutomationProperties.SetName(name, page.Strings["Group_NamePlaceholder"]);
        name.PlaceholderText = page.Strings["Group_NamePlaceholder"];
        ToolTipService.SetToolTip(name, page.Strings["Group_ClickToRename"]);
        name.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                Rename();
            }
        };
        name.LostFocus += (_, _) => Rename();
        HeaderLine.Children.Add(name);
        more.Content = page.Strings["Detail_More"];
        AutomationProperties.SetAutomationId(more, "recordings.inspector.more");
        SetColumn(more, 1);
        HeaderLine.Children.Add(more);
        name.Text = Group?.Name ?? string.Empty;
        if (focusTitle)
        {
            Loaded += (_, _) =>
            {
                name.Focus(FocusState.Programmatic);
                name.SelectAll();
            };
        }

        Render();
    }

    public Guid GroupId { get; }

    private Core.Batches.TranscriptionBatch? Group => services.Library.Batches.FirstOrDefault(b => b.Id == GroupId);

    private List<RecordingRowItem> Members => Group is { } group
        ? [.. group.RecordingIds.Select(Page.Row).OfType<RecordingRowItem>().OrderBy(r => r.CreatedAt)]
        : [];

    protected override void Close() => Page.CloseInspector();

    // Port of: renameGroup: an empty name keeps the old one.
    private void Rename()
    {
        if (Group is not { } group)
        {
            return;
        }

        var trimmed = name.Text.Trim();
        if (trimmed.Length == 0 || trimmed == group.Name)
        {
            name.Text = group.Name;
            return;
        }

        try
        {
            services.Library.UpdateDetails(group.Id, trimmed, group.Description);
        }
        catch (Exception ex)
        {
            Log.Ui.Warning($"group rename failed {Log.Error(ex)}");
            name.Text = group.Name;
            _ = Detail.DetailUi.MessageAsync(this, Page.Strings["Group_SaveFailed"], Page.Strings["Dialog_OK"]);
        }
    }

    public override void Render()
    {
        if (Group is not { } group)
        {
            return;
        }

        var s = Page.Strings;
        var members = Members;
        var secondary = BatchUi.Brush(this, "SecondaryTextBrush");
        if (name.FocusState == FocusState.Unfocused)
        {
            name.Text = group.Name;
        }

        name.Foreground = BatchUi.Brush(this, "TextBrush");
        var total = members.Sum(m => m.DurationSeconds);
        Subtitle.Text = BatchUi.Format(s["Group_Subtitle"], members.Count, TimeSpan.FromSeconds(Math.Floor(total)).ToString(@"h\:mm\:ss", Page.Culture));
        Subtitle.Foreground = secondary;

        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        var ungroup = new MenuFlyoutItem { Text = s["Group_UngroupKeep"] };
        AutomationProperties.SetAutomationId(ungroup, "recordings.group.ungroup");
        ungroup.Click += (_, _) => Page.Ungroup(group);
        var deleteAll = new MenuFlyoutItem { Text = BatchUi.Format(s["Group_DeleteAll"], members.Count), Foreground = BatchUi.Brush(this, "NoBrush") };
        AutomationProperties.SetAutomationId(deleteAll, "recordings.group.deleteAll");
        deleteAll.Click += async (_, _) => await Page.DeleteGroupAsync(group, members);
        menu.Items.Add(ungroup);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(deleteAll);
        more.Flyout = menu;

        Body.Children.Clear();
        AddFlash();
        for (var i = 0; i < members.Count; i++)
        {
            Body.Children.Add(Line(members[i], BatchUi.Format(s["Group_Part"], i + 1), null));
        }

        var missing = members.Where(m => m.Source?.DisplayTranscriptText is null && string.IsNullOrEmpty(m.TranscriptText)).ToList();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 8) };
        var transcribe = BatchUi.Button(
            missing.Count == 0 ? s["Group_TranscribeAllAgain"] : BatchUi.Format(s["Group_TranscribeMissing"], missing.Count),
            "recordings.group.transcribe",
            () => _ = Page.TranscribeAsync([.. (missing.Count == 0 ? members : missing).Select(m => m.Id)]));
        buttons.Children.Add(transcribe);
        var copy = BatchUi.Button(s["Group_CopyAll"], "recordings.group.copyAll", () =>
            Page.Services.Clipboard.SetText(BatchPresentation.JoinedTranscripts(members.Select(RecordingRowSource.Of), Page.TimeText)));
        copy.IsEnabled = members.Any(m => !string.IsNullOrEmpty(m.TranscriptText));
        buttons.Children.Add(copy);
        Body.Children.Add(buttons);

        var heading = BatchUi.Text(s["Group_Transcript"], 13, BatchUi.Brush(this, "TextBrush"), semibold: true);
        heading.Margin = new Thickness(0, 8, 0, 4);
        Body.Children.Add(heading);
        for (var i = 0; i < members.Count; i++)
        {
            var part = BatchUi.Text($"{BatchUi.Format(s["Group_Part"], i + 1)}, {Page.TimeText(members[i].CreatedAt)}", 11, secondary, semibold: true);
            part.Margin = new Thickness(0, 6, 0, 0);
            Body.Children.Add(part);
            var text = members[i].TranscriptText;
            var body = BatchUi.Text(string.IsNullOrEmpty(text) ? s["Group_NotTranscribed"] : text, 13, string.IsNullOrEmpty(text) ? secondary : BatchUi.Brush(this, "TextBrush"));
            body.IsTextSelectionEnabled = true;
            Body.Children.Add(body);
        }

        var foot = BatchUi.Text(s["Group_Foot"], 11, secondary);
        foot.Margin = new Thickness(0, 12, 0, 0);
        Body.Children.Add(foot);
    }
}

/// <summary>
/// Port of: RecordingsLibraryView.selectionInspector (spec 14 section 10.1): "%d selected", each recording with Remove,
/// the flash, the group caption, then Create group / Show group / Add to group, Ungroup and Delete….
/// </summary>
public sealed partial class SelectionInspectorView : InspectorShell
{
    private readonly BatchUiServices services;
    private readonly TextBlock title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };

    public SelectionInspectorView(RecordingsPage page, BatchUiServices services)
        : base(page)
    {
        this.services = services;
        AutomationProperties.SetAutomationId(this, "recordings.selectionInspector");
        HeaderLine.Children.Add(title);
        Subtitle.Visibility = Visibility.Collapsed;
        Render();
    }

    protected override void Close() => Page.ClearSelection();

    public override void Render()
    {
        var s = Page.Strings;
        var selected = Page.SelectedRows();
        title.Text = BatchUi.Format(s["Group_Selected"], selected.Count);
        title.Foreground = BatchUi.Brush(this, "TextBrush");
        Body.Children.Clear();
        foreach (var row in selected)
        {
            var remove = BatchUi.Link(this, s["Group_Remove"], "recordings.selection.remove", () => Page.ToggleSelection([row.Id]));
            Body.Children.Add(Line(row, Page.TitleFor(row), remove));
        }

        AddFlash();
        var ids = selected.Select(r => r.Id).ToList();
        var action = services.Library.GroupAction(ids);
        string GroupName(Guid? id) => services.Library.Batches.FirstOrDefault(b => b.Id == id)?.Name ?? string.Empty;
        var caption = BatchUi.Text(action.Kind switch
        {
            GroupChoiceKind.Create => s["Group_CaptionCreate"],
            GroupChoiceKind.Show => BatchUi.Format(s["Group_CaptionShow"], GroupName(action.GroupId)),
            GroupChoiceKind.Add => BatchUi.Format(s["Group_CaptionAdd"], GroupName(action.GroupId)),
            _ => s["Group_CaptionDifferent"],
        }, 11, BatchUi.Brush(this, "SecondaryTextBrush"));
        caption.Margin = new Thickness(0, 8, 0, 0);
        Body.Children.Add(caption);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        Button primary = action.Kind switch
        {
            GroupChoiceKind.Show => BatchUi.Accent(s["Group_Show"], "recordings.selection.groupAction", () => Page.ShowGroup(action.GroupId!.Value)),
            GroupChoiceKind.Add => BatchUi.Accent(s["Group_AddTo"], "recordings.selection.groupAction", () => Page.AddToGroup(action.GroupId!.Value, action.Adding!)),
            _ => BatchUi.Accent(s["Group_Create"], "recordings.selection.groupAction", () => Page.CreateGroup(ids)),
        };
        primary.IsEnabled = action.Kind switch
        {
            GroupChoiceKind.Create => ids.Count >= 2,
            GroupChoiceKind.DifferentGroups => false,
            _ => true,
        };
        buttons.Children.Add(primary);
        if (action.Kind == GroupChoiceKind.Show && services.Library.Batches.FirstOrDefault(b => b.Id == action.GroupId) is { } group)
        {
            buttons.Children.Add(BatchUi.Button(s["Group_Ungroup"], "recordings.selection.ungroup", () => Page.Ungroup(group)));
        }

        var delete = BatchUi.Button(s["Group_Delete"], "recordings.selection.delete", () => _ = Page.ConfirmDeleteAsync(selected));
        delete.Foreground = BatchUi.Brush(this, "NoBrush");
        delete.IsEnabled = selected.Count > 0;
        buttons.Children.Add(delete);
        Body.Children.Add(buttons);
    }
}
