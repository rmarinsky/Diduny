using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.OAuth;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Calendar.Google;

/// <summary>
/// Google Calendar (spec 12 sections 1.2, 2.2-2.7) [new for Windows]. Connect runs the PKCE loopback flow in the system
/// browser; the app exchanges the code itself with the Desktop client secret (OPEN-QUESTION Q52). The refresh token goes
/// to Credential Manager (<c>calendar.google.&lt;sub&gt;.refreshToken</c>), access tokens stay in memory.
/// Logs carry only status and error codes.
/// </summary>
public sealed class GoogleCalendarProvider : ICalendarProvider, ICalendarWebLinks
{
    public const string AuthorizeEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    public const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";
    public const string ApiBase = "https://www.googleapis.com/calendar/v3";

    /// <summary>OPEN-QUESTION Q68: one scope, <c>calendar.readonly</c>.</summary>
    public const string Scopes = "openid email https://www.googleapis.com/auth/calendar.readonly";

    private const string EventFields =
        "nextPageToken,items(id,status,summary,description,location,start,end,attendees,organizer,conferenceData/entryPoints,hangoutLink,htmlLink,updated,recurringEventId,originalStartTime,eventType)";

    private readonly CalendarOAuthConfig config;
    private readonly HttpClient http;
    private readonly ISecretStore secrets;
    private readonly Func<string, Task> openBrowser;
    private readonly Func<string> successPageText;
    private readonly IWallClock clock;
    private readonly TimeZoneInfo timeZone;
    private readonly TimeSpan? loopbackTimeout;
    private readonly Dictionary<string, (string Token, DateTimeOffset Expires)> accessTokens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<CalendarInfo>> calendarCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> webLinks = new(StringComparer.Ordinal);

    public GoogleCalendarProvider(
        CalendarOAuthConfig config,
        HttpMessageHandler handler,
        ISecretStore secrets,
        Func<string, Task> openBrowser,
        Func<string> successPageText,
        IWallClock? clock = null,
        TimeZoneInfo? timeZone = null,
        TimeSpan? loopbackTimeout = null)
    {
        this.config = config;
        http = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        this.secrets = secrets;
        this.openBrowser = openBrowser;
        this.successPageText = successPageText;
        this.clock = clock ?? SystemWallClock.Instance;
        this.timeZone = timeZone ?? TimeZoneInfo.Local;
        this.loopbackTimeout = loopbackTimeout;
    }

    public CalendarProvider Provider => CalendarProvider.Google;

    public bool IsConfigured => config.GoogleConfigured;

    public static string RefreshTokenKey(string accountKey) => "calendar.google." + accountKey + ".refreshToken";

    public string? WebLink(string meetingId) => webLinks.GetValueOrDefault(meetingId);

    public async Task<CalendarAccount> ConnectAsync(CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            throw new CalendarReadException(CalendarReadError.NotConfigured);
        }

        var loopback = new LoopbackAuthorization(successPageText(), loopbackTimeout);
        string redirectUri;
        LoopbackResponse response;
        try
        {
            (redirectUri, response) = await loopback.AuthorizeAsync(
                redirect => AuthorizeEndpoint + "?" + Form(
                    ("client_id", config.GoogleClientId!),
                    ("redirect_uri", redirect),
                    ("response_type", "code"),
                    ("scope", Scopes),
                    ("state", loopback.State),
                    ("code_challenge", loopback.Pkce.Challenge),
                    ("code_challenge_method", "S256"),
                    ("access_type", "offline"),
                    ("prompt", "consent select_account")),
                openBrowser,
                cancellationToken);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            throw new CalendarReadException(CalendarReadError.Cancelled);
        }
        catch (HttpListenerException)
        {
            throw new CalendarReadException(CalendarReadError.Other);
        }

        if (response.Code is not { Length: > 0 } code)
        {
            Log.Network.Info($"google calendar consent ended error={Log.Public(response.Error ?? "none")}");
            throw new CalendarReadException(CalendarReadError.Cancelled);
        }

        var token = await TokenRequestAsync(
            [
                ("code", code), ("code_verifier", loopback.Pkce.Verifier), ("redirect_uri", redirectUri),
                ("client_id", config.GoogleClientId!), ("client_secret", config.GoogleClientSecret!), ("grant_type", "authorization_code"),
            ],
            cancellationToken);
        var claims = IdTokenClaims(Text(token, "id_token"));
        var sub = Text(claims, "sub");
        var refresh = Text(token, "refresh_token");
        if (sub is not { Length: > 0 } || refresh is not { Length: > 0 })
        {
            Log.Network.Info($"google calendar token response incomplete sub={sub is not null} refresh={refresh is not null}");
            throw new CalendarReadException(CalendarReadError.Other);
        }

