using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Reminders;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Detection;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Time;
using Diduny.Win.Native.Input;
using Diduny.Win.Native.Shell;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Calendar;

// Port of: CalendarReminderController wiring and AppDelegate+Calendar (Diduny/App/AppDelegate+Calendar.swift).
/// <summary>
/// The calendar reminders, the join flow, the meeting-ended prompt and the tray calendar block (spec 12 sections 4, 5).
/// It works over <see cref="ICalendarConnection"/>; with no connection (stream A not merged, or no provider) it is inert:
/// no timer, no tray block, no tooltip. UI thread only.
/// </summary>
internal sealed class CalendarReminderComposition : IDisposable, IReminderActions, ICalendarJoinPorts
{
    // Tray command ids (spec 12 section 5.2): above the P6 S4 work and microphone ranges.
    private const uint CmdTimeline = 20000;
    private const uint CmdNext = 20001;
    private const uint CmdRowBase = 20100;
    private const uint RowStride = 8;
    private const uint ActJoin = 0;
    private const uint ActJoinAndRecord = 1;
    private const uint ActCopy = 2;
    private const uint ActRecord = 3;

    private readonly DispatcherQueue dispatcher;
    private readonly CalendarTextFormatter text;
    private readonly MeetingComposition meeting;
    private readonly DictationComposition dictation;
    private readonly Func<KeyboardHook?> hook;
    private readonly Action<string> showToast;
    private readonly CalendarAppActions app;
    private readonly ICalendarConnection? connection;
    private readonly CalendarReminderScheduler? scheduler;
    private readonly MeetingEndedPrompt endedPrompt = new();
    private readonly List<CalendarMeeting> trayMeetings = [];
    private readonly CalendarMeetingEndedWindow endedWindow;
    private DispatcherQueueTimer? timer;
    private CalendarReminderWindow? headsUp;
    private CalendarReminderWindow? start;
    private CalendarMeeting? nextTrayMeeting;
    private (Guid Id, CalendarMeeting Meeting)? startedLink;
    private CalendarMeeting? starting;

    public CalendarReminderComposition(
        DispatcherQueue dispatcher,
        Localizer strings,
        MeetingComposition meeting,
        DictationComposition dictation,
        Func<KeyboardHook?> hook,
        Action<string> showToast,
        CalendarAppActions app,
        ICalendarConnection? connection,
        ICalendarReminderSettings settings,
        Func<CancellationToken, Task>? refresh = null)
    {
        this.dispatcher = dispatcher;
        text = new CalendarTextFormatter(strings);
        this.meeting = meeting;
        this.dictation = dictation;
        this.hook = hook;
        this.showToast = showToast;
        this.app = app;
        this.connection = connection;
        Settings = settings;
        endedWindow = new CalendarMeetingEndedWindow(strings);
        meeting.LinkedCalendarMeeting = LinkedMeeting;
        if (connection is null)
        {
            Log.App.Info($"calendar reminders inactive: no calendar connection");
            return;
        }

        scheduler = new CalendarReminderScheduler(connection, settings, SystemWallClock.Instance, refresh);
        scheduler.EarlyReminderDue += meetings => ShowReminder(ReminderWindowKind.HeadsUp, meetings);
        scheduler.ReminderDue += meetings => ShowReminder(StartKind(), meetings);
        scheduler.JoinRequested += (m, record, local) => CalendarJoinFlow.Join(m, record, local, this);
        connection.Changed += () => dispatcher.TryEnqueue(Tick);

        // Lock pauses the reminders, unlock and wake offer them again (spec 12 section 4.1). The power thread reports.
        meeting.Power.SessionLocked += () => dispatcher.TryEnqueue(() => scheduler.SetScreenLocked(true));
        meeting.Power.SessionUnlocked += () => dispatcher.TryEnqueue(() => scheduler.SetScreenLocked(false));
        meeting.Power.Resumed += () => dispatcher.TryEnqueue(scheduler.ResetReminderSession);

        // P6 join detection: a joined call acknowledges the meetings running now or starting within 5 min (4.1).
        meeting.Calls.Changed += call =>
        {
            if (call.Kind == CallEventKind.Joined)
            {
                dispatcher.TryEnqueue(OnCallJoined);
            }
        };

        timer = dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(CalendarReminderScheduler.TickSeconds);
        timer.IsRepeating = true;
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Tick();
    }

