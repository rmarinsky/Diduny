using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Google;
using Diduny.Win.Core.Calendar.Microsoft;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.OAuth;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Calendar;

/// <summary>Routes each request to a handler; records the method, URL, headers and body. Never reaches the network.</summary>
internal sealed class RoutedHttp(Func<HttpRequestMessage, string, (int Status, string Body)> route) : HttpMessageHandler
{
    public List<(HttpMethod Method, string Url, string Body, string? Prefer)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var prefer = request.Headers.TryGetValues("Prefer", out var values) ? string.Join(",", values) : null;
        Requests.Add((request.Method, request.RequestUri!.ToString(), body, prefer));
        var (status, text) = route(request, body);
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        return response;
    }
}

internal sealed class FakeMicrosoftAuthorizer : IMicrosoftAuthorizer
{
    public const string AccountKey = "00000000-0000-0000-0000-000000000001.00000000-0000-0000-0000-0000000000aa";

    public int Refreshes { get; private set; }

    public List<string> Removed { get; } = [];

    public Task<MicrosoftSignIn> SignInAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new MicrosoftSignIn(AccountKey, "fake-graph-token"));

    public Task<string> AccessTokenAsync(string accountKey, bool forceRefresh, CancellationToken cancellationToken)
    {
        if (forceRefresh)
        {
            Refreshes += 1;
        }

        return Task.FromResult("fake-graph-token");
    }

    public Task RemoveAsync(string accountKey, CancellationToken cancellationToken)
    {
        Removed.Add(accountKey);
        return Task.CompletedTask;
    }
}

// Spec 12 section 14.2 (Stream A): the Google and Microsoft providers against the fake-data fixtures in
// shared/api/calendar/. No test calls a real Microsoft or Google endpoint.
public sealed class CalendarProviderFixtureTests
{
    private const string GoogleSub = "100000000000000000001";

    private static readonly CalendarOAuthConfig Configured = new("fake-ms-client", "fake-google-client", "fake-google-secret");

    private static readonly CalendarAccount GoogleAccount = new(CalendarProvider.Google, GoogleSub, "person@example.com", null);

    private static readonly CalendarAccount MicrosoftAccount = new(CalendarProvider.Microsoft, FakeMicrosoftAuthorizer.AccountKey, "person@example.com", "Test Person");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Fixture(string name) => File.ReadAllText(SharedFiles.Path("api", "calendar", name));

    private static JsonNode Expected(string name) => JsonNode.Parse(Fixture(name))!;

    private static JsonNode? Actual(IReadOnlyList<CalendarMeeting> meetings) => JsonNode.Parse(LibraryJson.Serialize(meetings));

    private static (int, string) GoogleRoute(HttpRequestMessage request, string body)
    {
        var url = request.RequestUri!.ToString();
        if (url.StartsWith(GoogleCalendarProvider.TokenEndpoint, StringComparison.Ordinal))
        {
            return (200, Fixture("google.token.response.json"));
        }

        if (url.Contains("/users/me/calendarList", StringComparison.Ordinal))
        {
            return (200, Fixture("google.calendarList.response.json"));
        }

        if (url.Contains("/events?", StringComparison.Ordinal))
        {
            return (200, Fixture(url.Contains("pageToken=fake-page-2", StringComparison.Ordinal) ? "google.events.page2.response.json" : "google.events.page1.response.json"));
        }

        if (url.StartsWith(GoogleCalendarProvider.RevokeEndpoint, StringComparison.Ordinal))
        {
            return (200, "{}");
        }

        return (404, "{}");
    }

    private static GoogleCalendarProvider Google(RoutedHttp http, MemorySecretStore secrets, Func<string, Task>? browser = null) =>
        new(Configured, http, secrets, browser ?? (_ => Task.CompletedTask), () => "Done", timeZone: TimeZoneInfo.Utc, loopbackTimeout: TimeSpan.FromSeconds(10));

    private static MemorySecretStore SignedInSecrets() =>
        new(new Dictionary<string, string> { [GoogleCalendarProvider.RefreshTokenKey(GoogleSub)] = "fake-google-refresh-token" });

