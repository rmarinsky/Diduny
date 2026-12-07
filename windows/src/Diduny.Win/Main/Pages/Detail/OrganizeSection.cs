using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Day;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Main.Controls;
using Diduny.Win.Main.Pages.Recordings;
using Diduny.Win.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VirtualKey = Windows.System.VirtualKey;

namespace Diduny.Win.Main.Pages.Detail;

/// <summary>
/// P7 C (spec 12 section 8.2) in the detail pane: the editable title with its suggestion link, the description, the
/// "Add description" / "Edit description" More item, and "Project and people" (<see cref="OrganizeSection"/>).
/// Port of: RecordingDetailView title, suggestion and description (Diduny/Features/RecordingsLibrary/RecordingDetailView.swift).
/// </summary>
public sealed class DetailOrganize
{
    private readonly RecordingsPage page;
    private readonly TextBox titleField = new()
    {
        FontSize = 15,
        FontWeight = FontWeights.SemiBold,
        BorderThickness = new Thickness(0),
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        Padding = new Thickness(0, 2, 0, 2),
        MinHeight = 0,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly StackPanel suggestionLine = new() { Orientation = Orientation.Horizontal, Spacing = 4, Visibility = Visibility.Collapsed };
    private readonly TextBlock suggestionLabel = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly HyperlinkButton suggestionLink = new() { FontSize = 12, Padding = new Thickness(0), MinHeight = 0 };
    private readonly StackPanel descriptionHost = new() { Spacing = 4, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBox notesField = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxHeight = 90, MinHeight = 0, Padding = new Thickness(8, 5, 8, 5) };
    private readonly TextBox descriptionField = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, MaxHeight = 90 };
    private readonly TextBlock descriptionText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock error = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly OrganizeSection section;
    private RecordingRowItem? item;
    private bool editingDescription;

