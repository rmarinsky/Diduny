using System.Globalization;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Day;
using Diduny.Win.Core.Library.Search;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Main.Controls;
using Diduny.Win.Main.Pages.Recordings;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// Port of: RecordingsDayView (Diduny/Features/RecordingsLibrary/RecordingsDayView.swift), spec 12 section 7.3: a week
/// strip with zoom buttons, then the day on an hour scale (a <see cref="Canvas"/> in a <see cref="ScrollViewer"/>).
/// Events hold their recordings at their real times, unattached recordings sit beside them, dictations are grouped by
/// the zoom level, files are listed under the scale. Drag a recording onto an event to attach it; drag it out to detach.
/// </summary>
// OPEN-QUESTION: Windows choices —
// - No notes-group or event inspector (the Mac opens one): a notes block opens in place; "N more…" shows every row.
//   A click on an event opens its first attached recording.
// - Pinch zoom: precision touchpads send Ctrl + mouse wheel, so Ctrl + wheel covers both [Win input].
// - Selection mode (multi-select) is a later phase (spec 05 section 3.1).
public sealed partial class DayView : Grid
{
    private const double RailInset = 42;
    private const double RowHeight = 24;
    private const double TitleShare = 0.4;
    private const double StackedEventWidth = 260;
    private const double CompactBlockWidth = 170;
    private const string DragFormat = "Diduny.RecordingId";

