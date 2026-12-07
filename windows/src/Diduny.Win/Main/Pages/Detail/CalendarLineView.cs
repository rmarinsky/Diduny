using System.Globalization;
using Diduny.Win.Calendar;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Diduny.Win.Main.Pages.Detail;

// Port of: RecordingDetailView calendar line (Diduny/Features/Recordings/RecordingDetailView.swift:214-327).
/// <summary>
/// The detail's calendar line (spec 12 section 6.3): linked ("Event: %@, %@." + Detach, Open meeting link), same time
/// ("At the same time: %@." + Attach), candidates ("Which meeting was this?"), or "No calendar event." + "Find one".
/// Attach and detach show "Attached to %@." / "Detached from %@." with Undo. The host sets <see cref="Source"/>; while it
/// is null (no calendar), there is no line. UI thread only.
/// </summary>
internal sealed class CalendarLineView : StackPanel
{
    // The last attach / detach per recording, so the banner survives the detail's redraw after the library changes.
    private static readonly Dictionary<Guid, (string Text, CalendarMeeting? Previous)> Banners = [];

    private readonly Guid recordingId;
    private readonly Localizer s;
    private readonly ICalendarLineSource source;
    private string? findResult;

    private CalendarLineView(Guid recordingId, Localizer strings, ICalendarLineSource source)
    {
        this.recordingId = recordingId;
        s = strings;
        this.source = source;
        Spacing = 6;
        AutomationProperties.SetAutomationId(this, "recordings.detail.calendar");
        Loaded += (_, _) => Build();
        ActualThemeChanged += (_, _) => Build();
    }

    /// <summary>P7 B: set by the host when the calendar block is composed.</summary>
    public static ICalendarLineSource? Source { get; set; }

    /// <summary>Adds the line for the recording, when there is one to show.</summary>
    public static void AddTo(Panel content, Guid recordingId, Localizer strings)
    {
        if (Source is not { } source || source.State(recordingId) is CalendarLineState.Hidden)
        {
            return;
        }

        content.Children.Add(new CalendarLineView(recordingId, strings, source));
    }

    /// <summary>
    /// "Detach from event" in the detail's More menu, after "Save transcript as TXT…" (spec 12 sections 6.3, 9.5), only
    /// for a linked recording. The line shows "Detached from %@." with Undo, as its own Detach button does.
    /// </summary>
    public static void AddDetachMenuItem(MenuFlyout menu, Guid recordingId, Localizer strings)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(strings);
        if (Source is not { } source || source.State(recordingId) is not CalendarLineState.Linked linked)
        {
            return;
        }