    /// <summary>The tray menu or tooltip should be built again (each 15 s tick).</summary>
    public event Action? TrayChanged;

    public ICalendarReminderSettings Settings { get; }

    public bool IsConnected => connection?.IsConnected == true;

    // MARK: IReminderActions

    public CalendarReminderPreferences Preferences => Settings.Preferences;

    public MeetingPromptDefaults MeetingDefaults => MeetingPromptDefaults.From(dictation.Engines.Modes);

    public bool CloudPossible => UsageService.CanOfferCloudTranscription(dictation.Auth.IsLoggedIn, null);

    public bool LocalReady => dictation.WhisperModels.Downloaded.Count > 0;

    // MARK: ICalendarJoinPorts

    public bool MeetingRecording => meeting.Controller.State == MeetingState.Recording;

    public bool Busy =>
        DictationComposition.IsInProgress(dictation.Controller) || DictationComposition.IsInProgress(dictation.Translation)
        || meeting.Controller.State == MeetingState.Processing;

    public bool IsSignedIn => dictation.Auth.IsLoggedIn;

    public Guid? CurrentMeetingRecordingId => meeting.Controller.RecordingId;

    /// <summary>The Esc rule (Q58) for the full-screen reminder; ReminderDismiss arrives through <see cref="HandleGesture"/>.</summary>
    public void ArmEscape(bool armed)
    {
        if (hook() is { } h)
        {
            h.Engine.ReminderEscapeArmed = armed;
        }
    }

    public void Join(CalendarMeeting calendarMeeting, bool record, bool? localOverride)
    {
        if (scheduler?.Join(calendarMeeting, record, localOverride) != true)
        {
            showToast(text.Strings["Reminder_MeetingChanged"]);
        }
    }

    public void CopyLink(CalendarMeeting calendarMeeting)
    {
        if (calendarMeeting.MeetingUrl is not { } url)
        {
            return;
        }

        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(url);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        Log.App.Info($"calendar meeting link copied");
    }

    public void Snooze(IReadOnlyList<CalendarMeeting> meetings, int minutes) => scheduler?.Snooze(meetings, minutes);

    public void Dismissed(ReminderWindowKind kind, IReadOnlyList<CalendarMeeting> meetings)
    {
        if (kind != ReminderWindowKind.HeadsUp)
        {
            scheduler?.Acknowledge(meetings);
        }
    }

    public void DownloadModel() => app.OpenLocalModels();

    public bool OpenMeetingLink(string url)
    {
        var prefs = Preferences;
        return MeetingLinkLauncher.Open(url, prefs.OpenInApps, prefs.BrowserKey);
    }

    public bool LinkCalendarMeeting(Guid recordingId, CalendarMeeting calendarMeeting)
    {
        if (dictation.Library.Items.All(r => r.Id != recordingId))
        {
            return false;
        }

        startedLink = (recordingId, calendarMeeting);
        _ = SaveLinkAsync(recordingId, calendarMeeting, "Reminder_JoinLinkFailed");
        return true;
    }

    public void StartMeeting(CalendarMeeting calendarMeeting, bool? localOverride) => _ = StartMeetingAsync(calendarMeeting, localOverride);

    public void ShowMessage(string key) => showToast(text.Strings[key]);

    public void OpenAccount() => app.OpenAccount();

    public void OpenRecordings() => app.OpenRecordings();

    // MARK: Gesture, tray

    /// <summary>The keyboard hook swallowed one Esc while the full-screen reminder was up (Q58).</summary>
    public bool HandleGesture(GestureEvent gesture)
    {
        if (gesture.Kind != GestureKind.ReminderDismiss)
        {
            return false;
        }

        if (start is { IsShowing: true, Kind: ReminderWindowKind.FullScreen })
        {
            start.Dismiss();
        }

        return true;
    }

