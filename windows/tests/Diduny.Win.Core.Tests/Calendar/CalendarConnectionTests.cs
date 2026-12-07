using System.Text.Json.Nodes;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Calendar;

// Port of: CalendarConnectionTests (DidunyTests/CalendarConnectionTests.swift). 8 of 15 tests; the Mac closures
// authorize/read/readRange become a fake provider and an account.
// Dropped (UI or EventKit, owned by stream B or not on Windows):
//   testDueFullscreenReminderStaysAboveOtherAppsAndDismissesBeforeJoinWork - the reminder window (stream B).
//   testCalendarSourceLabelsExplainGenericNamesWithoutGuessingProviders - EventKit source kinds; Windows labels accounts.
//   testNativeUpcomingMenuDispatchesSelectedURLThroughAppDelegateWithoutRecording - the tray menu (stream B).
//   testMenuOffersCheckForUpdates, testMenuTimelineScreenshots, testMeetingsDesignReferenceScreenshots - menu and screenshots.
public sealed class CalendarConnectionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "diduny-calendar-" + Guid.NewGuid().ToString("N"));
    private readonly FakeCalendarProvider provider = new();

    public CalendarConnectionTests() => Directory.CreateDirectory(root);

    private const string Work = "ms:acct-1:work";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SettingsStore Settings() => SettingsStore.Load(Path.Combine(root, "settings.json"));

    private CalendarConnection Make(SettingsStore? settings = null, params ICalendarProvider[] extra) =>
        new(settings ?? Settings(), [provider, .. extra]);

    private static CalendarMeeting Event(string id, DateTimeOffset start, DateTimeOffset end, string? url = null) => new()
    {
        Id = id,
        CalendarId = "work",
        Title = id,
        Start = start,
        End = end,
        MeetingUrl = url,
    };

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ConsentSelectionAndReminderHistoryRestoreButEventsRemainInMemory()
    {
        var connection = Make();
        Assert.False(connection.Configuration.Connected);
        await connection.ConnectAsync(CalendarProvider.Microsoft, Ct);
        Assert.True(connection.Configuration.Connected);
        Assert.Equal([Work], connection.Configuration.Selected);
        connection.SelectCalendar(Work, selected: false);
        provider.ConnectFailure = new InvalidOperationException("Must not ask on restore");
        var restored = Make();
        Assert.True(restored.Configuration.Connected);
        Assert.Empty(restored.Configuration.Selected);
        Assert.Empty(restored.Meetings);
        await restored.DisconnectAsync();
        Assert.False(Make().Configuration.Connected);
    }

    [Fact]
    public void EditableExchangeServiceCalendarsAreNotSuggestedByName()
    {
        var account = provider.NextAccount;
        foreach (var title in new[] { "Дні народження", "Свята (Україна)", "Свята в Україні", "Birthdays", "Holidays", "  BIRTHDAYS  " })
        {
            Assert.False(CalendarSuggestion.Suggested(new CalendarInfo(title, title, account, null, true, false, false)), title);
        }

        foreach (var title in new[] { "Work", "Персональне", "Birthday campaign planning" })
        {
            Assert.True(CalendarSuggestion.Suggested(new CalendarInfo(title, title, account, null, true, false, false)), title);
        }
    }

    [Fact]
    public async Task InitialSelectionExcludesOtherCalendarsAndPreservesManualOptInAfterRestore()
    {
        provider.CalendarRows.Add(("birthdays", "Birthdays", false, true, false));
        provider.CalendarRows.Add(("subscription", "Shared schedule", false, false, true));
        var connection = Make();
        await connection.ConnectAsync(CalendarProvider.Microsoft, Ct);
        Assert.Equal([Work], connection.Configuration.Selected);
        connection.SelectCalendar("ms:acct-1:birthdays", selected: true);
        await WaitIdle(connection);
        provider.ConnectFailure = new InvalidOperationException("No new consent");
        var restored = Make();
        await restored.RefreshAsync();
        Assert.Equal(new HashSet<string> { Work, "ms:acct-1:birthdays" }, restored.Configuration.Selected);
    }

    [Fact]
    public async Task NoLinkEventCanRecordAndDeselectedEventsCannotActOrRemainInMemory()
    {
        var meeting = Event("local", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(600));
        provider.MeetingRows.Add(("work", meeting));
        var connection = Make();
        await connection.ConnectAsync(CalendarProvider.Microsoft, Ct);
        var actions = 0;
        connection.OnJoin = (received, record, local) =>
        {
            Assert.Equal("local", received.Id);
            Assert.True(record);
            Assert.Null(local); // No pick: Settings › Modes decides
            actions++;
        };
        var current = connection.Meetings.Single();
        connection.Join(current, record: false);
        Assert.Equal(0, actions);
        connection.Join(current, record: true);
        Assert.Equal(1, actions);
        connection.SelectCalendar(Work, selected: false);
        Assert.Empty(connection.Meetings);
        await WaitIdle(connection);
        await connection.RefreshAsync(force: true);
        Assert.Empty(connection.Meetings);
        connection.Join(current, record: true);
        Assert.Equal(1, actions);
        Assert.Equal([Work], provider.Scopes[0]);
        await connection.DisconnectAsync();
    }

    [Fact]
    public async Task MenuSelectionRefreshesUnavailableSnapshotAndOpensTheSelectedOccurrence()
    {
        provider.MeetingRows.Add(("work", Event("menu", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(600), "https://meet.google.com/abc-defg-hij")));
        var failRead = false;
        provider.ReadFailure = _ => failRead ? new CalendarReadException(CalendarReadError.Network) : null;
        var connection = Make();
        await connection.ConnectAsync(CalendarProvider.Microsoft, Ct);
        var meeting = connection.Meetings.Single();
        // The native menu retains its selected row while a background refresh fails.
        failRead = true;
        await connection.RefreshAsync(force: true);
        Assert.Null(connection.FetchedAt);
        failRead = false;
        var opened = new List<string>();
        connection.OnJoin = (m, record, _) =>
        {
            Assert.False(record); // Opening a link must preserve the recording opt-out
            opened.Add(m.MeetingUrl!);
        };
        Assert.Null(await connection.JoinFromMenuAsync(meeting, record: false));
        Assert.Equal(3, provider.Reads);
        Assert.Equal(["https://meet.google.com/abc-defg-hij"], opened);
    }

    [Fact]
    public async Task MenuSelectionReportsRefreshFailureAndChangedMeetingWithoutOpeningOldLink()
    {
        var original = Event("menu", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(600), "https://meet.google.com/abc-defg-hij");
        provider.MeetingRows.Add(("work", original));
        var failRead = false;
        provider.ReadFailure = _ => failRead ? new CalendarReadException(CalendarReadError.Network) : null;
        var connection = Make();
        await connection.ConnectAsync(CalendarProvider.Microsoft, Ct);
        var meeting = connection.Meetings.Single();
        connection.OnJoin = (_, _, _) => Assert.Fail("Never open a stale or changed link");
        failRead = true;
        await connection.RefreshAsync(force: true);
        Assert.Equal(CalendarConnectionError.RefreshFailed, await connection.JoinFromMenuAsync(meeting, record: false));
        failRead = false;
        provider.MeetingRows[0] = ("work", original with { MeetingUrl = "https://meet.google.com/xyz-abcd-efg" });
        Assert.Equal(CalendarConnectionError.MeetingChanged, await connection.JoinFromMenuAsync(meeting, record: false));
    }

    [Fact]
    public async Task DismissedOrDetectedMeetingIsNotOfferedAgainAfterWake()
    {
        var now = DateTimeOffset.UtcNow;
        provider.MeetingRows.Add(("work", Event("running", now.AddSeconds(-900), now.AddSeconds(900), "https://meet.google.com/abc-defg-hij")));
        provider.MeetingRows.Add(("work", Event("other", now.AddSeconds(-60), now.AddSeconds(1800))));
        var connection = Make();
        var shown = new List<string[]>();
        connection.OnReminder = meetings => shown.Add([.. meetings.Select(m => m.Id)]);
        await connection.ConnectAsync(CalendarProvider.Microsoft, Ct);
        Assert.Equal(["running", "other"], Assert.Single(shown)); // Running meetings are offered by default

        connection.Acknowledge([connection.Meetings.Single(m => m.Id == "running")]); // Dismiss on the meeting-now screen
        connection.AcknowledgeMeetingsInProgress(); // The call detector saw a call
        connection.ResetReminderSession();
        Assert.Single(shown); // Dismissed and detected meetings are not offered again after wake

        connection.SetScreenLocked(true);
        connection.SetScreenLocked(false);
        Assert.Single(shown);
    }

    [Fact]
    public async Task AgendasAndPeopleAreOnByDefaultAndCanBeTurnedOff()
    {
        var settings = Settings();
        settings.CalendarConnectionBlob = JsonNode.Parse("""{"version":1,"connected":true,"selected":["ms:acct-1:work"],"ledger":{},"accounts":[{"provider":"microsoft","accountKey":"acct-1","email":"person@example.com"}]}""");
        var attendees = new[] { new CalendarAttendee { Name = "Olena", Email = "olena@example.com", Response = CalendarResponse.Accepted } };
        provider.MeetingRows.Add(("work", Event("e", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(600)) with { Notes = "Agenda", Location = "Room 4", Attendees = attendees }));
        var connection = Make(settings);
        Assert.True(connection.Configuration.EventDetails); // Calendars connected earlier get agendas and people too
        await connection.RefreshAsync();
        Assert.Equal(attendees, connection.Meetings[0].Attendees);
        Assert.Equal("Agenda", connection.Meetings[0].Notes);

        await connection.SetEventDetailsAsync(false);
        var stripped = Assert.Single(connection.Meetings);
        Assert.Null(stripped.Notes);
        Assert.Null(stripped.Location);
        Assert.Null(stripped.Attendees);
        var read = await connection.ReadMeetingsAsync(DateTimeOffset.UtcNow.AddSeconds(-60), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        Assert.Null(read[0].Attendees);

        Assert.False(Make(settings).Configuration.EventDetails); // Turning it off is remembered
    }

    [Fact]
    public async Task DisconnectRejectsLateReadAndDoesNotRestoreClearedConsent()
    {
        provider.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.MeetingRows.Add(("work", Event("late", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(600))));
        var connection = Make();
        var task = connection.ConnectAsync(CalendarProvider.Microsoft, Ct);
        await provider.ReadStarted.Task;
        await connection.DisconnectAsync();
        provider.Gate.SetResult();
        await task;
        Assert.False(connection.Configuration.Connected);
        Assert.Empty(connection.Meetings);
        Assert.Null(connection.FetchedAt);
        Assert.Single(provider.Removed);
    }

    // Windows additions (spec 12 sections 2.2, 2.7).

    [Fact]
    public async Task OneAccountsFailureKeepsTheOtherAccountsMeetings()
    {
        var google = new FakeCalendarProvider(CalendarProvider.Google) { NextAccount = new(CalendarProvider.Google, "sub-1", "person@example.com", null) };
        var now = DateTimeOffset.UtcNow;
        provider.MeetingRows.Add(("work", Event("ms-meeting", now.AddHours(1), now.AddHours(2))));
        google.MeetingRows.Add(("work", Event("g-meeting", now.AddHours(1), now.AddHours(2))));
        var connection = Make(null, google);
        await connection.ConnectAsync(CalendarProvider.Microsoft, Ct);
        await connection.ConnectAsync(CalendarProvider.Google, Ct);
        Assert.Equal(2, connection.Configuration.Accounts.Count);
        Assert.Equal(["g-meeting", "ms-meeting"], connection.Meetings.Select(m => m.Id).Order());

        google.ReadFailure = _ => new CalendarReadException(CalendarReadError.SignInAgain);
        provider.MeetingRows.Add(("work", Event("ms-second", now.AddHours(3), now.AddHours(4))));
        await connection.RefreshAsync(force: true);
        Assert.Equal(["g-meeting", "ms-meeting", "ms-second"], connection.Meetings.Select(m => m.Id).Order());
        Assert.NotNull(connection.FetchedAt);
        Assert.Equal(new CalendarConnectionProblem(CalendarConnectionError.SignInAgain, google.NextAccount), connection.Problem);
        Assert.Equal(CalendarReadError.SignInAgain, connection.AccountErrors["sub-1"]);

        await connection.RemoveAccountAsync(google.NextAccount);
        Assert.Equal([Work], connection.Configuration.Selected);
        Assert.Equal(["ms-meeting", "ms-second"], connection.Meetings.Select(m => m.Id).Order());
        Assert.Single(google.Removed);
    }

    [Fact]
    public async Task ThrottledReadKeepsTheSnapshotAndWaitsForRetryAfter()
    {
        provider.MeetingRows.Add(("work", Event("m", DateTimeOffset.UtcNow.AddHours(1), DateTimeOffset.UtcNow.AddHours(2))));
        var connection = Make();
        await connection.ConnectAsync(CalendarProvider.Microsoft, Ct);
        var fetched = connection.FetchedAt;
        provider.ReadFailure = _ => new CalendarReadException(CalendarReadError.Throttled, TimeSpan.FromMinutes(5));
        await connection.RefreshAsync(force: true);
        Assert.Equal(fetched, connection.FetchedAt);
        Assert.Single(connection.Meetings);
        Assert.Null(connection.Problem); // No message for a throttle
        var reads = provider.Reads;
        await connection.RefreshAsync();
        Assert.Equal(reads, provider.Reads); // Waits for Retry-After
    }

    [Fact]
    public async Task AdminConsentAndCancelledConnectsGiveTheirMessages()
    {
        var connection = Make();
        provider.ConnectFailure = new CalendarReadException(CalendarReadError.AdminConsentRequired);
        await connection.ConnectAsync(CalendarProvider.Microsoft, Ct);
        Assert.Equal(CalendarConnectionError.AdminConsentRequired, connection.Problem?.Error);
        Assert.False(connection.IsConnected);
        provider.ConnectFailure = new CalendarReadException(CalendarReadError.Cancelled);
        await connection.ConnectAsync(CalendarProvider.Microsoft, Ct);
        Assert.Null(connection.Problem); // Cancelled in the browser: no message
        Assert.False(connection.Busy);
    }

    [Fact]
    public void UnreadableSavedBlobAsksToConnectAgain()
    {
        var settings = Settings();
        settings.CalendarConnectionBlob = JsonNode.Parse("""{"version":2,"connected":true}""");
        var connection = Make(settings);
        Assert.Equal(CalendarConnectionError.RestoreFailed, connection.Problem?.Error);
        Assert.False(connection.IsConnected);
    }

    [Fact]
    public async Task UnconfiguredProviderCannotConnect()
    {
        provider.IsConfigured = false;
        var connection = Make();
        Assert.False(connection.IsProviderConfigured(CalendarProvider.Microsoft));
        Assert.False(connection.IsProviderConfigured(CalendarProvider.Google));
        await connection.ConnectAsync(CalendarProvider.Microsoft, Ct);
        Assert.False(connection.IsConnected);
    }

    private static async Task WaitIdle(CalendarConnection connection)
    {
        for (var i = 0; i < 200 && connection.Busy; i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }
}
