using System.Collections.ObjectModel;
using System.Globalization;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Search;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Settings;
using Diduny.Win.Main.Pages.Batches;
using Diduny.Win.Main.Pages.Recordings;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// Recordings (spec 05 section 3; spec 12 sections 7-8, P7 C): search, segments, More filters, the Calendar / List
/// switch and the day view. The list: newest first in one card, row play / copy / transcribe / delete,
/// recovery rows with Process recovery / Save audio only / Discard, delete through a confirm dialog to the Recycle Bin
/// (OPEN-QUESTIONS Q12), empty state. Keyboard (spec 05 section 3.4): Up/Down move, Space plays or pauses, Ctrl+C
/// copies the transcript, Delete opens the delete dialog.
/// </summary>
public sealed partial class RecordingsPage : UserControl
{
    private static readonly TimeSpan CopiedHold = TimeSpan.FromMilliseconds(1200);

    private readonly MainWindowServices services;
    private readonly ObservableCollection<object> items = []; // P9: recordings, parts, group and batch rows
    private readonly DispatcherQueue dispatcher;
    private readonly CultureInfo culture;
    private readonly DispatcherQueueTimer copiedTimer;
    private Guid? copiedId;
    private string dictationKey;
    private string meetingKey;

    // P7 C: search, filters and presentation (Mac RecordingsLibraryView state).
    private IReadOnlyList<RecordingRowItem> all = [];
    private string searchText = string.Empty;
    private RecordingsSegment segment = RecordingsSegment.All;
    private RecordingsMenuFilter? menuFilter;
    private readonly HashSet<string> selectedCalendarIds = new(StringComparer.Ordinal);
    private RecordingsPresentation presentation;
    private DayView? dayView;
    private bool compact;
    private bool settingSegment;
    private ICalendarConnection? calendar;

    // P9 (Q62 closed): "Files and links" (segment), "YouTube" and "Batches" (menu, Q102) are shown.
    private static readonly RecordingsSegment[] VisibleSegments = [RecordingsSegment.All, RecordingsSegment.Meetings, RecordingsSegment.Notes, RecordingsSegment.FilesAndLinks];
    private static readonly RecordingsMenuFilter[] VisibleMenuFilters = [RecordingsMenuFilter.HasTranslation, RecordingsMenuFilter.YouTube, RecordingsMenuFilter.Batches];

    /// <summary>Below this content width the segments become one picker (spec 12 section 8.1).</summary>
    private const double CompactWidth = 640;

    public RecordingsPage(MainWindowServices services)
    {
        this.services = services;
        InitializeComponent();
        dispatcher = DispatcherQueue.GetForCurrentThread();
        culture = CultureInfo.GetCultureInfo(Strings.Language);
        Player = new RecordingPlayer(dispatcher);
        Player.StateChanged += RenderRows;
        copiedTimer = dispatcher.CreateTimer();
        copiedTimer.Interval = CopiedHold;
        copiedTimer.IsRepeating = false;
        copiedTimer.Tick += (_, _) =>
        {
            copiedId = null;
            RenderRows();
        };

        PageTitle.Text = Strings["Recordings_Title"];
        AutomationProperties.SetName(this, Strings["Recordings_Title"]);
        AutomationProperties.SetName(List, Strings["Recordings_Title"]);
        EmptyTitle.Text = Strings["Recordings_EmptyTitle"];
        dictationKey = Strings["Recordings_EmptyDictationKey"];
        meetingKey = Strings["Recordings_EmptyMeetingKey"];
        UpdateEmptyMessage();

        List.ItemsSource = items;
        SetUpToolbar();
        SetUpBatches(); // P9
        services.Recordings.Changed += OnSourceChanged;
        SizeChanged += (_, _) =>
        {
            UpdateDetailWidth();
            UpdateCompact();
        };
        Reload();
    }

