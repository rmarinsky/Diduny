using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Calendar;

/// <summary>What the Calendars group says when something went wrong. The UI maps it to a string.</summary>
public enum CalendarConnectionError
{
    /// <summary>"The saved calendar connection could not be restored. Connect again."</summary>
    RestoreFailed,

    /// <summary>"Calendar access could not be refreshed. Open Calendar settings and try again."</summary>
    RefreshFailed,

    /// <summary>"This meeting changed or is no longer available. Reopen the Diduny menu and select it again."</summary>
    MeetingChanged,

    /// <summary>Section 2.7: "Your organization must approve Diduny before it can read this calendar…"</summary>
    AdminConsentRequired,

    /// <summary>Section 2.7: "Sign in to %@ again to keep reading this calendar." + "Sign in again".</summary>
    SignInAgain,
}

/// <summary>A problem, with the account it belongs to (for "Sign in to %@ again").</summary>
public sealed record CalendarConnectionProblem(CalendarConnectionError Error, CalendarAccount? Account = null);

/// <summary>What the automatic linker needs from the connection (Mac <c>configuration.connected / eventDetails / selected</c>).</summary>
public sealed record CalendarLinkerState(bool Connected, bool EventDetails, IReadOnlyCollection<string> Selected);

// Port of: CalendarConnection (Diduny/Core/Calendar/CalendarConnection.swift)
/// <summary>
/// The calendar connection over Microsoft Graph and Google Calendar (spec 12 section 2) [new for Windows: accounts and
/// providers instead of EventKit]. Not thread-safe: call it from the UI thread, as the Mac <c>@MainActor</c> class.
/// Events stay in memory; the settings blob keeps the accounts, the selection, the preferences and the reminder ledger.
/// </summary>
public sealed class CalendarConnection : ICalendarConnection
{
    /// <summary>Mac 15 s tick.</summary>
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(15);

    /// <summary>OPEN-QUESTION Q56: re-read every 120 s (the Mac reads EventKit every 60 s).</summary>
    public static readonly TimeSpan ReadInterval = TimeSpan.FromSeconds(120);

    /// <summary>Section 2.7: wait this long after a throttle without <c>Retry-After</c>.</summary>
    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(60);

    /// <summary>Section 2.6 [new for Windows]: ranged reads go in 31-day chunks.</summary>
    public const int RangeChunkDays = 31;

    private readonly SettingsStore settings;
    private readonly Dictionary<CalendarProvider, ICalendarProvider> providers;
    private readonly IWallClock clock;
    private readonly Dictionary<string, CalendarReadError> accountErrors = new(StringComparer.Ordinal);
    private int generation;
    private CancellationTokenSource? polling;
    private DateTimeOffset? notBefore;

    public CalendarConnection(SettingsStore settings, IEnumerable<ICalendarProvider> providers, IWallClock? clock = null)
    {
        this.settings = settings;
        this.providers = providers.ToDictionary(p => p.Provider);
        this.clock = clock ?? SystemWallClock.Instance;
        if (settings.CalendarConnectionBlob is { } blob)
        {
            if (CalendarConfiguration.FromJson(blob) is { Version: 1 } saved)
            {
                Configuration = saved;
            }
            else
            {
                Problem = new CalendarConnectionProblem(CalendarConnectionError.RestoreFailed);
            }
        }
    }

    public event Action? Changed;

    /// <summary>The live configuration. Change it only through the methods of this class.</summary>
    public CalendarConfiguration Configuration { get; private set; } = new();

    public IReadOnlyList<CalendarInfo> Calendars { get; private set; } = [];

    /// <summary>All meetings in memory (selected calendars, details allowed by "Show agendas and people").</summary>
    public IReadOnlyList<CalendarMeeting> Meetings { get; private set; } = [];

    public DateTimeOffset? FetchedAt { get; private set; }

    public bool Busy { get; private set; }

    public CalendarConnectionProblem? Problem { get; private set; }

    /// <summary>The last read error per account key (Throttled included); empty when every account read.</summary>
    public IReadOnlyDictionary<string, CalendarReadError> AccountErrors => accountErrors;

    public bool IsScreenLocked { get; private set; }

    /// <summary>Meeting, record, and the reminder's per-meeting pick (null: Settings › Modes decides).</summary>
    public Action<CalendarMeeting, bool, bool?>? OnJoin { get; set; }