        var item = new MenuFlyoutItem { Text = strings["Day_DetachFromEvent"] };
        AutomationProperties.SetAutomationId(item, "recordings.detail.detachFromEvent");
        item.Click += async (_, _) =>
        {
            // Set first: the library change redraws the detail before the save returns.
            Banners[recordingId] = (string.Format(CultureInfo.CurrentCulture, strings["Reminder_DetachedFrom"], linked.Meeting.Title), linked.Meeting);
            if (!await source.LinkAsync(recordingId, null))
            {
                Banners.Remove(recordingId);
                Core.Logging.Log.Ui.Warning($"recording detach from the More menu not saved");
            }
        };
        menu.Items.Add(item);
    }

    private Brush Brush(string key) => ThemeBrushes.Get(this, key);

    private void Build()
    {
        Children.Clear();
        var state = source.State(recordingId);
        switch (state)
        {
            case CalendarLineState.Linked linked:
                Children.Add(Text(Format("Reminder_LineEvent", linked.Meeting.Title, source.TimeRange(linked.Meeting))));
                var buttons = Row();
                buttons.Children.Add(Chip(s["Reminder_Detach"], "recordings.detail.calendar.detach", () => _ = ChangeAsync(null, linked.Meeting)));
                if (linked.Meeting.MeetingUrl is { } url)
                {
                    buttons.Children.Add(Chip(s["Reminder_OpenMeetingLink"], "recordings.detail.calendar.openLink", () => source.OpenMeetingLink(url)));
                }

                Children.Add(buttons);
                break;
            case CalendarLineState.SameTime same:
                Children.Add(Text(Format("Reminder_LineSameTime", same.Meeting.Title)));
                var attach = Row();
                attach.Children.Add(Chip(s["Reminder_Attach"], "recordings.detail.calendar.attach", () => _ = ChangeAsync(same.Meeting, null)));
                Children.Add(attach);
                break;
            case CalendarLineState.Candidates candidates:
                Children.Add(Text(s["Reminder_LineWhich"]));
                var choices = new StackPanel { Spacing = 6 };
                foreach (var candidate in candidates.Meetings)
                {
                    choices.Children.Add(Chip($"{candidate.Title} · {source.TimeRange(candidate)}", "recordings.detail.calendar.candidate", () => _ = ChangeAsync(candidate, null)));
                }

                Children.Add(choices);
                break;
            case CalendarLineState.Nothing:
                Children.Add(Text(findResult ?? s["Reminder_LineNone"]));
                var find = Row();
                find.Children.Add(Chip(s["Reminder_FindOne"], "recordings.detail.calendar.find", () => _ = FindAsync()));
                Children.Add(find);
                break;
        }

        if (Banners.TryGetValue(recordingId, out var banner))
        {
            var line = Row();
            line.Children.Add(Text(banner.Text));
            line.Children.Add(Chip(s["Reminder_Undo"], "recordings.detail.calendar.undo", () =>
            {
                Banners.Remove(recordingId);
                _ = ChangeAsync(banner.Previous, null, undo: true);
            }));
            Children.Add(line);
        }
    }

    private async Task FindAsync()
    {
        var found = await source.FindAsync(recordingId);
        if (found is null)
        {
            findResult = s["Reminder_LineReadFailed"];
        }
        else if (found.Count == 0)
        {
            findResult = s["Reminder_LineNoOverlap"];
        }
        else if (found.Count == 1)
        {
            await ChangeAsync(found[0], null);
            return;
        }
        else
        {
            Children.Clear();
            Children.Add(Text(s["Reminder_LineWhich"]));
            foreach (var candidate in found)
            {
                Children.Add(Chip($"{candidate.Title} · {source.TimeRange(candidate)}", "recordings.detail.calendar.candidate", () => _ = ChangeAsync(candidate, null)));
            }

            return;
        }

        Build();
    }

    /// <summary>Attach (<paramref name="meeting"/>) or detach (null, with the <paramref name="previous"/> event for Undo).</summary>
    private async Task ChangeAsync(CalendarMeeting? meeting, CalendarMeeting? previous, bool undo = false)
    {
        var saved = await source.LinkAsync(recordingId, meeting);
        if (!saved)
        {
            Banners.Remove(recordingId);
            Children.Add(Text(s[meeting is null ? "Reminder_LinkRemoveFailed" : "Reminder_LinkSaveError"]));
            return;
        }

        if (undo)
        {
            Banners.Remove(recordingId);
        }
        else if (meeting is not null)
        {
            Banners[recordingId] = (Format("Reminder_AttachedTo", meeting.Title), null);
        }
        else if (previous is not null)
        {
            Banners[recordingId] = (Format("Reminder_DetachedFrom", previous.Title), previous);
        }

        findResult = null;
        Build();
    }

    private string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, s[key], args);

    private TextBlock Text(string value) => new()
    {
        Text = value,
        FontSize = 12.5,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Brush("SecondaryTextBrush"),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal, Spacing = 8 };

    private static Button Chip(string text, string id, Action click)
    {
        var button = new Button { Content = text, Style = (Style)Application.Current.Resources["ChipButtonStyle"] };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => click();
        return button;
    }
}