    /// <summary>P7 C: title, description, organize and attach writes; null leaves those fields read-only.</summary>
    public IRecordingsLibraryEditor? Editor { get; set; }

    /// <summary>P7 C: events of the day view (spec 12 section 7.1); null shows recordings only.</summary>
    public ICalendarConnection? CalendarConnection
    {
        get => calendar;
        set
        {
            if (calendar is not null)
            {
                calendar.Changed -= OnCalendarChanged;
            }

            calendar = value;
            if (calendar is not null)
            {
                calendar.Changed += OnCalendarChanged;
            }

            dayView?.ReloadEvents();
        }
    }

    private void OnCalendarChanged() => dispatcher.TryEnqueue(() => dayView?.ReloadEvents());

    /// <summary>The app language's culture (dates, first day of the week, OPEN-QUESTION Q69).</summary>
    internal CultureInfo Culture => culture;

    /// <summary>The recording open in the detail pane, if any.</summary>
    internal Guid? OpenId => DetailHost.Visibility == Visibility.Visible && DetailHost.Child == detail ? detail?.ItemId : null;

    /// <summary>Every library row, unfiltered (the week strip dims days without one).</summary>
    internal IReadOnlyList<RecordingRowItem> AllRows => all;

    /// <summary>The row of <paramref name="id"/> in the whole library (also rows the filters hide).</summary>
    internal RecordingRowItem? Row(Guid id) => all.FirstOrDefault(i => i.Id == id);

    /// <summary>
    /// Row context menu items of a list row or a day-view block. Stream D adds its items here (spec 12 section 14.1);
    /// the day view adds Attach / Detach before them. An empty menu is not shown.
    /// </summary>
    internal void AddRowMenuItems(IList<MenuFlyoutItemBase> menu, RecordingRowItem item)
    {
        // P7 D: row context menu items ("Transcribe Again…", "Copy Text", "Delete…"). ContextRequested also fires on
        // Shift+F10 and the Menu key, so the keyboard opens the same menu.
        var flyout = new MenuFlyout();
        Detail.RecordingRowMenu.AddRowMenuItems(this, flyout, item);
        foreach (var entry in flyout.Items.ToList())
        {
            flyout.Items.Remove(entry);
            menu.Add(entry);
        }
    }

    internal string TypeName(RecordingType type) => TypeName(RecordingRowMapper.Kind(type));

    // MARK: - P7 C toolbar