        secrets.Write(RefreshTokenKey(sub), refresh);
        Remember(sub, token);
        return new CalendarAccount(CalendarProvider.Google, sub, Text(claims, "email") ?? string.Empty, null);
    }

    public async Task RemoveAsync(CalendarAccount account, CancellationToken cancellationToken)
    {
        var refresh = secrets.Read(RefreshTokenKey(account.AccountKey));
        secrets.Delete(RefreshTokenKey(account.AccountKey));
        accessTokens.Remove(account.AccountKey);
        calendarCache.Remove(account.AccountKey);
        if (refresh is null)
        {
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, RevokeEndpoint) { Content = FormContent([("token", refresh)]) };
            using var revoke = await http.SendAsync(request, cancellationToken);
            Log.Network.Info($"google calendar revoke status={(int)revoke.StatusCode}");
        }
        catch (HttpRequestException ex)
        {
            Log.Network.Info($"google calendar revoke failed {Log.Error(ex)}");
        }
    }

    public async Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CalendarAccount account, CancellationToken cancellationToken)
    {
        var result = new List<CalendarInfo>();
        string? pageToken = null;
        do
        {
            var url = ApiBase + "/users/me/calendarList?maxResults=250" + (pageToken is null ? string.Empty : "&pageToken=" + Uri.EscapeDataString(pageToken));
            var page = await GetJsonAsync(account, url, cancellationToken);
            foreach (var item in page["items"]?.AsArray() ?? [])
            {
                if (item is JsonObject calendar && MapCalendar(account, calendar) is { } info)
                {
                    result.Add(info);
                }
            }

            pageToken = Text(page, "nextPageToken");
        }
        while (pageToken is not null);

        calendarCache[account.AccountKey] = result;
        return result;
    }

    public async Task<IReadOnlyList<CalendarMeeting>> ReadMeetingsAsync(
        CalendarAccount account, IReadOnlyCollection<string> calendarIds, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        if (!calendarCache.TryGetValue(account.AccountKey, out var calendars))
        {
            calendars = await ListCalendarsAsync(account, cancellationToken);
        }

        var meetings = new List<CalendarMeeting>();
        foreach (var calendarId in calendarIds)
        {
            if (CalendarIds.RawCalendarId(account, calendarId) is not { } raw)
            {
                continue;
            }

            var calendar = calendars.FirstOrDefault(c => c.CalendarId == calendarId);
            string? pageToken = null;
            do
            {
                var url = ApiBase + "/calendars/" + Uri.EscapeDataString(raw) + "/events?" + Form(
                    ("timeMin", Rfc3339(from)), ("timeMax", Rfc3339(to)), ("singleEvents", "true"), ("orderBy", "startTime"),
                    ("maxResults", "250"), ("fields", EventFields)) + (pageToken is null ? string.Empty : "&pageToken=" + Uri.EscapeDataString(pageToken));
                var page = await GetJsonAsync(account, url, cancellationToken);
                foreach (var item in page["items"]?.AsArray() ?? [])
                {
                    if (item is JsonObject e && MapEvent(calendarId, calendar, e, timeZone) is { } mapped)
                    {
                        meetings.Add(mapped.Meeting);
                        if (mapped.WebLink is { } link)
                        {
                            webLinks[mapped.Meeting.Id] = link;
                        }
                    }
                }

                pageToken = Text(page, "nextPageToken");
            }
            while (pageToken is not null);
        }

        return meetings;
    }

    /// <summary>Section 2.5: a <c>calendarList</c> entry.</summary>
    public static CalendarInfo? MapCalendar(CalendarAccount account, JsonObject calendar)
    {
        if (Text(calendar, "id") is not { Length: > 0 } id)
        {
            return null;
        }

        var access = Text(calendar, "accessRole");
        var birthdays = id.EndsWith("#contacts@group.v.calendar.google.com", StringComparison.Ordinal);
        var subscribed = (id.EndsWith("@group.v.calendar.google.com", StringComparison.Ordinal) && access == "reader")
            || id.Contains("#holiday@", StringComparison.Ordinal);
        return new CalendarInfo(
            CalendarIds.CalendarId(account, id),
            Text(calendar, "summaryOverride") ?? Text(calendar, "summary") ?? id,
            account,
            HexColor(Text(calendar, "backgroundColor")),
            access is "owner" or "writer",
            birthdays,
            subscribed);
    }

    /// <summary>Section 2.4: one event of <c>/calendars/{id}/events</c>. Working-location and out-of-office entries are dropped.</summary>
    public static (CalendarMeeting Meeting, string? WebLink)? MapEvent(string calendarId, CalendarInfo? calendar, JsonObject e, TimeZoneInfo timeZone)
    {
        if (Text(e, "id") is not { Length: > 0 } id || Text(e, "eventType") is "workingLocation" or "outOfOffice")
        {
            return null;
        }

        var allDay = e["start"]?["date"] is not null;
        if (When(e["start"], timeZone) is not { } start || When(e["end"], timeZone) is not { } end)
        {
            return null;
        }

        var attendees = new List<CalendarAttendee>();
        CalendarResponse? mine = null;
        var hasSelf = false;
        foreach (var node in e["attendees"]?.AsArray() ?? [])
        {
            if (node is not JsonObject a)
            {
                continue;
            }

            var response = Response(Text(a, "responseStatus"));
            var self = Bool(a, "self");
            if (self)
            {
                hasSelf = true;
                mine = response;
            }

            attendees.Add(new CalendarAttendee
            {
                Name = CalendarMeetingRules.NilIfBlank(Text(a, "displayName")),
                Email = CalendarMeetingRules.NilIfBlank(Text(a, "email")),
                Response = response,
                IsOrganizer = Bool(a, "organizer"),
                IsCurrentUser = self,
            });
        }

        if (!hasSelf)
        {
            // No self attendee: the event is the person's own.
            mine = CalendarResponse.Accepted;
        }

        var video = e["conferenceData"]?["entryPoints"]?.AsArray()
            .OfType<JsonObject>().FirstOrDefault(p => Text(p, "entryPointType") == "video");
        var location = Text(e, "location");
        var description = Text(e, "description");
        var url = new[] { Text(video, "uri"), Text(e, "hangoutLink"), location, description }
            .Select(CalendarMeetingRules.JoinUrl).FirstOrDefault(u => u is not null);
        var recurring = Text(e, "recurringEventId");
        var occurrence = recurring is not null ? CalendarIds.Occurrence(When(e["originalStartTime"], timeZone)) : "single";
        var meeting = new CalendarMeeting
        {
            Id = CalendarIds.EventId(calendarId, recurring ?? id, occurrence),
            CalendarId = calendarId,
            Title = CalendarMeetingRules.NilIfBlank(Text(e, "summary")) ?? CalendarMeetingRules.UntitledEvent,
            Start = start,
            End = end,
            MeetingUrl = url,
            Cancelled = Text(e, "status") == "cancelled",
            Declined = mine == CalendarResponse.Declined,
            AllDay = allDay,
            Notes = CalendarMeetingRules.CleanedNotes(description),
            Location = CalendarMeetingRules.NilIfBlank(location),
            Attendees = attendees.Count == 0 ? null : attendees,
            CalendarTitle = calendar?.Title,
            CalendarColorRgb = calendar?.ColorRgb,
            EventIdentifier = id,
            LastModified = Date(Text(e, "updated")),
            MyResponse = mine,
        };
        return (meeting, Text(e, "htmlLink"));
    }

    internal static uint? HexColor(string? hex)
    {
        if (string.IsNullOrEmpty(hex) || hex[0] != '#' || hex.Length != 7)
        {
            return null;
        }

        return uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb) ? rgb : null;
    }

    private static CalendarResponse Response(string? status) => status switch
    {
        "accepted" => CalendarResponse.Accepted,
        "tentative" => CalendarResponse.Tentative,
        "declined" => CalendarResponse.Declined,
        "needsAction" => CalendarResponse.Pending,
        _ => CalendarResponse.Unknown,
    };

    /// <summary><c>dateTime</c> (RFC 3339), or an all-day <c>date</c> at local midnight.</summary>
    private static DateTimeOffset? When(JsonNode? node, TimeZoneInfo timeZone)
    {
        if (Text(node, "dateTime") is { } dateTime)
        {
            return Date(dateTime);
        }

        return Text(node, "date") is { } date && DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? CalendarMeetingRules.StartOf(day, timeZone)
            : null;
    }

    private static DateTimeOffset? Date(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value.ToUniversalTime() : null;

    private static string Rfc3339(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private async Task<JsonObject> GetJsonAsync(CalendarAccount account, string url, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await AccessTokenAsync(account, forceRefresh: attempt > 0, cancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                Log.Network.Info($"google calendar request failed {Log.Error(ex)}");
                throw new CalendarReadException(CalendarReadError.Network);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new CalendarReadException(CalendarReadError.Network);
            }

            using (response)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    return JsonNode.Parse(body) as JsonObject ?? [];
                }

                var reason = ErrorReason(body);
                Log.Network.Info($"google calendar status={(int)response.StatusCode} reason={Log.Public(reason ?? "none")}");
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    continue;
                }

                throw ErrorFor(response, reason);
            }
        }
    }

    internal static CalendarReadException ErrorFor(HttpResponseMessage response, string? reason)
    {
        var status = (int)response.StatusCode;
        var retry = response.Headers.RetryAfter?.Delta;
        if (status == 429 || (status == 403 && reason is "rateLimitExceeded" or "userRateLimitExceeded"))
        {
            return new CalendarReadException(CalendarReadError.Throttled, retry);
        }

        return status switch
        {
            401 => new CalendarReadException(CalendarReadError.SignInAgain),
            >= 500 => new CalendarReadException(CalendarReadError.Network),
            _ => new CalendarReadException(CalendarReadError.Other),
        };
    }

    private static string? ErrorReason(string body)
    {
        try
        {
            return JsonNode.Parse(body)?["error"]?["errors"]?[0]?["reason"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private async Task<string> AccessTokenAsync(CalendarAccount account, bool forceRefresh, CancellationToken cancellationToken)
    {
        if (!forceRefresh && accessTokens.TryGetValue(account.AccountKey, out var cached) && cached.Expires > clock.UtcNow.AddSeconds(60))
        {
            return cached.Token;
        }

        if (!IsConfigured)
        {
            throw new CalendarReadException(CalendarReadError.NotConfigured);
        }

        if (secrets.Read(RefreshTokenKey(account.AccountKey)) is not { Length: > 0 } refresh)
        {
            throw new CalendarReadException(CalendarReadError.SignInAgain);
        }

        var token = await TokenRequestAsync(
            [("refresh_token", refresh), ("client_id", config.GoogleClientId!), ("client_secret", config.GoogleClientSecret!), ("grant_type", "refresh_token")],
            cancellationToken);
        return Remember(account.AccountKey, token);
    }

    private string Remember(string accountKey, JsonObject token)
    {
        var access = Text(token, "access_token") ?? throw new CalendarReadException(CalendarReadError.Other);
        var expires = token["expires_in"] is JsonValue v && v.TryGetValue<int>(out var seconds) ? seconds : 3600;
        accessTokens[accountKey] = (access, clock.UtcNow.AddSeconds(expires));
        return access;
    }

    private async Task<JsonObject> TokenRequestAsync(IEnumerable<(string, string)> fields, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint) { Content = FormContent(fields) };
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            Log.Network.Info($"google token request failed {Log.Error(ex)}");
            throw new CalendarReadException(CalendarReadError.Network);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            JsonObject? json = null;
            try
            {
                json = JsonNode.Parse(body) as JsonObject;
            }
            catch (System.Text.Json.JsonException)
            {
            }

            if (response.IsSuccessStatusCode && json is not null)
            {
                return json;
            }

            var error = Text(json, "error");
            Log.Network.Info($"google token status={(int)response.StatusCode} error={Log.Public(error ?? "none")}");
            throw error == "invalid_grant"
                ? new CalendarReadException(CalendarReadError.SignInAgain)
                : (int)response.StatusCode >= 500 ? new CalendarReadException(CalendarReadError.Network) : new CalendarReadException(CalendarReadError.Other);
        }
    }

    /// <summary>The id token payload (no signature check: it came straight from the token endpoint over TLS).</summary>
    internal static JsonObject? IdTokenClaims(string? idToken)
    {
        var parts = idToken?.Split('.');
        if (parts is not { Length: >= 2 })
        {
            return null;
        }

        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
        try
        {
            return JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload))) as JsonObject;
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static FormUrlEncodedContent FormContent(IEnumerable<(string Key, string Value)> fields) =>
        new(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));

    private static string Form(params (string Key, string Value)[] fields) =>
        string.Join("&", fields.Select(f => Uri.EscapeDataString(f.Key) + "=" + Uri.EscapeDataString(f.Value)));

    private static string? Text(JsonNode? node, string key) => node?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool Bool(JsonNode? node, string key) => node?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}