    /// <summary>
    /// The tray calendar block (spec 12 section 5.2), then a separator; empty when no calendar is connected.
    /// OPEN-QUESTION Q57: timeline and next meeting are owner-drawn; tentative rows end with " ?".
    /// </summary>
    public IReadOnlyList<TrayMenuItem> TrayItems()
    {
        trayMeetings.Clear();
        nextTrayMeeting = null;
        if (scheduler is null)
        {
            return [];
        }

        var now = DateTimeOffset.Now;
        var prefs = Preferences;
        var entries = TrayCalendarBlock.Build(IsConnected, scheduler.AgendaMeetings, prefs, now);
        if (entries.Count == 0)
        {
            return [];
        }

        var s = text.Strings;
        var items = new List<TrayMenuItem>();
        foreach (var entry in entries)
        {
            switch (entry)
            {
                case TrayCalendarEntry.Timeline timeline:
                    items.Add(new(CmdTimeline, s["TrayCal_Timeline"]) { OwnerDraw = new TrayTimelineArt(timeline.Value, hour => hour.ToString(System.Globalization.CultureInfo.InvariantCulture)) });
                    break;
                case TrayCalendarEntry.NextMeeting next:
                    nextTrayMeeting = next.Meeting;
                    var headline = next.Meeting.Start <= now
                        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, s["TrayCal_NowEnds"], text.Time(next.Meeting.End))
                        : $"{s["TrayCal_Next"]} · {text.Format(next.Meeting.StatusLine(now))}";
                    var title = prefs.HideNames ? s["Reminder_Meeting"] : next.Meeting.Title;
                    var schedule = text.Schedule(next.Meeting);
                    items.Add(new(CmdNext, Plain($"{headline}, {title}, {schedule}"), next.Joinable)
                    {
                        OwnerDraw = new TrayNextMeetingArt(headline, title, schedule),
                    });
                    break;
                case TrayCalendarEntry.DayHeader day:
                    items.Add(TrayMenuItem.Header(text.DayHeader(day.Day, day.IsToday)));
                    break;
                case TrayCalendarEntry.Row row:
                    items.Add(Row(row, prefs));
                    break;
                case TrayCalendarEntry.Empty:
                    items.Add(new(0, s["TrayCal_NoUpcoming"], Enabled: false));
                    break;
            }
        }