    public Action<IReadOnlyList<CalendarMeeting>>? OnReminder { get; set; }

    public Action<IReadOnlyList<CalendarMeeting>>? OnEarlyReminder { get; set; }

    /// <summary>Called after each successful calendar read.</summary>
    public Action? OnRefresh { get; set; }

    /// <summary>Called every 15 seconds while the connection runs.</summary>
    public Action? OnTick { get; set; }

    public bool IsConnected => Configuration.Connected;

    public DateTimeOffset? LastRead => FetchedAt;

    public IReadOnlyList<CalendarMeeting> CurrentMeetings
    {
        get
        {
            if (!HasFreshSnapshot)
            {
                return [];
            }

            var now = clock.UtcNow;
            return [.. Meetings.Where(m => Configuration.Selected.Contains(m.CalendarId) && m.CanRemind() && m.End > now).OrderBy(m => m.Start)];
        }
    }

    public bool HasFreshSnapshot =>
        Configuration.Connected && FetchedAt is { } fetched && (clock.UtcNow - fetched).TotalSeconds is >= 0 and <= 300;

    /// <summary>Unlike <see cref="CurrentMeetings"/>, keeps ended meetings so the tray can show the whole day.</summary>
    public IReadOnlyList<CalendarMeeting> AgendaMeetings => HasFreshSnapshot
        ? [.. Meetings.Where(m => Configuration.Selected.Contains(m.CalendarId) && m.CanRemind())]
        : [];

    public CalendarLinkerState LinkerState => new(Configuration.Connected, Configuration.EventDetails, Configuration.Selected.ToList());

    public bool IsProviderConfigured(CalendarProvider provider) => providers.TryGetValue(provider, out var p) && p.IsConfigured;

    /// <summary>
    /// Connects one more account (Q55: any number). Its suggested calendars are selected after the first read.
    /// The browser sign-in runs in the provider; Cancelled leaves no message (section 2.7).
    /// </summary>
    public async Task ConnectAsync(CalendarProvider provider, CancellationToken cancellationToken = default)
    {
        if (Busy || !providers.TryGetValue(provider, out var source) || !source.IsConfigured)
        {
            return;
        }

        var request = ++generation;
        Busy = true;
        Problem = null;
        Notify();
        CalendarAccount account;
        try
        {
            account = await source.ConnectAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is CalendarReadException or OperationCanceledException)
        {
            if (request == generation)
            {
                Busy = false;
                var error = ex is CalendarReadException read ? read.Error : CalendarReadError.Cancelled;
                Log.App.Info($"calendar connect failed provider={provider} error={error}");
                Problem = ProblemFor(error, null);
                Notify();
            }

            return;
        }

        if (request != generation)
        {
            return;
        }

        Configuration.Accounts.RemoveAll(a => a.Provider == account.Provider && a.AccountKey == account.AccountKey);
        Configuration.Accounts.Add(account);
        Configuration.Connected = true;
        Persist();
        Busy = false;
        Log.App.Info($"calendar account connected provider={provider} accounts={Configuration.Accounts.Count}");
        await RefreshAsync(selectInitialFor: account);
    }

    /// <summary>[new for Windows] Removes one account; its calendars leave the selection.</summary>
    public async Task RemoveAccountAsync(CalendarAccount account)
    {
        var remaining = Configuration.Accounts.Where(a => !(a.Provider == account.Provider && a.AccountKey == account.AccountKey)).ToList();
        if (remaining.Count == 0)
        {
            await DisconnectAsync();
            return;
        }

        generation++;
        Busy = false;
        Configuration.Accounts = remaining;
        Configuration.Selected.RemoveWhere(id => CalendarIds.BelongsTo(account, id));
        Calendars = [.. Calendars.Where(c => c.Account.AccountKey != account.AccountKey || c.Account.Provider != account.Provider)];
        Meetings = [.. Meetings.Where(m => Configuration.Selected.Contains(m.CalendarId))];
        accountErrors.Remove(account.AccountKey);
        Persist();
        Notify();
        await RemoveAtProviderAsync(account);
        await RefreshAsync();
    }