    private void SetUpToolbar()
    {
        SearchField.PlaceholderText = Strings["Recordings_SearchPlaceholder"];
        AutomationProperties.SetName(SearchField, Strings["Recordings_SearchPlaceholder"]);
        AutomationProperties.SetName(SearchClear, Strings["Recordings_SearchClear"]);
        ToolTipService.SetToolTip(SearchClear, Strings["Recordings_SearchClear"]);
        SearchField.GotFocus += (_, _) => UpdateSearchClear();
        SearchField.LostFocus += (_, _) => UpdateSearchClear();
        NoResults.Text = Strings["Recordings_NoResults"];

        presentation = services.Settings.RecordingsPresentation;
        PresentationSwitch.SelectedIndex = presentation == RecordingsPresentation.Calendar ? 0 : 1;
        PresentationSwitch.SetItems(Strings["Recordings_PresentationName"], [Strings["Recordings_Calendar"], Strings["Recordings_List"]]);
        PresentationSwitch.SelectionChanged += index =>
        {
            presentation = index == 0 ? RecordingsPresentation.Calendar : RecordingsPresentation.List;
            services.Settings.RecordingsPresentation = presentation;
            ApplyFilters();
        };

        var labels = VisibleSegments.Select(SegmentTitle).ToList();
        Segments.SelectedIndex = 0;
        Segments.SetItems(Strings["Recordings_Show"], labels);
        Segments.SelectionChanged += index => SetSegment(VisibleSegments[index]);
        AutomationProperties.SetName(SegmentPicker, Strings["Recordings_Show"]);
        settingSegment = true;
        foreach (var label in labels)
        {
            SegmentPicker.Items.Add(label);
        }

        SegmentPicker.SelectedIndex = 0;
        settingSegment = false;

        AutomationProperties.SetName(MoreFilters, Strings["Recordings_MoreFilters"]);
        ToolTipService.SetToolTip(MoreFilters, Strings["Recordings_MoreFilters"]);

        // Ctrl+F focuses the search field; Ctrl+T is "Now" in the day view [Win input, OPEN-QUESTION Q69].
        var find = new KeyboardAccelerator { Key = VirtualKey.F, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        find.Invoked += (_, e) =>
        {
            e.Handled = true;
            SearchField.Focus(FocusState.Keyboard);
            SearchField.SelectAll();
        };
        KeyboardAccelerators.Add(find);
        var now = new KeyboardAccelerator { Key = VirtualKey.T, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        now.Invoked += (_, e) =>
        {
            if (DayHost.Visibility == Visibility.Visible && dayView is not null)
            {
                e.Handled = true;
                dayView.GoToNow();
            }
        };
        KeyboardAccelerators.Add(now);
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }

    private string SegmentTitle(RecordingsSegment value) => Strings[value switch
    {
        RecordingsSegment.Meetings => "Recordings_SegmentMeetings",
        RecordingsSegment.Notes => "Recordings_SegmentDictations",
        RecordingsSegment.FilesAndLinks => "Batch_SegmentFilesAndLinks", // P9
        _ => "Recordings_SegmentAll",
    }];

    private void SetSegment(RecordingsSegment value)
    {
        if (segment == value)
        {
            return;
        }

        segment = value;
        var index = Array.IndexOf(VisibleSegments, value);
        Segments.SelectedIndex = index;
        settingSegment = true;
        SegmentPicker.SelectedIndex = index;
        settingSegment = false;
        ApplyFilters();
    }

    private void OnSegmentPicked(object sender, SelectionChangedEventArgs e)
    {
        if (!settingSegment && SegmentPicker.SelectedIndex >= 0)
        {
            SetSegment(VisibleSegments[SegmentPicker.SelectedIndex]);
        }
    }

    private void UpdateCompact()
    {
        compact = ContentColumn.ActualWidth - ContentColumn.Padding.Left - ContentColumn.Padding.Right < CompactWidth;
        Segments.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SegmentPicker.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>"More filters": Has translation, then the calendars of linked recordings (Mac filterMenu).</summary>
    private void UpdateMoreFilters()
    {
        var on = menuFilter is not null || selectedCalendarIds.Count > 0;
        // Filter, and FilterSolid when a filter is on (Mac line.3.horizontal.decrease.circle(.fill)).
        MoreFiltersGlyph.Glyph = on ? "" : "";
        MoreFiltersGlyph.Foreground = Controls.ThemeBrushes.Get(this, on ? "AccentBrush" : "SecondaryTextBrush");
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        foreach (var filter in VisibleMenuFilters)
        {
            var toggle = new ToggleMenuFlyoutItem
            {
                Text = Strings[filter switch
                {
                    RecordingsMenuFilter.YouTube => "Batch_FilterYouTube", // P9
                    RecordingsMenuFilter.Batches => "Batch_FilterBatches", // P9, Q102
                    _ => "Recordings_HasTranslation",
                }],
                IsChecked = menuFilter == filter,
            };
            toggle.Click += (_, _) =>
            {
                menuFilter = menuFilter == filter ? null : filter;
                ApplyFilters();
            };
            menu.Items.Add(toggle);
        }

        var options = RecordingsSearch.CalendarFilterOptions(all.Select(RecordingRowSource.Of), Strings["Recordings_CalendarFallback"], culture);
        if (options.Count > 0 || selectedCalendarIds.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            var allCalendars = new ToggleMenuFlyoutItem { Text = Strings["Recordings_AllCalendars"], IsChecked = selectedCalendarIds.Count == 0 };
            allCalendars.Click += (_, _) =>
            {
                selectedCalendarIds.Clear();
                ApplyFilters();
            };
            menu.Items.Add(allCalendars);
            foreach (var option in options)
            {
                var toggle = new ToggleMenuFlyoutItem { Text = option.Title, IsChecked = selectedCalendarIds.Contains(option.Id) };
                toggle.Click += (_, _) =>
                {
                    if (!selectedCalendarIds.Remove(option.Id))
                    {
                        selectedCalendarIds.Add(option.Id);
                    }

                    ApplyFilters();
                };
                menu.Items.Add(toggle);
            }
        }

        MoreFilters.Flyout = menu;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        searchText = SearchField.Text;
        UpdateSearchClear();
        ApplyFilters();
    }

    /// <summary>The clear button shows with text while the field has no focus; a focused field shows its own.</summary>
    private void UpdateSearchClear() =>
        SearchClear.Visibility = searchText.Length > 0 && SearchField.FocusState == FocusState.Unfocused ? Visibility.Visible : Visibility.Collapsed;

    private void OnSearchClear(object sender, RoutedEventArgs e)
    {
        SearchField.Text = string.Empty;
        SearchField.Focus(FocusState.Programmatic);
    }

    /// <summary>Esc in the field clears it; a second Esc leaves it (spec 12 section 8.1).</summary>
    private void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape)
        {
            return;
        }

        e.Handled = true;
        if (SearchField.Text.Length > 0)
        {
            SearchField.Text = string.Empty;
        }
        else if (ListCard.Visibility == Visibility.Visible && items.Count > 0)
        {
            List.Focus(FocusState.Keyboard);
        }
        else
        {
            PresentationSwitch.Focus(FocusState.Keyboard);
        }
    }

    /// <summary>Search, the menu filter and the List switch show every matching recording, across days.</summary>
    private bool ShowsList => presentation == RecordingsPresentation.List || searchText.Length > 0 || menuFilter is not null;

    /// <summary>Rows that pass the segment, the menu filter, the calendars and the search (Mac matchingRecordings).</summary>
    private List<RecordingRowItem> Matching() => [.. all.Where(item =>
    {
        var recording = RecordingRowSource.Of(item);
        return segment.Matches(recording)
            && (menuFilter?.Matches(recording) ?? true)
            && RecordingsSearch.MatchesCalendars(recording, selectedCalendarIds)
            && RecordingsSearch.MatchesSearch(recording, searchText, TypeName(recording.Type));
    })];

    /// <summary>Data or a filter changed: rebuild the list or the day.</summary>
    private void ApplyFilters()
    {
        UpdateMoreFilters();
        // P9: the Batches filter lists batches and groups (spec 14 section 8.4); other lists get group rows, flat while
        // a search or a filter is on.
        showsBatches = menuFilter == RecordingsMenuFilter.Batches && batches is not null;
        var matching = showsBatches ? [] : Matching();
        var list = ShowsList;
        var rows = showsBatches ? BatchRows() : ListRows(matching, flat: searchText.Length > 0 || menuFilter is not null || selectedCalendarIds.Count > 0);
        var libraryEmpty = all.Count == 0;
        var noResults = !libraryEmpty && list && rows.Count == 0;
        SearchField.PlaceholderText = Strings[showsBatches ? "Batch_SearchBatches" : "Recordings_SearchPlaceholder"];
        NoResults.Text = Strings[showsBatches && searchText.Length == 0 ? "Batch_NoBatches" : "Recordings_NoResults"];
        AddFilesButton.Visibility = batches is null || showsBatches ? Visibility.Collapsed : Visibility.Visible;
        Toolbar.Visibility = libraryEmpty ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = libraryEmpty ? Visibility.Visible : Visibility.Collapsed;
        NoResults.Visibility = noResults ? Visibility.Visible : Visibility.Collapsed;
        ListCard.Visibility = !libraryEmpty && list && !noResults ? Visibility.Visible : Visibility.Collapsed;
        DayHost.Visibility = !libraryEmpty && !list ? Visibility.Visible : Visibility.Collapsed;

        SyncList(list ? rows : []);
        if (!list && !libraryEmpty)
        {
            dayView ??= new DayView(this);
            DayHost.Child = dayView;
            dayView.Show(matching, includeEvents: segment is RecordingsSegment.All or RecordingsSegment.Meetings);
        }

        RenderRows();
    }

    private static object RowKey(object row) => row switch
    {
        RecordingRowItem item => item.Id,
        PartListRow part => ("part", part.Row.Id),
        GroupListRow group => ("group", group.Group.Id),
        BatchListRow batch => ("batch", batch.Batch.Id),
        _ => row,
    };

    private void SyncList(List<object> next)
    {
        if (items.Count == next.Count && items.Select(RowKey).SequenceEqual(next.Select(RowKey)))
        {
            for (var i = 0; i < next.Count; i++)
            {
                if (!Equals(items[i], next[i]))
                {
                    items[i] = next[i];
                }
            }

            MirrorSelection();
            return;
        }

        syncingSelection = true;
        try
        {
            items.Clear();
            foreach (var item in next)
            {
                items.Add(item);
            }
        }
        finally
        {
            syncingSelection = false;
        }

        MirrorSelection(); // P9: selectedIds is the selection; visible rows show it
    }

    // MARK: - P7 C writes

    internal async Task<bool> UpdateDetailsAsync(Guid id, string title, string description) =>
        Editor is { } editor && await Guarded(() => editor.UpdateDetailsAsync(id, title, description), "details");

    internal async Task<bool> UpdateOrganizationAsync(Guid id, Func<Recording, Recording> change) =>
        Editor is { } editor && await Guarded(() => editor.UpdateOrganizationAsync(id, change), "organize");

    internal async Task<bool> AttachAsync(Guid id, CalendarMeeting meeting) =>
        Editor is { } editor && await Guarded(() => editor.AttachAsync(id, meeting), "attach");

    internal async Task<bool> DetachAsync(Guid id) =>
        Editor is { } editor && await Guarded(() => editor.DetachAsync(id), "detach");

    private static async Task<bool> Guarded(Func<Task<bool>> action, string what)
    {
        try
        {
            return await action();
        }
        catch (Exception ex)
        {
            Log.Ui.Warning($"recording edit failed action={Log.Public(what)} {Log.Error(ex)}");
            return false;
        }
    }

    /// <summary>The detail pane (spec 05 section 3.8), created on first open.</summary>
    private RecordingDetailView? detail;

    /// <summary>Opens the detail pane for <paramref name="id"/> and selects its row (edge panel "Open recording").</summary>
    public void OpenDetail(Guid id)
    {
        if (Row(id) is not { } item)
        {
            return;
        }

        if (items.FirstOrDefault(i => RecordingIdOf(i) == id) is { } row)
        {
            SetSelection([id]); // P9: the open recording is the selection
            List.ScrollIntoView(row);
        }

        detail ??= new RecordingDetailView(this);
        DetailHost.Child = detail;
        DetailHost.Visibility = Visibility.Visible;
        UpdateDetailWidth();
        detail.Show(item);
        dayView?.Render();
    }

    /// <summary>Closes the pane (Close button, Esc, the recording was deleted); focus goes back to the list.</summary>
    public void CloseDetail()
    {
        if (DetailHost.Visibility == Visibility.Collapsed)
        {
            return;
        }

        DetailHost.Visibility = Visibility.Collapsed;
        DetailHost.Child = null;
        DetailColumn.Width = new GridLength(0);
        dayView?.Render();
        if (List.SelectedItem is not null && List.ContainerFromItem(List.SelectedItem) is ListViewItem container)
        {
            container.Focus(FocusState.Programmatic);
        }
    }

    private void UpdateDetailWidth()
    {
        if (DetailHost.Visibility == Visibility.Visible && XamlRoot is not null)
        {
            DetailColumn.Width = new GridLength(RecordingDetailRules.InspectorWidth(XamlRoot.Size.Width));
        }
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        // P9: group and batch rows open their inspector; Ctrl and Shift clicks select (spec 14 section 10.3).
        if (OpenListRow(e.ClickedItem) || HandleSelectionClick(e.ClickedItem))
        {
            return;
        }

        if (RecordingOf(e.ClickedItem) is { } item)
        {
            OpenDetail(item.Id);
        }
    }

    public Localizer Strings => services.Strings;

    /// <summary>P7 D: the detail's trim, versions and chooser read <see cref="MainWindowServices.RecordingTools"/>.</summary>
    internal MainWindowServices Services => services;

    /// <summary>The one player of the list (one recording plays at a time).</summary>
    public RecordingPlayer Player { get; }

    /// <summary>
    /// The empty-state message names the current bindings (spec 05 section 3.7), for example "Right Alt" and
    /// "Ctrl+Alt+M" (UK: "правий Alt").
    /// </summary>
    public void SetShortcutHints(string dictation, string meeting)
    {
        dictationKey = dictation;
        meetingKey = meeting;
        UpdateEmptyMessage();
    }

    /// <summary>Stops playback, for example when the window hides.</summary>
    public void StopPlayback() => Player.Stop();

    private void UpdateEmptyMessage() =>
        EmptyMessage.Text = string.Format(culture, Strings["Recordings_EmptyMessage"], dictationKey, meetingKey);

    private void OnSourceChanged(object? sender, EventArgs e) => dispatcher.TryEnqueue(Reload);

    private void Reload()
    {
        all = services.Recordings.Items;

        // A deleted recording that plays stops (spec 05 section 3.6).
        if (Player.CurrentId is Guid playing && all.All(i => i.Id != playing))
        {
            Player.Stop();
        }

        // A deleted recording that is open in the detail pane closes it (spec 05 section 3.6).
        if (detail?.ItemId is Guid open && DetailHost.Visibility == Visibility.Visible && DetailHost.Child == detail)
        {
            if (Row(open) is { } current)
            {
                detail.Show(current);
            }
            else
            {
                CloseDetail();
            }
        }

        ApplyFilters();
    }

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer.ContentTemplateRoot is FrameworkElement view)
        {
            BindRow(args.Item, view, args.ItemIndex == items.Count - 1); // P9: recording, part, group or batch row
        }