    [Fact]
    public async Task Google_connect_runs_pkce_loopback_and_stores_the_refresh_token()
    {
        var http = new RoutedHttp(GoogleRoute);
        var secrets = new MemorySecretStore();
        string? authorizeUrl = null;
        using var browserClient = new HttpClient();
        Task<HttpResponseMessage>? callback = null;
        var provider = Google(http, secrets, url =>
        {
            // A real browser opens the page and returns at once; the redirect arrives later.
            authorizeUrl = url;
            var query = LoopbackAuthorization.ParseQuery(new Uri(url).Query);
            callback = browserClient.GetAsync(query["redirect_uri"] + "?code=fake-code&state=" + Uri.EscapeDataString(query["state"]), Ct);
            return Task.CompletedTask;
        });

        var account = await provider.ConnectAsync(Ct);

        using (var page = await callback!)
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        }

        Assert.Equal(GoogleSub, account.AccountKey);
        Assert.Equal("person@example.com", account.Email);
        Assert.Equal("fake-google-refresh-token", secrets.Read(GoogleCalendarProvider.RefreshTokenKey(GoogleSub)));
        var authorize = LoopbackAuthorization.ParseQuery(new Uri(authorizeUrl!).Query);
        Assert.Equal("S256", authorize["code_challenge_method"]);
        Assert.Equal("offline", authorize["access_type"]);
        Assert.StartsWith("http://127.0.0.1:", authorize["redirect_uri"], StringComparison.Ordinal);
        Assert.Contains("calendar.readonly", authorize["scope"], StringComparison.Ordinal);
        var exchange = LoopbackAuthorization.ParseQuery(http.Requests.Single().Body);
        Assert.Equal("authorization_code", exchange["grant_type"]);
        Assert.Equal("fake-code", exchange["code"]);
        Assert.Equal("fake-google-secret", exchange["client_secret"]);
        Assert.Equal(authorize["code_challenge"], PkcePair.ChallengeFor(exchange["code_verifier"]));
    }

    [Fact]
    public async Task Google_calendar_list_maps_titles_colors_and_kinds()
    {
        var provider = Google(new RoutedHttp(GoogleRoute), SignedInSecrets());

        var calendars = await provider.ListCalendarsAsync(GoogleAccount, Ct);

        Assert.Equal(["Work", "Team", "Birthdays", "Holidays in Ukraine", "Shared schedule"], calendars.Select(c => c.Title));
        Assert.Equal("google:" + GoogleSub + ":person@example.com", calendars[0].CalendarId);
        Assert.Equal(0x4285f4u, calendars[0].ColorRgb);
        Assert.True(calendars[0].CanEdit);
        Assert.True(calendars[2].IsBirthdays);
        Assert.True(calendars[3].IsSubscribed);
        Assert.True(calendars[4].IsSubscribed);
        Assert.False(calendars[1].IsSubscribed);
    }

    [Fact]
    public async Task Google_events_follow_page_tokens_and_match_the_expected_meetings()
    {
        var http = new RoutedHttp(GoogleRoute);
        var provider = Google(http, SignedInSecrets());
        var from = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);

        var meetings = await provider.ReadMeetingsAsync(GoogleAccount, ["google:" + GoogleSub + ":person@example.com"], from, from.AddDays(14), Ct);

        SharedFiles.AssertJsonEqual(Expected("google.events.expected.json"), Actual(meetings));
        var events = http.Requests.Where(r => r.Url.Contains("/events?", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, events.Count);
        Assert.Contains("singleEvents=true", events[0].Url, StringComparison.Ordinal);
        Assert.Contains("timeMin=2026-12-07T00%3A00%3A00Z", events[0].Url, StringComparison.Ordinal);
        Assert.Equal("refresh_token", LoopbackAuthorization.ParseQuery(http.Requests[0].Body)["grant_type"]);
        Assert.Equal("https://calendar.example.test/event?eid=fake1", provider.WebLink(meetings[0].Id));
    }

    [Fact]
    public async Task Google_invalid_grant_on_refresh_is_sign_in_again()
    {
        var http = new RoutedHttp((_, _) => (400, Fixture("google.token.invalid-grant.response.json")));
        var provider = Google(http, SignedInSecrets());

        var error = await Assert.ThrowsAsync<CalendarReadException>(() => provider.ListCalendarsAsync(GoogleAccount, Ct));

        Assert.Equal(CalendarReadError.SignInAgain, error.Error);
    }

    [Fact]
    public async Task Google_rate_limit_is_throttled()
    {
        var http = new RoutedHttp((request, body) => request.RequestUri!.ToString().Contains("calendarList", StringComparison.Ordinal)
            ? (403, Fixture("google.rate-limit.response.json"))
            : GoogleRoute(request, body));
        var provider = Google(http, SignedInSecrets());

        var error = await Assert.ThrowsAsync<CalendarReadException>(() => provider.ListCalendarsAsync(GoogleAccount, Ct));

        Assert.Equal(CalendarReadError.Throttled, error.Error);
    }

    [Fact]
    public async Task Google_remove_revokes_and_deletes_the_refresh_token()
    {
        var http = new RoutedHttp(GoogleRoute);
        var secrets = SignedInSecrets();
        var provider = Google(http, secrets);

        await provider.RemoveAsync(GoogleAccount, Ct);

        Assert.Null(secrets.Read(GoogleCalendarProvider.RefreshTokenKey(GoogleSub)));
        var revoke = Assert.Single(http.Requests);
        Assert.StartsWith(GoogleCalendarProvider.RevokeEndpoint, revoke.Url, StringComparison.Ordinal);
        Assert.Equal("fake-google-refresh-token", LoopbackAuthorization.ParseQuery(revoke.Body)["token"]);
    }

    [Fact]
    public async Task Google_unconfigured_connect_is_not_configured()
    {
        var provider = new GoogleCalendarProvider(new CalendarOAuthConfig(null, null, null), new RoutedHttp(GoogleRoute), new MemorySecretStore(), _ => Task.CompletedTask, () => "Done");

        var error = await Assert.ThrowsAsync<CalendarReadException>(() => provider.ConnectAsync(Ct));

        Assert.Equal(CalendarReadError.NotConfigured, error.Error);
    }

    private static (int, string) GraphRoute(HttpRequestMessage request, string body)
    {
        var url = request.RequestUri!.ToString();
        if (url.Contains("/me/calendars?", StringComparison.Ordinal))
        {
            return (200, Fixture("graph.calendars.response.json"));
        }

        if (url.EndsWith("/$batch", StringComparison.Ordinal))
        {
            return (200, Fixture("graph.batch.response.json"));
        }

        if (url.Contains("calendarView", StringComparison.Ordinal))
        {
            return (200, Fixture("graph.calendarView.page2.response.json"));
        }

        if (url.Contains("/me?", StringComparison.Ordinal))
        {
            return (200, Fixture("graph.me.response.json"));
        }

        return (404, "{}");
    }

    [Fact]
    public async Task Graph_connect_reads_the_account_from_me()
    {
        var provider = new GraphCalendarProvider(Configured, new RoutedHttp(GraphRoute), new FakeMicrosoftAuthorizer(), TimeZoneInfo.Utc);

        var account = await provider.ConnectAsync(Ct);

        Assert.Equal(MicrosoftAccount, account);
    }

    [Fact]
    public async Task Graph_calendars_map_birthdays_and_subscribed()
    {
        var provider = new GraphCalendarProvider(Configured, new RoutedHttp(GraphRoute), new FakeMicrosoftAuthorizer(), TimeZoneInfo.Utc);

        var calendars = await provider.ListCalendarsAsync(MicrosoftAccount, Ct);

        Assert.Equal(["Calendar", "Birthdays", "Team schedule"], calendars.Select(c => c.Title));
        Assert.Equal("ms:" + FakeMicrosoftAuthorizer.AccountKey + ":AAMkCal0001", calendars[0].CalendarId);
        Assert.True(calendars[1].IsBirthdays);
        Assert.False(calendars[1].IsSubscribed);
        Assert.True(calendars[2].IsSubscribed);
        Assert.Null(calendars[1].ColorRgb);
    }

    [Fact]
    public async Task Graph_batch_and_next_link_match_the_expected_meetings()
    {
        var http = new RoutedHttp(GraphRoute);
        var provider = new GraphCalendarProvider(Configured, http, new FakeMicrosoftAuthorizer(), TimeZoneInfo.Utc);
        var prefix = "ms:" + FakeMicrosoftAuthorizer.AccountKey + ":";
        var from = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);

        var meetings = await provider.ReadMeetingsAsync(MicrosoftAccount, [prefix + "AAMkCal0001", prefix + "AAMkCal0003"], from, from.AddDays(7), Ct);

        var expected = Expected("graph.events.expected.json").AsArray();
        var actual = Actual([.. meetings.OrderBy(m => m.Start)])!.AsArray();
        SharedFiles.AssertJsonEqual(
            new JsonArray([.. expected.OrderBy(m => m!["start"]!.GetValue<string>()).Select(m => m!.DeepClone())]),
            actual);
        var batch = JsonNode.Parse(http.Requests.Single(r => r.Url.EndsWith("/$batch", StringComparison.Ordinal)).Body)!["requests"]!.AsArray();
        Assert.Equal(2, batch.Count);
        Assert.Contains("/me/calendars/AAMkCal0003/calendarView?startDateTime=2026-12-07T00%3A00%3A00Z", batch[1]!["url"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("outlook.timezone=\"UTC\"", batch[0]!["headers"]!["Prefer"]!.GetValue<string>(), StringComparison.Ordinal);
        var page2 = http.Requests.Single(r => r.Url.Contains("calendarView", StringComparison.Ordinal));
        Assert.Contains("outlook.body-content-type=\"text\"", page2.Prefer, StringComparison.Ordinal);
        Assert.Equal("https://outlook.example.test/calendar/item/fake1", provider.WebLink(prefix + "AAMkCal0001/AAMkSeries01/1796720400"));
    }

    [Fact]
    public async Task Graph_throttled_batch_item_is_throttled_with_retry_after()
    {
        var http = new RoutedHttp((request, body) => request.RequestUri!.ToString().EndsWith("/$batch", StringComparison.Ordinal)
            ? (200, Fixture("graph.batch.throttled.response.json"))
            : GraphRoute(request, body));
        var provider = new GraphCalendarProvider(Configured, http, new FakeMicrosoftAuthorizer(), TimeZoneInfo.Utc);

        var error = await Assert.ThrowsAsync<CalendarReadException>(() => provider.ReadMeetingsAsync(
            MicrosoftAccount, ["ms:" + FakeMicrosoftAuthorizer.AccountKey + ":AAMkCal0001"], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), Ct));

        Assert.Equal(CalendarReadError.Throttled, error.Error);
        Assert.Equal(TimeSpan.FromSeconds(30), error.RetryAfter);
    }

    [Fact]
    public async Task Graph_401_refreshes_once_then_is_sign_in_again()
    {
        var authorizer = new FakeMicrosoftAuthorizer();
        var provider = new GraphCalendarProvider(Configured, new RoutedHttp((_, _) => (401, "{\"error\":{\"code\":\"InvalidAuthenticationToken\"}}")), authorizer, TimeZoneInfo.Utc);

        var error = await Assert.ThrowsAsync<CalendarReadException>(() => provider.ListCalendarsAsync(MicrosoftAccount, Ct));

        Assert.Equal(CalendarReadError.SignInAgain, error.Error);
        Assert.Equal(1, authorizer.Refreshes);
    }

    [Fact]
    public void Graph_aadsts65001_fixture_is_admin_consent_required()
    {
        var fixture = Expected("graph.token.aadsts65001.response.json");

        var error = MicrosoftErrors.Classify(fixture["error"]!.GetValue<string>(), fixture["error_description"]!.GetValue<string>());

        Assert.Equal(CalendarReadError.AdminConsentRequired, error);
        Assert.Equal(CalendarReadError.SignInAgain, MicrosoftErrors.Classify("invalid_grant", "AADSTS70008: expired"));
        Assert.Equal(CalendarReadError.Cancelled, MicrosoftErrors.Classify("authentication_canceled", null));
    }

    [Fact]
    public async Task Loopback_wrong_state_gets_404_and_keeps_waiting()
    {
        var loopback = new LoopbackAuthorization("Done", TimeSpan.FromSeconds(10));
        using var browser = new HttpClient();
        Task<(HttpStatusCode Wrong, HttpStatusCode Good)>? browserTask = null;

        var (redirect, response) = await loopback.AuthorizeAsync(
            uri => "https://auth.example.test/?redirect_uri=" + Uri.EscapeDataString(uri),
            url =>
            {
                var redirectUri = LoopbackAuthorization.ParseQuery(new Uri(url).Query)["redirect_uri"];
                browserTask = Task.Run(async () =>
                {
                    using var bad = await browser.GetAsync(redirectUri + "?code=stolen&state=wrong", Ct);
                    using var good = await browser.GetAsync(redirectUri + "?code=fake-code&state=" + Uri.EscapeDataString(loopback.State), Ct);
                    return (bad.StatusCode, good.StatusCode);
                });
                return Task.CompletedTask;
            },
            Ct);

        var (wrong, ok) = await browserTask!;
        Assert.Equal(HttpStatusCode.OK, ok);
        Assert.Equal(HttpStatusCode.NotFound, wrong);
        Assert.Equal("fake-code", response.Code);
        Assert.StartsWith("http://127.0.0.1:", redirect, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Loopback_times_out_without_a_redirect()
    {
        var loopback = new LoopbackAuthorization("Done", TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAsync<TimeoutException>(() => loopback.AuthorizeAsync(uri => "https://auth.example.test/", _ => Task.CompletedTask, Ct));
    }
}