    /// <summary>
    /// Port of: CalendarConnection.disconnect: resets everything at once; a late read is dropped. Then every account is
    /// removed at its provider (MSAL remove, Google revoke and credential delete).
    /// </summary>
    public Task DisconnectAsync()
    {
        var accounts = Configuration.Accounts.ToList();
        generation++;
        Configuration = new CalendarConfiguration();
        settings.CalendarConnectionBlob = null;
        Meetings = [];
        Calendars = [];
        FetchedAt = null;
        Busy = false;
        Problem = null;
        accountErrors.Clear();
        notBefore = null;
        Notify();
        return Task.WhenAll(accounts.Select(RemoveAtProviderAsync));
    }

    public void SelectCalendar(string id, bool selected)
    {
        if (Calendars.All(c => c.CalendarId != id))
        {
            return;
        }

        if (selected)
        {
            Configuration.Selected.Add(id);
        }
        else
        {
            Configuration.Selected.Remove(id);
        }

        Meetings = [.. Meetings.Where(m => Configuration.Selected.Contains(m.CalendarId))];
        Persist();
        Notify();
        _ = RefreshAsync(force: true);
    }

    /// <summary>Writes the blob after a ledger change (Mac <c>persist()</c>) without raising <see cref="Changed"/>.</summary>
    public void PersistLedger() => Persist();

    public void UpdatePreferences(Action<CalendarConfiguration> update)
    {
        update(Configuration);
        Configuration.DisplayMinutes = Math.Clamp(Configuration.DisplayMinutes, 0, 1440);
        Configuration.ReminderMinutes = Math.Clamp(Configuration.ReminderMinutes, 0, 60);
        Persist();
        Notify();
    }

    /// <summary>
    /// Port of: CalendarConnection.refresh. Reads every account; one account's failure keeps the other accounts'
    /// meetings (section 2.7). When every account fails, old rows stay visible but cannot remind or join.
    /// </summary>
    public async Task RefreshAsync(CalendarAccount? selectInitialFor = null, bool force = false)
    {
        if (!Configuration.Connected || Busy)
        {
            return;
        }

        var now = clock.UtcNow;
        if (!force && selectInitialFor is null && notBefore is { } wait && now < wait)
        {
            return;
        }

        var request = generation;
        Busy = true;
        Notify();
        var calendars = new List<CalendarInfo>();
        var meetings = new List<CalendarMeeting>();
        var failed = 0;
        var readable = 0;
        DateTimeOffset? throttleUntil = null;
        foreach (var account in Configuration.Accounts.ToList())
        {
            if (!providers.TryGetValue(account.Provider, out var provider) || !provider.IsConfigured)
            {
                continue;
            }

            readable++;
            try
            {
                var listed = await provider.ListCalendarsAsync(account, CancellationToken.None);
                if (request != generation)
                {
                    return;
                }

                var ids = account == selectInitialFor
                    ? listed.Where(CalendarSuggestion.Suggested).Select(c => c.CalendarId).ToList()
                    : listed.Select(c => c.CalendarId).Where(Configuration.Selected.Contains).ToList();
                var read = ids.Count == 0
                    ? []
                    : await provider.ReadMeetingsAsync(account, ids, now.AddDays(-1), now.AddDays(7), CancellationToken.None);
                if (request != generation)
                {
                    return;
                }

                if (account == selectInitialFor)
                {
                    Configuration.Selected.UnionWith(ids);
                }

                calendars.AddRange(listed);
                meetings.AddRange(read);
                accountErrors.Remove(account.AccountKey);
            }
            catch (CalendarReadException ex)
            {
                if (request != generation)
                {
                    return;
                }

                Log.App.Info($"calendar read failed provider={account.Provider} error={ex.Error}");
                accountErrors[account.AccountKey] = ex.Error;
                // Keep this account's last rows; the other accounts still update.
                calendars.AddRange(Calendars.Where(c => c.Account.AccountKey == account.AccountKey));
                meetings.AddRange(Meetings.Where(m => CalendarIds.BelongsTo(account, m.CalendarId)));
                if (ex.Error == CalendarReadError.Throttled)
                {
                    var until = now + (ex.RetryAfter ?? DefaultRetryAfter);
                    throttleUntil = throttleUntil is { } t && t > until ? t : until;
                }
                else
                {
                    failed++;
                }
            }
        }

        if (request != generation || !Configuration.Connected)
        {
            return;
        }

        Busy = false;
        notBefore = throttleUntil;
        Calendars = calendars;
        if (selectInitialFor is not null)
        {
            Persist();
        }

        Meetings = [.. meetings.Where(m => Configuration.Selected.Contains(m.CalendarId)).Select(AllowedDetails)];
        if (readable > 0 && failed == readable)
        {
            // Old rows remain visible, but cannot trigger reminders or Join.
            FetchedAt = null;
            Problem = ProblemFor(accountErrors.Values.FirstOrDefault(e => e != CalendarReadError.Throttled), FirstFailedAccount());
            Notify();
            return;
        }

        if (throttleUntil is null || failed > 0 || FetchedAt is null)
        {
            FetchedAt = now;
        }

        Problem = failed > 0 ? ProblemFor(accountErrors.Values.First(e => e != CalendarReadError.Throttled), FirstFailedAccount()) : null;
        DeliverReminders();
        OnRefresh?.Invoke();
        Notify();
    }