        // P7 C: the row context menu (AddRowMenuItems), registered once per container.
        if (args.ItemContainer.Tag is not string)
        {
            args.ItemContainer.Tag = "menu";
            args.ItemContainer.ContextRequested += OnRowContextRequested;
        }
    }

    private void OnRowContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (sender is not ListViewItem container || RecordingOf(container.Content) is not { } item)
        {
            return;
        }

        var menu = new MenuFlyout();
        AddRowMenuItems(menu.Items, item);
        if (menu.Items.Count == 0)
        {
            return;
        }

        e.Handled = true;
        if (e.TryGetPosition(container, out var point))
        {
            menu.ShowAt(container, point);
        }
        else
        {
            menu.ShowAt(container);
        }
    }

    /// <summary>Draws the realized rows again (playback, copied state, last-row divider).</summary>
    private void RenderRows()
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (List.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: FrameworkElement view })
            {
                BindRow(items[i], view, i == items.Count - 1);
            }
        }

        if (DetailHost.Visibility == Visibility.Visible && DetailHost.Child == detail)
        {
            detail?.Render();
        }
    }

    // MARK: - Text

    internal string TitleFor(RecordingRowItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Title))
        {
            return item.Title;
        }

        var key = item.Kind switch
        {
            RecordingRowKind.Translation => "RowTitle_Translation",
            RecordingRowKind.Meeting => "RowTitle_Meeting",
            RecordingRowKind.MeetingTranslation => "RowTitle_MeetingTranslation",
            RecordingRowKind.FileTranscription => "RowTitle_File",
            _ => "RowTitle_Voice",
        };
        return string.Format(culture, Strings[key], RecordingRowRules.TimeRange(item, TimeZoneInfo.Local));
    }

    internal string TypeName(RecordingRowKind kind) => Strings[kind switch
    {
        RecordingRowKind.Translation => "Type_Translation",
        RecordingRowKind.Meeting => "Type_Meeting",
        RecordingRowKind.MeetingTranslation => "Type_MeetingTranslation",
        RecordingRowKind.FileTranscription => "Type_File",
        _ => "Type_Voice",
    }];

    /// <summary>"Today, HH:mm", "Yesterday", a short weekday, else a short date, in the app language's culture.</summary>
    internal string DayText(DateTimeOffset created)
    {
        var local = created.ToLocalTime().DateTime;
        return RecordingRowRules.DayKind(local, DateTime.Now) switch
        {
            RecordingDayKind.Today => string.Format(culture, Strings["Day_Today"], local.ToString("HH:mm", culture)),
            RecordingDayKind.Yesterday => Strings["Day_Yesterday"],
            RecordingDayKind.Weekday => culture.DateTimeFormat.GetAbbreviatedDayName(local.DayOfWeek),
            _ => local.ToString("d", culture),
        };
    }

    /// <summary>Detail meta line date: medium date and short time in the app language ("7 Dec 2026, 14:05").</summary>
    internal string DateText(DateTimeOffset at) => at.ToLocalTime().ToString("d MMM yyyy, HH:mm", culture);

    internal string TimeText(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm", culture);

    // MARK: - Actions

    internal bool IsCopied(Guid id) => copiedId == id;

    /// <summary>A chapter or the detail slider: play the recording from <paramref name="seconds"/>.</summary>
    internal async void PlayFrom(RecordingRowItem item, double seconds)
    {
        if (services.Recordings.AudioPath(item.Id) is string path)
        {
            await Player.PlayFromAsync(item.Id, path, seconds);
        }
    }

    /// <summary>"Save transcript as TXT…": the transcript as shown, UTF-8, the title as the file name.</summary>
    internal async Task SaveTranscriptAsync(RecordingRowItem item)
    {
        if (string.IsNullOrEmpty(item.TranscriptText) || XamlRoot is null)
        {
            return;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. TitleFor(item).Select(c => invalid.Contains(c) ? '-' : c)]);
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(XamlRoot.ContentIslandEnvironment.AppWindowId)
        {
            SuggestedFileName = name,
        };
        picker.FileTypeChoices.Add("TXT", [".txt"]);
        try
        {
            if (await picker.PickSaveFileAsync() is { } result)
            {
                await File.WriteAllTextAsync(result.Path, item.TranscriptText);
                Log.Ui.Info($"transcript saved chars={item.TranscriptText.Length}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Log.Ui.Warning($"transcript save failed {Log.Error(ex)}");
        }
    }

    internal async void TogglePlayback(RecordingRowItem item)
    {
        if (services.Recordings.AudioPath(item.Id) is not string path)
        {
            return;
        }

        await Player.ToggleAsync(item.Id, path);
    }

    internal void Copy(RecordingRowItem item)
    {
        if (string.IsNullOrEmpty(item.TranscriptText) || !services.Clipboard.SetText(item.TranscriptText))
        {
            return;
        }

        copiedId = item.Id;
        copiedTimer.Stop();
        copiedTimer.Start();
        RenderRows();
    }

    internal async Task ProcessAsync(RecordingRowItem item) => await Run(() => services.Recordings.ProcessAsync(item.Id), "process");

    internal async Task SaveAudioOnlyAsync(RecordingRowItem item) => await Run(() => services.Recordings.SaveAudioOnlyAsync(item.Id), "save audio");

    internal async Task ConfirmDiscardAsync(RecordingRowItem item)
    {
        var dialog = Dialog(Strings["Discard_Title"], new TextBlock { Text = Strings["Discard_Body"], TextWrapping = TextWrapping.Wrap }, Strings["Discard_Confirm"]);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            if (Player.CurrentId == item.Id)
            {
                Player.Stop();
            }

            await Run(() => services.Recordings.DiscardAsync(item.Id), "discard");
        }
    }

    /// <summary>Spec 05 section 3.6: confirm, Delete on the left, Cancel on the right and default (Enter does not delete).</summary>
    internal async Task ConfirmDeleteAsync(IReadOnlyList<RecordingRowItem> selection)
    {
        var deletable = selection.Where(RecordingRowRules.CanDelete).ToList();
        if (deletable.Count == 0)
        {
            return;
        }

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(new TextBlock { Text = Strings["Delete_Body"], TextWrapping = TextWrapping.Wrap });
        var list = new StackPanel { Spacing = 4 };
        foreach (var item in deletable)
        {
            list.Children.Add(new TextBlock
            {
                Text = $"{TitleFor(item)} · {DayText(item.CreatedAt)}",
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        var scroller = new ScrollViewer { Content = list, MaxHeight = 220 };
        AutomationProperties.SetAutomationId(scroller, "recordings.delete.list");
        body.Children.Add(scroller);

        var dialog = Dialog(Strings["Delete_Title"], body, Strings["Delete_Confirm"]);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var ids = deletable.Select(i => i.Id).ToList();
        if (Player.CurrentId is Guid playing && ids.Contains(playing))
        {
            Player.Stop();
        }

        try
        {
            await services.Recordings.DeleteAsync(ids);
            Log.Ui.Info($"recordings deleted count={ids.Count}");
        }
        catch (Exception ex)
        {
            Log.Ui.Warning($"recordings delete failed count={ids.Count} {Log.Error(ex)}");
            var failed = Dialog(Strings["Delete_Failed"], null, null);
            failed.CloseButtonText = Strings["Dialog_OK"];
            await failed.ShowAsync();
        }
    }

    private ContentDialog Dialog(string title, object? content, string? primary)
    {
        // Spec 05 section 6.3: primary on the left, Cancel on the right; destructive actions default to Cancel.
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = title,
            Content = content,
            CloseButtonText = Strings["Dialog_Cancel"],
            DefaultButton = ContentDialogButton.Close,
            Width = 420,
        };
        if (primary is not null)
        {
            dialog.PrimaryButtonText = primary;
        }

        return dialog;
    }

    private static async Task Run(Func<Task> action, string what)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.Ui.Warning($"recording action failed action={Log.Public(what)} {Log.Error(ex)}");
        }
    }

    private void OnListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (RecordingOf(List.SelectedItem) is not { } item)
        {
            return;
        }

        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        switch (e.Key)
        {
            case VirtualKey.Enter:
                e.Handled = true;
                OpenDetail(item.Id);
                break;
            case VirtualKey.Escape when DetailHost.Visibility == Visibility.Visible:
                e.Handled = true;
                CloseDetail();
                break;
            case VirtualKey.Space:
                if (item.HasPlayableAudio)
                {
                    TogglePlayback(item);
                }

                e.Handled = true;
                break;
            case VirtualKey.Delete:
                e.Handled = true;
                _ = ConfirmDeleteAsync(selectedIds.Count > 1 ? SelectedRows() : [item]); // P9: the whole selection
                break;
            case VirtualKey.C when ctrl:
                e.Handled = true;
                if (RecordingRowRules.PrimaryAction(item) == RecordingPrimaryAction.Copy)
                {
                    Copy(item);
                }

                break;
        }
    }
}