        items.Add(TrayMenuItem.Separator);
        return items;
    }

    /// <summary>A calendar command from the tray; false when the id is not the calendar's.</summary>
    public bool HandleTrayCommand(uint command)
    {
        if (command == CmdTimeline)
        {
            app.OpenMeetingsSettings();
            return true;
        }

        if (command == CmdNext && nextTrayMeeting is { } next)
        {
            _ = JoinFromMenuAsync(next, Preferences.RecordOnJoin || next.MeetingUrl is null);
            return true;
        }

        if (command < CmdRowBase || command >= CmdRowBase + ((uint)trayMeetings.Count * RowStride))
        {
            return false;
        }

        var index = (int)((command - CmdRowBase) / RowStride);
        var action = (command - CmdRowBase) % RowStride;
        var row = trayMeetings[index];
        switch (action)
        {
            case ActJoin:
                _ = JoinFromMenuAsync(row, Preferences.RecordOnJoin);
                break;
            case ActJoinAndRecord:
            case ActRecord:
                _ = JoinFromMenuAsync(row, record: true);
                break;
            case ActCopy:
                CopyLink(row);
                break;
        }

        return true;
    }

    /// <summary>"Diduny · title · 12m" (spec 12 section 5.3), or null for the state tooltip.</summary>
    public string? Tooltip()
    {
        if (scheduler is null)
        {
            return null;
        }

        var now = DateTimeOffset.Now;
        if (TrayCalendarBlock.TooltipMeeting(scheduler.CurrentMeetings, Preferences.DisplayMinutes, now) is not { } next)
        {
            return null;
        }

        var title = Preferences.HideNames ? text.Strings["Reminder_Meeting"] : TrayCalendarBlock.TooltipTitle(next.Title);
        var tooltip = $"Diduny · {title} · {text.Countdown(next, now)}";
        return tooltip.Length > 127 ? tooltip[..127] : tooltip;
    }

    public void Dispose()
    {
        timer?.Stop();
        headsUp?.Dispose();
        start?.Dispose();
        endedWindow.Dispose();
    }

    // MARK: Private

    private static string Plain(string value) => value.Replace("&", "&&", StringComparison.Ordinal);

    private TrayMenuItem Row(TrayCalendarEntry.Row row, CalendarReminderPreferences prefs)
    {
        var s = text.Strings;
        var m = row.Meeting;
        var title = (row.Title ?? s["Reminder_Meeting"]) + (row.Tentative ? " ?" : string.Empty);
        var label = Plain($"{text.Time(m.Start)} – {text.Time(m.End)}\t{title}");
        var glyph = row.Phase == MeetingPhase.Current ? "" : m.MeetingUrl is not null ? "" : "";
        if (row.Phase == MeetingPhase.Past)
        {
            return new(0, label, Enabled: false) { IconGlyph = glyph };
        }

        var id = CmdRowBase + ((uint)trayMeetings.Count * RowStride);
        trayMeetings.Add(m);
        var children = new List<TrayMenuItem>();
        if (m.MeetingUrl is not null)
        {
            children.Add(new(id + ActJoin, s["Reminder_Join"]));
            if (!prefs.RecordOnJoin)
            {
                children.Add(new(id + ActJoinAndRecord, s["Reminder_JoinAndRecord"]));
            }

            children.Add(new(id + ActCopy, s["TrayCal_CopyMeetingLink"]));
        }
        else
        {
            children.Add(new(id + ActRecord, s["Reminder_RecordMeeting"]));
        }

        // OPEN-QUESTION: "Open in Calendar" needs the event's web link, which the 12.1 contract does not carry yet.
        if (!prefs.HideNames)
        {
            var info = new List<string> { text.Schedule(m) };
            if (m.CalendarTitle is { Length: > 0 } calendar)
            {
                info.Add(calendar);
            }

            if (!string.IsNullOrWhiteSpace(m.Location))
            {
                info.Add(m.Location.Trim());
            }

            if (m.Organizer() is { } organizer)
            {
                info.Add(string.Format(System.Globalization.CultureInfo.CurrentCulture, s["Reminder_OrganizedBy"], text.Name(organizer)));
            }

            if (m.Attendees is { Count: > 0 } attendees)
            {
                info.Add(text.AttendeeSummary(attendees));
            }

            info.AddRange(TrayCalendarBlock.AgendaLines(m.Notes));
            children.Add(TrayMenuItem.Separator);
            children.AddRange(info.Select(line => new TrayMenuItem(0, Plain(line), Enabled: false)));
        }

        return new(0, label) { Children = children, Bold = row.Phase == MeetingPhase.Current, IconGlyph = glyph };
    }

    private async Task JoinFromMenuAsync(CalendarMeeting calendarMeeting, bool record)
    {
        if (scheduler is null)
        {
            return;
        }

        try
        {
            if (await scheduler.JoinFromMenuAsync(calendarMeeting, record) is { } key)
            {
                showToast(text.Strings[key]);
            }
        }
        catch (Exception ex) when (ex is CalendarReadException or HttpRequestException or TaskCanceledException)
        {
            Log.App.Warning($"calendar join from tray failed {Log.Error(ex)}");
            showToast(text.Strings["Reminder_RefreshFailed"]);
        }
    }

    private ReminderWindowKind StartKind() =>
        Preferences.Style == CalendarReminderStyle.Window ? ReminderWindowKind.Small : ReminderWindowKind.FullScreen;

    private void ShowReminder(ReminderWindowKind kind, IReadOnlyList<CalendarMeeting> meetings)
    {
        var now = DateTimeOffset.Now;
        if (kind == ReminderWindowKind.HeadsUp)
        {
            if (start?.IsShowing == true)
            {
                return;
            }

            headsUp ??= new CalendarReminderWindow(text, this, ReminderWindowKind.HeadsUp);
            headsUp.Show(meetings, now);
            return;
        }

        // The start reminder replaces an open heads-up.
        headsUp?.Close();
        if (start is not null && start.Kind != kind)
        {
            start.Dispose();
            start = null;
        }

        start ??= new CalendarReminderWindow(text, this, kind);
        start.Show(meetings, now);
    }

    private void OnCallJoined()
    {
        scheduler?.AcknowledgeMeetingsInProgress();
        headsUp?.Close();
        start?.Close();
    }

    /// <summary>The 15 s tick: reminders due, windows redrawn or closed, the meeting-ended prompt, the tray tooltip.</summary>
    private void Tick()
    {
        if (scheduler is null)
        {
            return;
        }

        scheduler.Tick();
        var now = DateTimeOffset.Now;
        var current = scheduler.HasFreshSnapshot ? scheduler.CurrentMeetings : null;
        IReadOnlyList<CalendarMeeting> Keep(IReadOnlyList<CalendarMeeting> shown) =>
            current is null ? shown : [.. shown.Where(m => current.Any(c => c.ReminderKey() == m.ReminderKey()))];

        if (headsUp?.IsShowing == true)
        {
            // The heads-up closes when the meeting starts or a fresh read no longer has it.
            var kept = Keep(headsUp.Meetings).Where(m => m.Start > now).ToList();
            if (kept.Count == 0)
            {
                headsUp.Close();
            }
            else
            {
                headsUp.Refresh(kept, now);
            }
        }

        if (start?.IsShowing == true)
        {
            // The start reminder closes when every shown meeting has ended or is gone.
            var kept = Keep(start.Meetings).Where(m => m.End > now).ToList();
            if (kept.Count == 0)
            {
                start.Close();
            }
            else
            {
                start.Refresh(kept, now);
            }
        }

        OfferMeetingEnded(now);
        TrayChanged?.Invoke();
    }

    private void OfferMeetingEnded(DateTimeOffset now)
    {
        var due = endedPrompt.Due(MeetingRecording, meeting.Controller.RecordingId, LinkedMeeting(), scheduler!.AgendaMeetings, meeting.Calls.IsCallActive, now);
        if (due is null || endedWindow.IsShowing)
        {
            return;
        }

        endedWindow.Show(Preferences.HideNames ? text.Strings["Reminder_Meeting"] : due.Title, meeting.Toggle);
    }

    /// <summary>The calendar meeting of the recording that runs now (the silence hold and the ended prompt).</summary>
    private CalendarMeeting? LinkedMeeting()
    {
        // While the calendar meeting starts (the live session opens before the link is written).
        if (starting is { } pending)
        {
            return pending;
        }

        if (meeting.Controller.RecordingId is not { } id)
        {
            return null;
        }

        if (startedLink is { } link && link.Id == id)
        {
            return link.Meeting;
        }

        var row = dictation.Library.Items.FirstOrDefault(r => r.Id == id);
        return row is null ? null : RecordingsLibrary.LinkedCalendarMeeting(row);
    }

    private async Task StartMeetingAsync(CalendarMeeting calendarMeeting, bool? localOverride)
    {
        var request = CalendarMeetingRoute.Request(localOverride, MeetingDefaults);
        starting = calendarMeeting;
        try
        {
            await meeting.StartCalendarMeetingAsync(request);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            Log.App.Error($"calendar meeting start failed {Log.Error(ex)}");
            return;
        }
        finally
        {
            starting = null;
        }

        // The link is written at recording start (spec 12 section 4.5).
        if (meeting.Controller.RecordingId is { } id && meeting.Controller.State == MeetingState.Recording)
        {
            startedLink = (id, calendarMeeting);
            await SaveLinkAsync(id, calendarMeeting, "Reminder_LinkSaveFailed");
        }
    }

    private async Task SaveLinkAsync(Guid id, CalendarMeeting calendarMeeting, string failureKey)
    {
        bool saved;
        try
        {
            saved = await dictation.Library.LinkCalendarMeetingAsync(id, calendarMeeting);
        }
        catch (InvalidOperationException ex)
        {
            Log.App.Warning($"calendar link failed {Log.Error(ex)}");
            saved = false;
        }

        Log.App.Info($"calendar link saved={saved}");
        if (!saved)
        {
            dispatcher.TryEnqueue(() => showToast(text.Strings[failureKey]));
        }
    }
}

/// <summary>What the calendar block opens in the main window (the host fills it).</summary>
internal sealed record CalendarAppActions(Action OpenAccount, Action OpenRecordings, Action OpenLocalModels, Action OpenMeetingsSettings);