    /// <summary>
    /// Port of: CalendarConnection.readMeetings: meetings of the selected calendars in any date range, for linking past
    /// recordings. Reads in 31-day chunks. Throws <see cref="CalendarReadException"/>.
    /// </summary>
    public async Task<IReadOnlyList<CalendarMeeting>> ReadMeetingsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        if (!Configuration.Connected)
        {
            return [];
        }

        var result = new List<CalendarMeeting>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var account in Configuration.Accounts.ToList())
        {
            if (!providers.TryGetValue(account.Provider, out var provider) || !provider.IsConfigured)
            {
                continue;
            }

            var ids = Configuration.Selected.Where(id => CalendarIds.BelongsTo(account, id)).ToList();
            if (ids.Count == 0)
            {
                continue;
            }

            for (var start = from; start < to; start = start.AddDays(RangeChunkDays))
            {
                var end = start.AddDays(RangeChunkDays) < to ? start.AddDays(RangeChunkDays) : to;
                var read = await provider.ReadMeetingsAsync(account, ids, start, end, cancellationToken);
                result.AddRange(read.Where(m => seen.Add(m.Id)).Select(AllowedDetails));
            }
        }

        return result;
    }

    public async Task SetEventDetailsAsync(bool enabled)
    {
        Configuration.EventDetails = enabled;
        Persist();
        Meetings = [.. Meetings.Select(AllowedDetails)]; // Hide at once, even if the next read fails.
        Notify();
        await RefreshAsync(force: true);
    }

    /// <summary>Port of: CalendarConnection.join. <paramref name="local"/> overrides the calendar default for this meeting only.</summary>
    public bool Join(CalendarMeeting meeting, bool record, bool? local = null)
    {
        var current = CurrentMeetings.FirstOrDefault(m => m.Id == meeting.Id);
        if (current is null || current.Start != meeting.Start || current.MeetingUrl != meeting.MeetingUrl
            || !(current.MeetingUrl is { } url ? CalendarMeetingRules.IsJoinUrl(url) : record) || OnJoin is null)
        {
            return false;
        }

        Acknowledge([current]);
        OnJoin(current, record, local);
        return true;
    }

    /// <summary>Joined or dismissed: the meeting-now screen is not offered again for this occurrence.</summary>
    public void Acknowledge(IReadOnlyList<CalendarMeeting> meetings)
    {
        if (meetings.Count == 0)
        {
            return;
        }

        foreach (var meeting in meetings)
        {
            Configuration.Ledger.Acknowledge(meeting, clock.UtcNow);
        }

        Persist();
    }

    public void Snooze(IReadOnlyList<CalendarMeeting> meetings, int minutes)
    {
        var until = clock.UtcNow.AddMinutes(minutes);
        foreach (var meeting in meetings)
        {
            Configuration.Ledger.Snooze(meeting, until);
        }

        Persist();
    }

    /// <summary>The call detector saw a call: meetings running now or starting within five minutes count as joined.</summary>
    public void AcknowledgeMeetingsInProgress()
    {
        var now = clock.UtcNow;
        Acknowledge([.. CurrentMeetings.Where(m => m.Start <= now.AddSeconds(300) && m.End > now)]);
    }

    /// <summary>After wake or unlock a meeting that is still running and not joined is offered again.</summary>
    public void ResetReminderSession()
    {
        Configuration.Ledger.ResetSession();
        DeliverReminders();
    }

    public void SetScreenLocked(bool locked)
    {
        var unlocked = IsScreenLocked && !locked;
        IsScreenLocked = locked;
        if (unlocked)
        {
            ResetReminderSession();
        }
    }

    /// <summary>Port of: CalendarConnection.joinFromMenu. Null when the meeting opened; else the problem to show.</summary>
    public async Task<CalendarConnectionError?> JoinFromMenuAsync(CalendarMeeting meeting, bool record, bool? local = null)
    {
        if (!HasFreshSnapshot)
        {
            await RefreshAsync(force: true);
        }

        if (!HasFreshSnapshot)
        {
            return CalendarConnectionError.RefreshFailed;
        }

        return Join(meeting, meeting.MeetingUrl is null || record, local) ? null : CalendarConnectionError.MeetingChanged;
    }

    /// <summary>The 15-second tick: re-read when the last read is 120 s old (Q56), deliver reminders.</summary>
    public void Start()
    {
        if (polling is not null)
        {
            return;
        }

        polling = new CancellationTokenSource();
        var token = polling.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TickInterval, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                TickRequested?.Invoke();
            }
        }, token);
    }

    /// <summary>The host marshals this to the UI thread and calls <see cref="TickAsync"/>.</summary>
    public event Action? TickRequested;

    public async Task TickAsync()
    {
        if (FetchedAt is null || clock.UtcNow - FetchedAt.Value >= ReadInterval)
        {
            await RefreshAsync();
        }

        DeliverReminders();
        OnTick?.Invoke();
    }

    public void Stop()
    {
        polling?.Cancel();
        polling?.Dispose();
        polling = null;
        generation++;
        Busy = false;
    }

    private void DeliverReminders()
    {
        if (IsScreenLocked)
        {
            return;
        }

        var now = clock.UtcNow;
        var early = OnEarlyReminder is null
            ? []
            : Configuration.Ledger.DueEarly(Meetings, Configuration.Selected, now, FetchedAt, Configuration.ReminderMinutes);
        var due = OnReminder is null || Configuration.ReminderStyle == CalendarReminderStyle.Off
            ? []
            : Configuration.Ledger.Due(Meetings, Configuration.Selected, now, FetchedAt, 0, Configuration.RepeatDuringMeeting);
        if (early.Count == 0 && due.Count == 0)
        {
            return;
        }

        Persist();
        // The start reminder replaces a heads-up that is still on screen.
        if (due.Count > 0)
        {
            OnReminder?.Invoke(due);
        }
        else
        {
            OnEarlyReminder?.Invoke(early);
        }
    }

    private CalendarMeeting AllowedDetails(CalendarMeeting meeting) => Configuration.EventDetails
        ? meeting
        : meeting with { Notes = null, Location = null, Attendees = null, MyResponse = null };

    private async Task RemoveAtProviderAsync(CalendarAccount account)
    {
        if (!providers.TryGetValue(account.Provider, out var provider))
        {
            return;
        }

        try
        {
            await provider.RemoveAsync(account, CancellationToken.None);
        }
        catch (Exception ex) when (ex is CalendarReadException or HttpRequestException or OperationCanceledException)
        {
            Log.App.Info($"calendar account removal incomplete provider={account.Provider} {Log.Error(ex)}");
        }
    }

    private CalendarAccount? FirstFailedAccount() =>
        Configuration.Accounts.FirstOrDefault(a => accountErrors.TryGetValue(a.AccountKey, out var e) && e != CalendarReadError.Throttled);

    private static CalendarConnectionProblem? ProblemFor(CalendarReadError error, CalendarAccount? account) => error switch
    {
        CalendarReadError.Cancelled or CalendarReadError.Throttled => null,
        CalendarReadError.AdminConsentRequired => new(CalendarConnectionError.AdminConsentRequired, account),
        CalendarReadError.SignInAgain => new(CalendarConnectionError.SignInAgain, account),
        _ => new(CalendarConnectionError.RefreshFailed, account),
    };

    private void Persist() => settings.CalendarConnectionBlob = Configuration.ToJson();

    private void Notify() => Changed?.Invoke();
}