    /// <param name="header">The header of <see cref="RecordingDetailView"/>: title line, then meta.</param>
    /// <param name="titleLine">The header line that holds <paramref name="title"/>.</param>
    /// <param name="title">The header title; the field takes its place.</param>
    /// <param name="scroller">The scroller of the detail body.</param>
    /// <param name="content">The scroll content of the detail; "Project and people" follows it.</param>
    public DetailOrganize(RecordingsPage page, StackPanel header, Grid titleLine, TextBlock title, ScrollViewer scroller, StackPanel content)
    {
        this.page = page;
        section = new OrganizeSection(page);

        // The title field sits where the read-only title was.
        title.Visibility = Visibility.Collapsed;
        Grid.SetColumn(titleField, Grid.GetColumn(title));
        titleLine.Children.Add(titleField);
        titleField.PlaceholderText = S["Organize_RecordingTitle"];
        AutomationProperties.SetName(titleField, S["Organize_RecordingTitle"]);
        AutomationProperties.SetAutomationId(titleField, "recordings.detail.title");
        ToolTipService.SetToolTip(titleField, S["Organize_ClickToRename"]);
        UsePlainField(titleField);
        titleField.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                _ = SaveTitleAsync();
            }
            else if (e.Key == VirtualKey.Escape && item is not null)
            {
                SetText(titleField, page.TitleFor(item));
            }
        };
        titleField.LostFocus += (_, _) => _ = SaveTitleAsync();

        // Suggested name under the title, then the description after the meta line (Mac header order).
        suggestionLine.Children.Add(suggestionLabel);
        suggestionLine.Children.Add(suggestionLink);
        AutomationProperties.SetAutomationId(suggestionLink, "recordings.detail.suggestion");
        suggestionLink.Click += (_, _) =>
        {
            if (suggestionLink.Tag is string name)
            {
                SetText(titleField, name);
                _ = SaveTitleAsync();
            }
        };
        header.Children.Insert(header.Children.IndexOf(titleLine) + 1, suggestionLine);
        header.Children.Add(descriptionHost);
        header.Children.Add(error);

        notesField.PlaceholderText = S["Organize_NotesPlaceholder"];
        AutomationProperties.SetName(notesField, S["Organize_NotesPlaceholder"]);
        AutomationProperties.SetAutomationId(notesField, "recordings.detail.notes");
        notesField.CornerRadius = (CornerRadius)Application.Current.Resources["FieldRadius"];
        notesField.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                _ = SaveNotesAsync();
            }
        };
        notesField.LostFocus += (_, _) => _ = SaveNotesAsync();
        descriptionField.PlaceholderText = S["Organize_Description"];
        AutomationProperties.SetName(descriptionField, S["Organize_Description"]);
        descriptionField.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                _ = SaveDescriptionAsync(descriptionField.Text);
            }
        };

        // "Project and people" follows the result, outside the block the detail redraws.
        // P9 S3 fix: since P7 D the result sits in a panel with the trim editor; adding it to a second panel threw
        // (an element has one parent) and the detail crashed on open. Put the section after it in that panel.
        if (scroller.Content is Panel host && host.Children.IndexOf(content) is var at and >= 0)
        {
            host.Children.Insert(at + 1, section);
            return;
        }

        scroller.Content = null;
        var stack = new StackPanel();
        stack.Children.Add(content);
        stack.Children.Add(section);
        scroller.Content = stack;
    }

    private Localizer S => page.Strings;

    /// <summary>Draws the bound row: title, suggestion, description, section, and the description item in More.</summary>
    public void Show(RecordingRowItem row, MenuFlyout more)
    {
        var changed = item?.Id != row.Id;
        item = row;
        var recording = RecordingRowSource.Of(row);
        var editable = page.Editor is not null;
        if (changed)
        {
            editingDescription = false;
            error.Visibility = Visibility.Collapsed;
        }

        titleField.IsReadOnly = !editable;
        titleField.Foreground = Brush("TextBrush");
        if (changed || titleField.FocusState == FocusState.Unfocused)
        {
            SetText(titleField, page.TitleFor(row));
        }

        // Suggested name: the event's title, else the transcript's first words.
        var suggestion = editable ? RecordingNameSuggestion.Make(recording, page.TypeName(recording.Type)) : null;
        if (suggestion is not null && suggestion.Name != recording.CustomTitle && suggestion.Name != page.TitleFor(row))
        {
            suggestionLabel.Text = S[suggestion.Source == RecordingNameSuggestion.SuggestionSource.Event ? "Organize_EventTitle" : "Organize_SuggestedFromTranscript"];
            suggestionLabel.Foreground = Brush("SecondaryTextBrush");
            suggestionLink.Content = suggestion.Name;
            suggestionLink.Tag = suggestion.Name;
            suggestionLine.Visibility = Visibility.Visible;
        }
        else
        {
            suggestionLine.Visibility = Visibility.Collapsed;
        }

        RenderDescription(recording, changed, editable);
        error.Foreground = Brush("NoBrush");

        // More: "Add description" / "Edit description" first (spec 12 section 9.5), only with a linked event.
        if (editable && RecordingCalendar.Meeting(recording) is not null && !row.Status.Equals(RecordingRowStatus.Recording))
        {
            var edit = new MenuFlyoutItem { Text = S[string.IsNullOrEmpty(recording.Description) ? "Organize_AddDescription" : "Organize_EditDescription"] };
            edit.Click += (_, _) =>
            {
                editingDescription = true;
                RenderDescription(RecordingRowSource.Of(item!), changed: true, editable: true);
                descriptionField.Focus(FocusState.Programmatic);
            };
            more.Items.Insert(0, edit);
        }

        section.Show(recording, changed, editable);
    }

    /// <summary>The speaker's name for a transcript line, when the user gave one (spec 12 section 8.2).</summary>
    /// <paramref name="label"/> is the recognizer's label ("Speaker 1", "Roman").
    public string? SpeakerName(string label) =>
        item is { Source.SpeakerNames: { } names }
            ? names.FirstOrDefault(p => string.Equals(p.Key, label, StringComparison.OrdinalIgnoreCase)).Value
            : null;

    private void RenderDescription(Recording recording, bool changed, bool editable)
    {
        var hasEvent = RecordingCalendar.Meeting(recording) is not null;
        descriptionHost.Children.Clear();
        if (!hasEvent && !editingDescription && editable)
        {
            // No event: who it was with is worth a line, so the notes field is always visible.
            if (changed || notesField.FocusState == FocusState.Unfocused)
            {
                SetText(notesField, RecordingDetailRules.DescriptionFieldText(recording)); // P9: else the YouTube description
            }

            notesField.Background = Brush("BoxBrush");
            descriptionHost.Children.Add(notesField);
        }
        else if (editingDescription)
        {
            if (changed)
            {
                SetText(descriptionField, RecordingDetailRules.DescriptionFieldText(recording));
            }

            descriptionHost.Children.Add(descriptionField);
            // Dialog rule: primary on the left (DECISIONS 11).
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
            var save = new Button { Content = S["Organize_Save"], Style = (Style)Application.Current.Resources["BrandAccentButtonStyle"] };
            save.Click += (_, _) => _ = SaveDescriptionAsync(descriptionField.Text);
            var cancel = new Button { Content = S["Organize_Cancel"], Style = (Style)Application.Current.Resources["ChipButtonStyle"] };
            cancel.Click += (_, _) =>
            {
                editingDescription = false;
                RenderDescription(RecordingRowSource.Of(item!), changed: true, editable: true);
            };
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            descriptionHost.Children.Add(buttons);
        }
        else if (!string.IsNullOrEmpty(recording.Description))
        {
            descriptionText.Text = recording.Description;
            descriptionText.Foreground = Brush("SecondaryTextBrush");
            descriptionHost.Children.Add(descriptionText);
        }

        descriptionHost.Visibility = descriptionHost.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // Port of: RecordingDetailView.saveTitle: clearing the field goes back to the derived name, never freezes it.
    private async Task SaveTitleAsync()
    {
        if (item is not { } row || page.Editor is null || titleField.IsReadOnly)
        {
            return;
        }

        var trimmed = titleField.Text.Trim();
        if (trimmed == page.TitleFor(row))
        {
            return;
        }

        var recording = RecordingRowSource.Of(row);
        var saved = await page.UpdateDetailsAsync(row.Id, trimmed, recording.Description ?? string.Empty);
        ShowError(!saved);
        if (item?.Id == row.Id)
        {
            SetText(titleField, page.Row(row.Id) is { } fresh ? page.TitleFor(fresh) : page.TitleFor(row));
        }
    }

    // Port of: RecordingDetailView.saveNotes: saves only when the text changed.
    private async Task SaveNotesAsync()
    {
        if (item is not { } row || page.Editor is null)
        {
            return;
        }

        // P9: compared with the shown text, so leaving an untouched YouTube description does not store it on the row.
        var current = RecordingDetailRules.DescriptionFieldText(RecordingRowSource.Of(row));
        if (notesField.Text.Trim() == current.Trim())
        {
            return;
        }

        await SaveDescriptionAsync(notesField.Text);
    }

    private async Task SaveDescriptionAsync(string text)
    {
        if (item is not { } row)
        {
            return;
        }

        var recording = RecordingRowSource.Of(row);
        var saved = await page.UpdateDetailsAsync(row.Id, recording.CustomTitle ?? string.Empty, text);
        ShowError(!saved);
        editingDescription = false;
        if (item?.Id == row.Id)
        {
            RenderDescription(RecordingRowSource.Of(page.Row(row.Id) ?? row), changed: true, editable: page.Editor is not null);
        }
    }

    private void ShowError(bool failed)
    {
        error.Text = S["Organize_DetailsUnchanged"];
        error.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void SetText(TextBox box, string text)
    {
        box.Text = text;
    }

    private static void UsePlainField(TextBox box)
    {
        foreach (var key in new[] { "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBorderBrushFocused", "TextControlBorderBrushPointerOver" })
        {
            box.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }

    private Brush Brush(string key) => ThemeBrushes.Get(page, key);
}

/// <summary>
/// Port of: RecordingOrganizeSection (Diduny/Features/RecordingsLibrary/RecordingOrganizeSection.swift). Project, tags,
/// people and one row per speaker label. Each field saves on Enter or when it loses focus, only when edited; fields
/// not being edited follow changes made elsewhere.
/// </summary>
public sealed partial class OrganizeSection : StackPanel
{
    private readonly RecordingsPage page;
    private readonly Grid grid = new() { ColumnSpacing = 8, RowSpacing = 4 };
    private readonly TextBlock heading = new() { FontSize = 13, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock failed = new() { FontSize = 12, Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, TextBox> fields = new(StringComparer.Ordinal);
    private readonly HashSet<string> edited = new(StringComparer.Ordinal);
    private Recording? recording;
    private bool loading;

    public OrganizeSection(RecordingsPage page)
    {
        this.page = page;
        Spacing = 8;
        Padding = new Thickness(16, 0, 16, 16);
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Children.Add(heading);
        Children.Add(grid);
        Children.Add(failed);
    }

    private Localizer S => page.Strings;

    /// <summary>Speaker labels the recognizer used, in order of first appearance.</summary>
    public static IReadOnlyList<string> SpeakerLabels(Recording recording)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. (recording.TranscriptSegments ?? []).Select(s => s.SpeakerLabel).OfType<string>().Where(seen.Add)];
    }

    /// <summary>Splits a comma-separated field; storage trims and drops blanks.</summary>
    public static IReadOnlyList<string> List(string text) => text.Split(',');

    public void Show(Recording next, bool changed, bool editable)
    {
        // OPEN-QUESTION: read-only rows of the other channel (spec 08) do not exist on Windows yet; without an
        // editor (demo) the section is hidden.
        Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        recording = next;
        heading.Text = S["Organize_Title"];
        heading.Foreground = Brush("TextBrush");
        failed.Text = S["Organize_SaveFailed"];
        failed.Foreground = Brush("NoBrush");
        if (changed)
        {
            edited.Clear();
            failed.Visibility = Visibility.Collapsed;
        }

        var labels = SpeakerLabels(next);
        var keys = new List<string> { "project", "tags", "people" };
        keys.AddRange(labels.Select(l => "speaker:" + l));
        if (changed || !keys.SequenceEqual(fields.Keys))
        {
            Build(labels);
        }

        Load();
    }

    private void Build(IReadOnlyList<string> labels)
    {
        grid.Children.Clear();
        grid.RowDefinitions.Clear();
        fields.Clear();
        var row = 0;
        AddRow(row++, "project", S["Organize_Project"], S["Organize_None"]);
        AddRow(row++, "tags", S["Organize_Tags"], S["Organize_CommaSeparated"]);
        AddRow(row++, "people", S["Organize_People"], S["Organize_CommaSeparated"]);
        foreach (var label in labels)
        {
            AddRow(row++, "speaker:" + label, label, S["Organize_Name"]);
        }

    }

    private void AddRow(int row, string key, string label, string placeholder)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = Brush("SecondaryTextBrush"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetRow(title, row);
        grid.Children.Add(title);
        var box = new TextBox { PlaceholderText = placeholder, FontSize = 13, MaxWidth = 320, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 0 };
        AutomationProperties.SetName(box, label);
        AutomationProperties.SetAutomationId(box, "recordings.organize." + key);
        box.TextChanged += (_, _) =>
        {
            if (loading)
            {
                return;
            }

            failed.Visibility = Visibility.Collapsed;
            // Typing or pasting makes the field edited; loading the stored value does not.
            if (box.Text != StoredText(key))
            {
                edited.Add(key);
            }
            else
            {
                edited.Remove(key);
            }
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                _ = CommitAsync(key);
            }
        };
        box.LostFocus += (_, _) => _ = CommitAsync(key);
        Grid.SetRow(box, row);
        Grid.SetColumn(box, 1);
        grid.Children.Add(box);
        fields[key] = box;
    }

    private async Task CommitAsync(string key)
    {
        if (!edited.Contains(key) || recording is not { } current || !fields.TryGetValue(key, out var box))
        {
            return;
        }

        var text = box.Text;
        Func<Recording, Recording> change = key switch
        {
            "project" => r => r with { Project = text },
            "tags" => r => r with { Tags = List(text) },
            "people" => r => r with { People = List(text) },
            _ => r =>
            {
                var names = new Dictionary<string, string>(r.SpeakerNames ?? new Dictionary<string, string>(), StringComparer.Ordinal)
                {
                    [key["speaker:".Length..]] = text,
                };
                return r with { SpeakerNames = names };
            }
            ,
        };
        var saved = await page.UpdateOrganizationAsync(current.Id, change);
        failed.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
        if (saved)
        {
            edited.Remove(key);
            if (page.Row(current.Id) is { } fresh)
            {
                recording = RecordingRowSource.Of(fresh);
            }

            Load();
        }
    }

    private string StoredText(string key)
    {
        var stored = recording;
        return key switch
        {
            "project" => stored?.Project ?? string.Empty,
            "tags" => string.Join(", ", stored?.Tags ?? []),
            "people" => string.Join(", ", stored?.People ?? []),
            _ => stored?.SpeakerNames?.GetValueOrDefault(key["speaker:".Length..]) ?? string.Empty,
        };
    }

    /// <summary>Shows the stored values in every field not being edited.</summary>
    private void Load()
    {
        loading = true;
        foreach (var (key, box) in fields)
        {
            if (!edited.Contains(key))
            {
                box.Text = StoredText(key);
            }
        }

        loading = false;
    }

    private Brush Brush(string key) => ThemeBrushes.Get(page, key);

}