    private readonly RecordingsPage page;
    private readonly StackPanel weekDays = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly Button previousWeek = new();
    private readonly Button nextWeek = new();
    private readonly Button nowButton = new();
    private readonly Button zoomOut = new();
    private readonly Button zoomIn = new();
    private readonly ScrollViewer scroller = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly StackPanel body = new() { Padding = new Thickness(0, 8, 0, 8) };
    private readonly Canvas rail = new() { AllowDrop = true, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly Border detachHint = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private readonly DispatcherQueueTimer nowTimer;
    private readonly RecordingsDayCache cache = new();
    private readonly HashSet<string> expandedNotes = new(StringComparer.Ordinal);
    private readonly HashSet<string> fullNotes = new(StringComparer.Ordinal);
    private IReadOnlyList<RecordingRowItem> rows = [];
    private IReadOnlyList<CalendarMeeting> dayEvents = [];
    private bool includeEvents = true;
    private DateTimeOffset selectedDay;
    private NotesZoom zoom = NotesZoom.HalfHour;
    private string? dropTarget;
    private Guid? draggingId;
    private bool scrollPending = true;
    private int eventsRequest;

    public DayView(RecordingsPage page)
    {
        this.page = page;
        selectedDay = DayTime.StartOfDay(DateTimeOffset.Now, TimeZoneInfo.Local);
        AutomationProperties.SetAutomationId(this, "recordings.day");
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Week strip and zoom buttons.
        var top = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var strip = new Grid { ColumnSpacing = 2 };
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        IconButton(previousWeek, "", S["Day_PreviousWeek"], "recordings.week.previous", () => MoveWeek(-1));
        strip.Children.Add(previousWeek);
        SetColumn(weekDays, 1);
        strip.Children.Add(weekDays);
        IconButton(nextWeek, "", S["Day_NextWeek"], "recordings.week.next", () => MoveWeek(1));
        SetColumn(nextWeek, 2);
        strip.Children.Add(nextWeek);
        nowButton.Style = (Style)Application.Current.Resources["ChipButtonStyle"];
        nowButton.Content = S["Day_Now"];
        nowButton.Margin = new Thickness(6, 0, 0, 0);
        nowButton.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(nowButton, "recordings.week.now");
        AutomationProperties.SetName(nowButton, S["Day_Now"]);
        ToolTipService.SetToolTip(nowButton, S["Day_NowTooltip"]);
        nowButton.Click += (_, _) => GoToNow();
        SetColumn(nowButton, 3);
        strip.Children.Add(nowButton);
        top.Children.Add(strip);
        var zoomButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        IconButton(zoomOut, "", S["Day_ZoomOut"], "recordings.zoom.out", () => SetZoom(zoom.ZoomedOut()));
        IconButton(zoomIn, "", S["Day_ZoomIn"], "recordings.zoom.in", () => SetZoom(zoom.ZoomedIn()));
        zoomButtons.Children.Add(zoomOut);
        zoomButtons.Children.Add(zoomIn);
        SetColumn(zoomButtons, 1);
        top.Children.Add(zoomButtons);
        Children.Add(top);

        body.Children.Add(rail);
        scroller.Content = body;
        var scaleHost = new Grid();
        scaleHost.Children.Add(scroller);
        scaleHost.Children.Add(detachHint);
        SetRow(scaleHost, 1);
        Children.Add(scaleHost);

        // Outside every event: a recording dragged out of its own event detaches; anything else springs back.
        rail.DragOver += OnRailDragOver;
        rail.DragLeave += (_, _) => SetDetachHint(false);
        rail.Drop += OnRailDrop;
        scroller.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnWheel), handledEventsToo: true);
        scroller.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5)
            {
                Render();
            }
        };

        nowTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        nowTimer.Interval = TimeSpan.FromSeconds(30);
        nowTimer.Tick += (_, _) =>
        {
            if (IsToday)
            {
                Render();
            }
        };
        Loaded += (_, _) => nowTimer.Start();
        Unloaded += (_, _) => nowTimer.Stop();
        ActualThemeChanged += (_, _) => Render();
    }

    private Localizer S => page.Strings;

    private CultureInfo Culture => page.Culture;

    private static FontFamily IconFont => (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"];

    private bool IsToday => selectedDay == DayTime.StartOfDay(DateTimeOffset.Now, TimeZoneInfo.Local);

    /// <summary>New rows from the page (already filtered by segment and calendars).</summary>
    public void Show(IReadOnlyList<RecordingRowItem> matching, bool includeEvents)
    {
        var eventsChanged = this.includeEvents != includeEvents;
        rows = matching;
        this.includeEvents = includeEvents;
        if (eventsChanged)
        {
            ReloadEvents();
        }
        else if (dayEvents.Count == 0 && eventsRequest == 0)
        {
            ReloadEvents();
        }

        Render();
    }

    /// <summary>Reads the day's events, midnight to midnight, only for All and Meetings (spec 12 section 7.1).</summary>
    public async void ReloadEvents()
    {
        var request = ++eventsRequest;
        if (!includeEvents || page.CalendarConnection is not { IsConnected: true } connection)
        {
            dayEvents = [];
            Render();
            return;
        }

        var from = selectedDay;
        var to = DayTime.AddDays(selectedDay, 1, TimeZoneInfo.Local);
        try
        {
            var read = await connection.ReadMeetingsAsync(from, to, CancellationToken.None);
            if (request == eventsRequest)
            {
                dayEvents = read;
                Render();
            }
        }
        catch (Exception ex) when (ex is CalendarReadException or HttpRequestException or OperationCanceledException)
        {
            // The day keeps its recordings and the events stored in linked rows.
            Log.Ui.Warning($"day events read failed {Log.Error(ex)}");
        }
    }

    /// <summary>"Now": today, with the current time about a third from the top (Ctrl+T).</summary>
    public void GoToNow()
    {
        SetDay(DateTimeOffset.Now);
        scrollPending = true;
        Render();
    }

    private void SetDay(DateTimeOffset day)
    {
        var start = DayTime.StartOfDay(day, TimeZoneInfo.Local);
        if (start == selectedDay)
        {
            return;
        }

        selectedDay = start;
        scrollPending = true;
        expandedNotes.Clear();
        fullNotes.Clear();
        ReloadEvents();
        Render();
    }

    private void MoveWeek(int weeks) => SetDay(DayTime.AddDays(selectedDay, weeks * 7, TimeZoneInfo.Local));

    private void SetZoom(NotesZoom? next)
    {
        if (next is { } value && value != zoom)
        {
            zoom = value;
            Render();
        }
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control))
        {
            return;
        }

        var delta = e.GetCurrentPoint(scroller).Properties.MouseWheelDelta;
        SetZoom(delta > 0 ? zoom.ZoomedIn() : zoom.ZoomedOut());
        e.Handled = true;
    }

    // MARK: - Render

    /// <summary>Draws the week strip and the day again.</summary>
    public void Render()
    {
        var recordings = rows.Select(RecordingRowSource.Of).ToList();
        cache.Update(new RecordingsDayCache.Inputs(selectedDay, recordings, dayEvents, [], zoom));
        var day = cache.Day;
        RenderWeek();
        zoomOut.IsEnabled = zoom.ZoomedOut() is not null;
        zoomIn.IsEnabled = zoom.ZoomedIn() is not null;

        while (body.Children.Count > 1)
        {
            body.Children.RemoveAt(1);
        }

        rail.Children.Clear();
        var today = IsToday;
        var width = Math.Max(0, scroller.ActualWidth - 16);
        if (today || day.Items.Count > 0)
        {
            DrawRail(day, width, today ? RecordingsDayScroll.MinuteOfDay(DateTimeOffset.Now) : null);
            rail.Visibility = Visibility.Visible;
        }
        else
        {
            rail.Height = 0;
            rail.Visibility = Visibility.Collapsed;
            if (day.Files.Count == 0)
            {
                body.Children.Add(new TextBlock
                {
                    Text = S["Day_Empty"],
                    FontSize = 13,
                    Foreground = Brush("SecondaryTextBrush"),
                    Margin = new Thickness(8, 24, 8, 24),
                });
            }
        }

        if (day.Files.Count > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = S["Day_FilesHeader"],
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush("SecondaryTextBrush"),
                Margin = new Thickness(8, 12, 8, 4),
            });
            foreach (var file in day.Files)
            {
                body.Children.Add(FileRow(file));
            }
        }

        if (scrollPending && width > 0)
        {
            scrollPending = false;
            ScrollForDay(day, today);
        }
    }

    private void RenderWeek()
    {
        weekDays.Children.Clear();
        var withRecordings = RecordingsWeek.DaysWithRecordings(page.AllRows.Select(RecordingRowSource.Of));
        foreach (var date in RecordingsWeek.Days(selectedDay, Culture.DateTimeFormat.FirstDayOfWeek))
        {
            var local = date.ToLocalTime();
            var isOn = date == selectedDay;
            var has = withRecordings.Contains(DateOnly.FromDateTime(local.DateTime));
            var label = new StackPanel { Spacing = 0 };
            var foreground = isOn ? new SolidColorBrush(Microsoft.UI.Colors.White) : Brush(has ? "TextBrush" : "SecondaryTextBrush");
            label.Children.Add(new TextBlock { Text = Culture.DateTimeFormat.GetAbbreviatedDayName(local.DayOfWeek), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Foreground = foreground });
            label.Children.Add(new TextBlock { Text = local.Day.ToString(Culture), FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Foreground = foreground });
            var button = new Button
            {
                Content = label,
                MinWidth = 38,
                Padding = new Thickness(6, 3, 6, 3),
                CornerRadius = (CornerRadius)Application.Current.Resources["SidebarRowRadius"],
                Background = isOn ? Brush("AccentFillBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            AutomationProperties.SetName(button, local.ToString("D", Culture));
            AutomationProperties.SetAutomationId(button, "recordings.week.day");
            if (isOn)
            {
                AutomationProperties.SetItemStatus(button, "selected");
            }

            var target = date;
            button.Click += (_, _) => SetDay(target);
            weekDays.Children.Add(button);
        }

    }

    private void ScrollForDay(RecordingsDay day, bool today)
    {
        var now = today ? RecordingsDayScroll.MinuteOfDay(DateTimeOffset.Now) : (double?)null;
        if (RecordingsDayScroll.TargetMinute(day.Items, now) is not double minute)
        {
            return;
        }

        var placement = currentPlacement;
        if (placement is null)
        {
            return;
        }

        var target = today ? minute : Math.Max(0, minute - 10);
        var y = RecordingsDayPlacement.Y(target, placement.StartHour, placement.HourHeight) + 8;
        var offset = today ? y - (scroller.ViewportHeight * RecordingsDayScroll.NowAnchor) : y;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => scroller.ChangeView(null, Math.Max(0, offset), null, disableAnimation: false));
    }

    private RecordingsDayPlacement? currentPlacement;

    private void DrawRail(RecordingsDay day, double width, double? nowMinute)
    {
        var railWidth = Math.Max(0, width - RailInset - 6);
        var hourHeight = zoom.HourHeight();
        var placement = RecordingsDayPlacement.Place(day.Items, hourHeight, width: railWidth, nowMinute: nowMinute);
        currentPlacement = placement;
        rail.Width = width;
        rail.Height = placement.Height;
        var byId = day.Items.ToDictionary(i => i.Id, StringComparer.Ordinal);

        foreach (var line in placement.Hours)
        {
            var rule = new Border { Width = railWidth, Height = 1, Background = Brush("LineBrush") };
            Canvas.SetLeft(rule, RailInset);
            Canvas.SetTop(rule, line.Y);
            rail.Children.Add(rule);
            var label = new TextBlock
            {
                Text = line.Hour.ToString(CultureInfo.InvariantCulture) + ":00",
                FontSize = 11,
                Foreground = Brush("SecondaryTextBrush"),
            };
            Canvas.SetTop(label, line.Y - 7);
            rail.Children.Add(label);
        }

        foreach (var frame in placement.Frames)
        {
            if (!byId.TryGetValue(frame.Id, out var item))
            {
                continue;
            }

            var gap = frame.Columns > 1 ? 4 : 0;
            var columnWidth = railWidth / frame.Columns;
            var blockWidth = Math.Max(0, columnWidth - gap);
            var expanded = ExpandedHeight(item);
            var block = Block(item, blockWidth, frame, day);
            block.Width = blockWidth;
            block.Height = Math.Max(frame.Height, expanded ?? 0);
            Canvas.SetLeft(block, RailInset + (columnWidth * frame.Column));
            Canvas.SetTop(block, frame.Top);
            // An open notes list floats over what follows; the times underneath stay true.
            Canvas.SetZIndex(block, expanded is null ? 0 : 1);
            rail.Children.Add(block);
        }

        if (nowMinute is double now)
        {
            var y = RecordingsDayPlacement.Y(now, placement.StartHour, placement.HourHeight);
            var line = new Border { Width = railWidth + RailInset, Height = 2, Background = Brush("AccentBrush"), IsHitTestVisible = false };
            AutomationProperties.SetAutomationId(line, "recordings.day.now");
            AutomationProperties.SetName(line, S["Day_Now"]);
            Canvas.SetTop(line, y - 1);
            Canvas.SetZIndex(line, 3);
            rail.Children.Add(line);
            var capsule = new Border
            {
                Background = Brush("AccentFillBrush"),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(4, 0, 4, 1),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = DateTimeOffset.Now.ToString("t", Culture),
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                },
            };
            AutomationProperties.SetAccessibilityView(capsule, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            Canvas.SetLeft(capsule, 2);
            Canvas.SetTop(capsule, y - 8);
            Canvas.SetZIndex(capsule, 4);
            rail.Children.Add(capsule);
        }

        foreach (var more in placement.Overflow)
        {
            var chip = OverflowChip([.. more.Ids.Where(byId.ContainsKey).Select(id => byId[id])]);
            Canvas.SetLeft(chip, RailInset + railWidth - 34);
            Canvas.SetTop(chip, more.Top);
            Canvas.SetZIndex(chip, 2);
            rail.Children.Add(chip);
        }
    }

    /// <summary>The height an open notes group needs for its rows, or null when it is closed.</summary>
    private double? ExpandedHeight(DayItem item)
    {
        if (item is not DayItem.NotesItem notes || !expandedNotes.Contains(notes.Group.Key))
        {
            return null;
        }

        var shown = fullNotes.Contains(notes.Group.Key) ? notes.Group.Recordings.Count : Math.Min(notes.Group.Recordings.Count, NotesGroupRows.ShownWhenLong + 1);
        return 40 + (shown * RowHeight);
    }

    private FrameworkElement Block(DayItem item, double width, DayFrame frame, RecordingsDay day) => item switch
    {
        DayItem.EventItem e => EventBlock(e, width),
        DayItem.NotesItem n => NotesBlock(n.Group, frame),
        DayItem.GroupItem g => GroupBlock(g, width),
        DayItem.RecordingItem r => RecordingBlock(r.Recording, frame, width, day),
        _ => new Border(),
    };

    // MARK: - Blocks

    private Canvas EventBlock(DayItem.EventItem item, double width)
    {
        var ev = item.Event;
        var isOn = ev.Attached.Any(r => r.Id == page.OpenId);
        var hasChildren = ev.Spans.Count > 0;
        // Narrow event: title on top, recordings below it on the time scale; wide: title beside them.
        var stacked = hasChildren && width < StackedEventWidth;
        var titleHeight = stacked ? 34 : 0;
        var childX = stacked ? 0 : hasChildren ? width * TitleShare : width;
        var childRegion = Math.Max(0, width - childX - 3);
        var hourHeight = zoom.HourHeight();
        var (children, overflow) = RecordingsDayPlacement.Fit(
            RecordingsDayPlacement.Children(ev.Spans, item.StartMinute, hourHeight, topInset: titleHeight),
            RecordingsDayPlacement.MaxLanes(childRegion, RecordingsDayPlacement.MinimumChildLaneWidth));
        var byId = ev.Spans.ToDictionary(s => s.Recording.Id.ToString("D").ToUpperInvariant(), s => s.Recording, StringComparer.Ordinal);
        var eventHeight = RecordingsDayPlacement.Heights(item.StartMinute, item.StartMinute + (ev.Meeting.End - ev.Meeting.Start).TotalMinutes, hourHeight).Drawn;

        var canvas = new Canvas { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), AllowDrop = true };
        var surface = new Border
        {
            Width = width,
            Height = eventHeight,
            CornerRadius = new CornerRadius(6),
            Background = Brush(isOn ? "AccentFillBrush" : "BoxBrush"),
            BorderBrush = Brush("AccentBrush"),
            BorderThickness = new Thickness(dropTarget == ev.Key ? 2 : 0),
        };
        canvas.Children.Add(surface);
        var stripe = new Border
        {
            Width = 3,
            Height = Math.Max(0, eventHeight - 6),
            CornerRadius = new CornerRadius(1.5),
            Background = ev.Meeting.CalendarColorRgb is uint rgb ? new SolidColorBrush(ColorOf(rgb)) : Brush("SecondaryTextBrush"),
        };
        Canvas.SetLeft(stripe, 3);
        Canvas.SetTop(stripe, 3);
        canvas.Children.Add(stripe);

        var foreground = isOn ? new SolidColorBrush(Microsoft.UI.Colors.White) : Brush("TextBrush");
        var title = new StackPanel { Spacing = 1, Padding = new Thickness(10, 4, 4, 0), Width = stacked ? width : childX };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        line.Children.Add(new TextBlock
        {
            Text = ev.Meeting.Title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = stacked || !hasChildren ? 2 : 4,
        });
        AddStateMark(line, RecordingsProcessing.Of(ev.Attached), isOn);
        title.Children.Add(line);
        if (ev.Attached.Count == 0)
        {
            title.Children.Add(new TextBlock { Text = S["Day_NotRecorded"], FontSize = 11, Foreground = isOn ? foreground : Brush("SecondaryTextBrush"), MaxLines = 1 });
        }

        var titleClip = new Border { Child = title, MaxHeight = stacked ? titleHeight : eventHeight };
        canvas.Children.Add(titleClip);

        foreach (var child in children)
        {
            if (!byId.TryGetValue(child.Id, out var recording))
            {
                continue;
            }

            var laneWidth = childRegion / child.Columns;
            var element = ChildBlock(recording, child);
            element.Width = Math.Max(0, laneWidth - (child.Columns > 1 ? 2 : 0));
            element.Height = child.Height;
            Canvas.SetLeft(element, childX + (stacked ? 6 : 0) + (laneWidth * child.Column));
            Canvas.SetTop(element, child.Top);
            canvas.Children.Add(element);
        }

        foreach (var more in overflow)
        {
            var chip = OverflowChip([.. more.Ids.Where(byId.ContainsKey).Select(id => (DayItem)new DayItem.RecordingItem(byId[id], 0, 0))]);
            Canvas.SetLeft(chip, Math.Max(0, width - 34));
            Canvas.SetTop(chip, more.Top);
            canvas.Children.Add(chip);
        }

        AutomationProperties.SetName(canvas, string.Format(Culture, S["Day_EventName"], ev.Meeting.Title));
        AutomationProperties.SetAutomationId(canvas, "recordings.day.event");
        canvas.Tapped += (_, e) =>
        {
            if (ev.Attached.Count > 0)
            {
                e.Handled = true;
                page.OpenDetail(ev.Attached[0].Id);
            }
        };
        canvas.DragOver += (_, e) =>
        {
            if (DraggedId(e.DataView) is not Guid id)
            {
                return;
            }

            var source = RecordingsDrop.SourceEventKey(id, cache.Day.Items);
            if (RecordingsDrop.Decide(source, ev.Key) is RecordingsDrop.Attach)
            {
                e.AcceptedOperation = DataPackageOperation.Link;
                e.DragUIOverride.Caption = string.Format(Culture, S["Day_AttachTo"], ev.Meeting.Title);
                e.Handled = true;
                SetDetachHint(false);
                if (dropTarget != ev.Key)
                {
                    dropTarget = ev.Key;
                    surface.BorderThickness = new Thickness(2);
                }
            }
        };
        canvas.DragLeave += (_, _) =>
        {
            if (dropTarget == ev.Key)
            {
                dropTarget = null;
                surface.BorderThickness = new Thickness(0);
            }
        };
        canvas.Drop += async (_, e) =>
        {
            e.Handled = true;
            dropTarget = null;
            draggingId = null;
            if (DraggedId(e.DataView) is Guid id
                && RecordingsDrop.Decide(RecordingsDrop.SourceEventKey(id, cache.Day.Items), ev.Key) is RecordingsDrop.Attach)
            {
                await page.AttachAsync(id, ev.Meeting);
            }

            Render();
        };
        return canvas;
    }

    /// <summary>A recording inside an event, as tall as it lasts.</summary>
    private Grid ChildBlock(Recording recording, DayFrame frame)
    {
        var isOn = page.OpenId == recording.Id;
        var foreground = isOn ? new SolidColorBrush(Microsoft.UI.Colors.White) : Brush("TextBrush");
        var stack = new StackPanel { Spacing = 0, Padding = new Thickness(7, 3, 4, 2) };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        line.Children.Add(new TextBlock { Text = Time(recording.CreatedAt), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = foreground, MaxLines = 1 });
        AddStateMark(line, RecordingsProcessing.Of(recording), isOn);
        stack.Children.Add(line);
        if (frame.Height >= 40)
        {
            stack.Children.Add(new TextBlock { Text = DetailLine(recording), FontSize = 11, Foreground = isOn ? foreground : Brush("SecondaryTextBrush"), MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
        }

        var block = new Grid { CornerRadius = new CornerRadius(5), Background = Brush(isOn ? "AccentFillBrush" : "CardBrush") };
        block.Children.Add(stack);
        AddTrueSpanBar(block, frame);
        MakeRecordingInteractive(block, recording, Title(recording) + ", " + Time(recording.CreatedAt), "recordings.day.attached", null);
        return block;
    }

    private Grid RecordingBlock(Recording recording, DayFrame frame, double width, RecordingsDay day)
    {
        var isOn = page.OpenId == recording.Id;
        var overlap = RecordingsDay.OverlappingEvents(recording, day.Items);
        var foreground = isOn ? new SolidColorBrush(Microsoft.UI.Colors.White) : Brush("TextBrush");
        var grid = new Grid
        {
            ColumnSpacing = 6,
            Padding = new Thickness(7, 3, 7, 3),
            CornerRadius = new CornerRadius(6),
            Background = Brush(isOn ? "AccentFillBrush" : "CardBrush"),
            BorderBrush = Brush("LineBrush"),
            BorderThickness = new Thickness(isOn ? 0 : 1),
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var stack = new StackPanel { Spacing = 0 };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        line.Children.Add(new TextBlock
        {
            Text = Title(recording),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground,
            MaxLines = frame.Height >= 44 ? 2 : 1,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        AddStateMark(line, RecordingsProcessing.Of(recording), isOn);
        stack.Children.Add(line);
        if (frame.Height >= 40)
        {
            stack.Children.Add(new TextBlock { Text = DetailLine(recording), FontSize = 11, Foreground = isOn ? foreground : Brush("SecondaryTextBrush"), MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
        }

        grid.Children.Add(stack);
        if (overlap.Count > 0)
        {
            var target = overlap[0];
            var attach = new Button
            {
                Padding = new Thickness(6, 2, 6, 2),
                MinHeight = 0,
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(5),
                Background = Brush("TintBrush"),
                Foreground = Brush("AccentTextBrush"),
                BorderThickness = new Thickness(0),
                Content = width < CompactBlockWidth
                    ? new FontIcon { Glyph = "", FontSize = 10, FontFamily = IconFont }
                    : new TextBlock { Text = S["Day_Attach"], FontSize = 11, FontWeight = FontWeights.SemiBold },
            };
            var name = string.Format(Culture, S["Day_AttachTo"], target.Title);
            AutomationProperties.SetName(attach, name);
            AutomationProperties.SetAutomationId(attach, "recordings.day.attach");
            ToolTipService.SetToolTip(attach, name);
            attach.Click += async (_, _) => await page.AttachAsync(recording.Id, target);
            SetColumn(attach, 1);
            grid.Children.Add(attach);
        }

        var host = new Grid();
        host.Children.Add(grid);
        AddTrueSpanBar(host, frame);
        MakeRecordingInteractive(host, recording, Title(recording) + ", " + Time(recording.CreatedAt), "recordings.day.recording", overlap.Count > 0 ? overlap[0] : null);
        return host;
    }

    private Grid NotesBlock(DayNotesGroup group, DayFrame frame)
    {
        var expanded = expandedNotes.Contains(group.Key);
        var isOn = group.Recordings.Any(r => r.Id == page.OpenId);
        var foreground = isOn ? new SolidColorBrush(Microsoft.UI.Colors.White) : Brush("TextBrush");
        var count = string.Format(Culture, S["Day_Dictations"], group.Recordings.Count);
        var stack = new StackPanel { Spacing = 3, Padding = new Thickness(7, 3, 7, 3) };
        var header = new Grid { ColumnSpacing = 6, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var chevron = new FontIcon
        {
            Glyph = "",
            FontSize = 9,
            FontFamily = IconFont,
            Foreground = foreground,
            Width = 14,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 3, 0, 0),
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = new RotateTransform { Angle = expanded ? 90 : 0 },
        };
        header.Children.Add(chevron);
        var labels = new StackPanel { Spacing = 0 };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        line.Children.Add(new TextBlock { Text = count, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = foreground, MaxLines = 1 });
        AddStateMark(line, RecordingsProcessing.Of(group.Recordings), isOn);
        labels.Children.Add(line);
        if (frame.Height >= 40 || expanded)
        {
            var total = group.Recordings.Sum(r => r.DurationSeconds);
            labels.Children.Add(new TextBlock
            {
                Text = $"{Time(group.Recordings[0].CreatedAt)}-{Time(group.Recordings[^1].CreatedAt)}, {RecordingRowRules.DurationText(total)}",
                FontSize = 11,
                Foreground = isOn ? foreground : Brush("SecondaryTextBrush"),
                MaxLines = 1,
            });
        }

        SetColumn(labels, 1);
        header.Children.Add(labels);
        stack.Children.Add(header);
        if (expanded)
        {
            var (shown, hidden) = fullNotes.Contains(group.Key) ? (group.Recordings, 0) : NotesGroupRows.Visible(group.Recordings);
            foreach (var note in shown)
            {
                var child = ChildBlock(note, new DayFrame(note.Id.ToString(), 0, 21, 21, 0, 1));
                child.Height = 21;
                stack.Children.Add(child);
            }

            if (hidden > 0)
            {
                var more = new HyperlinkButton
                {
                    Content = string.Format(Culture, S["Day_MoreInInspector"], hidden),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Padding = new Thickness(0),
                    Height = 21,
                    Foreground = isOn ? foreground : Brush("AccentTextBrush"),
                };
                more.Click += (_, _) =>
                {
                    fullNotes.Add(group.Key);
                    Render();
                };
                stack.Children.Add(more);
            }
        }

        var block = new Grid { CornerRadius = new CornerRadius(6), Background = Brush(isOn ? "AccentFillBrush" : "BoxBrush") };
        block.Children.Add(stack);
        if (!expanded)
        {
            AddTrueSpanBar(block, frame);
        }

        AutomationProperties.SetName(header, count);
        AutomationProperties.SetAutomationId(block, "recordings.day.notes");
        header.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (!expandedNotes.Remove(group.Key))
            {
                expandedNotes.Add(group.Key);
            }

            Render();
        };
        header.IsTabStop = true;
        header.KeyDown += (_, e) =>
        {
            if (e.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space)
            {
                e.Handled = true;
                if (!expandedNotes.Remove(group.Key))
                {
                    expandedNotes.Add(group.Key);
                }

                Render();
            }
        };
        return block;
    }

    /// <summary>A group of recordings (P9). Drawn simply until groups exist on Windows.</summary>
    private Grid GroupBlock(DayItem.GroupItem item, double width)
    {
        var block = new Grid { CornerRadius = new CornerRadius(6), Background = Brush("BoxBrush"), Width = width };
        block.Children.Add(new TextBlock { Text = item.Group.Name, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(7, 4, 4, 0), Foreground = Brush("TextBrush"), MaxLines = 4, TextWrapping = TextWrapping.Wrap });
        block.Tapped += (_, _) => page.OpenDetail(item.Group.Recordings[0].Id);
        return block;
    }

    /// <summary>"+N": items that did not fit a readable lane, in a menu that opens them.</summary>
    private Button OverflowChip(IReadOnlyList<DayItem> items)
    {
        var label = string.Format(Culture, S["Day_MoreAtThisTime"], items.Count);
        var chip = new Button
        {
            Content = new TextBlock { Text = "+" + items.Count.ToString(Culture), FontSize = 11, FontWeight = FontWeights.SemiBold },
            Padding = new Thickness(6, 1, 6, 2),
            MinHeight = 0,
            MinWidth = 0,
        };
        AutomationProperties.SetName(chip, label);
        AutomationProperties.SetAutomationId(chip, "recordings.day.overflow");
        ToolTipService.SetToolTip(chip, label);
        var menu = new MenuFlyout();
        foreach (var item in items)
        {
            var entry = new MenuFlyoutItem { Text = MenuTitle(item) };
            var first = item.Recordings.Count > 0 ? item.Recordings[0] : null;
            entry.IsEnabled = first is not null;
            entry.Click += (_, _) =>
            {
                if (first is not null)
                {
                    page.OpenDetail(first.Id);
                }
            };
            menu.Items.Add(entry);
        }

        chip.Flyout = menu;
        return chip;
    }

    private string MenuTitle(DayItem item) => item switch
    {
        DayItem.EventItem e => e.Event.Meeting.Title,
        DayItem.RecordingItem r => Time(r.Recording.CreatedAt) + " " + Title(r.Recording),
        DayItem.NotesItem n => string.Format(Culture, S["Day_Dictations"], n.Group.Recordings.Count),
        DayItem.GroupItem g => g.Group.Name,
        _ => string.Empty,
    };

    private Border FileRow(Recording file)
    {
        var text = new TextBlock
        {
            Text = Time(file.CreatedAt) + "  " + Title(file),
            FontSize = 13,
            Foreground = Brush("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var row = new Border { Padding = new Thickness(8, 4, 8, 4), Child = text, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        row.Tapped += (_, _) => page.OpenDetail(file.Id);
        AutomationProperties.SetName(row, text.Text);
        return row;
    }

    // MARK: - Interaction

    /// <summary>Click opens the detail; drag attaches or detaches; the context menu has Attach / Detach [Win a11y].</summary>
    private void MakeRecordingInteractive(FrameworkElement element, Recording recording, string name, string automationId, CalendarMeeting? overlap)
    {
        AutomationProperties.SetName(element, name);
        AutomationProperties.SetAutomationId(element, automationId);
        element.Tapped += (_, e) =>
        {
            e.Handled = true;
            page.OpenDetail(recording.Id);
        };
        element.IsTabStop = true;
        element.KeyDown += (_, e) =>
        {
            if (e.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space)
            {
                e.Handled = true;
                page.OpenDetail(recording.Id);
            }
        };

        if (RecordingsDay.CanAttachCalendarEvent(recording.Type) && page.Editor is not null)
        {
            element.CanDrag = true;
            element.DragStarting += (_, e) =>
            {
                draggingId = recording.Id;
                e.Data.SetData(DragFormat, recording.Id.ToString("D"));
                e.Data.SetText(Title(recording));
                e.Data.RequestedOperation = DataPackageOperation.Link;
            };
            element.DropCompleted += (_, _) =>
            {
                draggingId = null;
                SetDetachHint(false);
            };
        }

        element.ContextRequested += (_, e) =>
        {
            var menu = new MenuFlyout();
            var sourceKey = RecordingsDrop.SourceEventKey(recording.Id, cache.Day.Items);
            if (page.Editor is not null && sourceKey is not null)
            {
                var detach = new MenuFlyoutItem { Text = S["Day_DetachFromEvent"] };
                detach.Click += async (_, _) => await page.DetachAsync(recording.Id);
                menu.Items.Add(detach);
            }
            else if (page.Editor is not null && overlap is not null)
            {
                var attach = new MenuFlyoutItem { Text = string.Format(Culture, S["Day_AttachTo"], overlap.Title) };
                attach.Click += async (_, _) => await page.AttachAsync(recording.Id, overlap);
                menu.Items.Add(attach);
            }

            if (page.Row(recording.Id) is { } row)
            {
                var before = menu.Items.Count;
                var extra = new MenuFlyout();
                page.AddRowMenuItems(extra.Items, row);
                if (before > 0 && extra.Items.Count > 0)
                {
                    menu.Items.Add(new MenuFlyoutSeparator());
                }

                foreach (var entry in extra.Items.ToList())
                {
                    extra.Items.Remove(entry);
                    menu.Items.Add(entry);
                }
            }

            if (menu.Items.Count == 0)
            {
                return;
            }

            e.Handled = true;
            if (e.TryGetPosition(element, out var point))
            {
                menu.ShowAt(element, point);
            }
            else
            {
                menu.ShowAt(element);
            }
        };
    }

    private static Guid? DraggedId(DataPackageView data)
    {
        if (!data.Contains(DragFormat))
        {
            return null;
        }

        // The page set the value synchronously in DragStarting; reading it back is a completed operation.
        var operation = data.GetDataAsync(DragFormat);
        return operation.Status == Windows.Foundation.AsyncStatus.Completed && Guid.TryParse(operation.GetResults() as string, out var id) ? id : null;
    }

    private void OnRailDragOver(object sender, DragEventArgs e)
    {
        var id = DraggedId(e.DataView) ?? draggingId;
        if (id is not Guid recording)
        {
            return;
        }

        var detaches = RecordingsDrop.Decide(RecordingsDrop.SourceEventKey(recording, cache.Day.Items), null) == RecordingsDrop.Detach;
        e.AcceptedOperation = detaches ? DataPackageOperation.Link : DataPackageOperation.None;
        SetDetachHint(detaches);
    }

    private async void OnRailDrop(object sender, DragEventArgs e)
    {
        SetDetachHint(false);
        var id = DraggedId(e.DataView) ?? draggingId;
        draggingId = null;
        if (id is Guid recording
            && RecordingsDrop.Decide(RecordingsDrop.SourceEventKey(recording, cache.Day.Items), null) == RecordingsDrop.Detach)
        {
            await page.DetachAsync(recording);
        }
    }

    private void SetDetachHint(bool visible)
    {
        if (visible && detachHint.Child is null)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            line.Children.Add(new FontIcon { Glyph = "", FontSize = 12, FontFamily = IconFont, Foreground = Brush("AccentTextBrush") });
            line.Children.Add(new TextBlock { Text = S["Day_DetachHint"], FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brush("AccentTextBrush") });
            detachHint.Child = line;
            detachHint.Padding = new Thickness(10, 5, 10, 5);
            detachHint.CornerRadius = new CornerRadius(12);
            detachHint.Background = Brush("TintBrush");
            AutomationProperties.SetAutomationId(detachHint, "recordings.day.detachHint");
        }

        detachHint.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    // MARK: - Pieces

    /// <summary>Spinner while any of these recordings is transcribed; a warning when one failed.</summary>
    private void AddStateMark(Panel line, RecordingsProcessingState state, bool isOn)
    {
        switch (state)
        {
            case RecordingsProcessingState.Working:
                var ring = new ProgressRing { Width = 10, Height = 10, IsActive = true, Foreground = isOn ? new SolidColorBrush(Microsoft.UI.Colors.White) : Brush("AccentBrush"), VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(ring, S["Day_StatusTranscribing"]);
                line.Children.Add(ring);
                break;
            case RecordingsProcessingState.Failed:
                var mark = new FontIcon { Glyph = "", FontSize = 10, FontFamily = IconFont, Foreground = isOn ? new SolidColorBrush(Microsoft.UI.Colors.White) : Brush("NoBrush"), VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(mark, S["Day_StatusFailed"]);
                line.Children.Add(mark);
                break;
        }
    }

    /// <summary>The real span of a block drawn taller than it lasts.</summary>
    private void AddTrueSpanBar(Panel host, DayFrame frame)
    {
        if (frame.TrueHeight < frame.Height)
        {
            var bar = new Border
            {
                Width = 3,
                Height = Math.Max(2, frame.TrueHeight),
                Background = Brush("AccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
            };
            AutomationProperties.SetAccessibilityView(bar, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            host.Children.Add(bar);
        }
    }

    private string Title(Recording recording) =>
        page.Row(recording.Id) is { } row ? page.TitleFor(row) : RecordingsSearch.DisplayTitle(recording, page.TypeName(recording.Type));

    private string DetailLine(Recording recording) => RecordingsDay.IsVoiceNote(recording)
        ? StatusLine(recording)
        : RecordingRowRules.DurationText(recording.DurationSeconds) + ", " + StatusLine(recording);

    /// <summary>Port of: RecordingsStatusText.short.</summary>
    private string StatusLine(Recording recording) => S[recording.Status switch
    {
        ProcessingStatus.NeedsRecovery => "Day_StatusNeedsRecovery",
        ProcessingStatus.Processing => "Day_StatusTranscribing",
        ProcessingStatus.Failed => "Day_StatusFailed",
        _ when recording.Status.IsInProgressCapture() => "Day_StatusRecording",
        _ when recording.DisplayTranscriptText is not null => "Day_StatusReady",
        _ => "Day_StatusNotTranscribed",
    }];

    private string Time(DateTimeOffset at) => at.ToLocalTime().ToString("t", Culture);

    private static Windows.UI.Color ColorOf(uint rgb) =>
        Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private void IconButton(Button button, string glyph, string name, string id, Action action)
    {
        button.Content = new FontIcon { Glyph = glyph, FontSize = 12, FontFamily = IconFont };
        button.Padding = new Thickness(6);
        button.MinWidth = 0;
        button.MinHeight = 0;
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.BorderThickness = new Thickness(0);
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => action();
    }

    private Brush Brush(string key) => ThemeBrushes.Get(this, key);
}
