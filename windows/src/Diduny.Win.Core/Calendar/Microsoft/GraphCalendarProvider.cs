using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Calendar.Microsoft;

/// <summary>A Microsoft sign-in: the MSAL home account id and an access token for Graph.</summary>
public sealed record MicrosoftSignIn(string AccountKey, string AccessToken);

/// <summary>
/// The MSAL side of the Microsoft provider (spec 12 section 2.2): interactive sign-in in the system browser, silent
/// tokens from the DPAPI cache, account removal. The app implements it with MSAL.NET; tests use a fake. Implementations
/// throw <see cref="CalendarReadException"/>, mapped with <see cref="MicrosoftErrors.Classify"/>.
/// </summary>
public interface IMicrosoftAuthorizer
{
    Task<MicrosoftSignIn> SignInAsync(CancellationToken cancellationToken);

    Task<string> AccessTokenAsync(string accountKey, bool forceRefresh, CancellationToken cancellationToken);

    Task RemoveAsync(string accountKey, CancellationToken cancellationToken);
}

/// <summary>Section 2.7: MSAL error codes to the calendar errors.</summary>
public static class MicrosoftErrors
{
    /// <summary>
    /// AADSTS65001, AADSTS90094 or <c>consent_required</c> (in the code or the message): the company blocks user
    /// consent. A cancelled browser is Cancelled; an expired or revoked grant is SignInAgain.
    /// </summary>
    public static CalendarReadError Classify(string? errorCode, string? message)
    {
        var text = (errorCode ?? string.Empty) + " " + (message ?? string.Empty);
        if (text.Contains("AADSTS65001", StringComparison.Ordinal) || text.Contains("AADSTS90094", StringComparison.Ordinal)
            || text.Contains("consent_required", StringComparison.Ordinal))
        {
            return CalendarReadError.AdminConsentRequired;
        }

        return errorCode switch
        {
            "authentication_canceled" or "access_denied" or "user_canceled" => CalendarReadError.Cancelled,
            "invalid_grant" or "interaction_required" or "user_null" or "no_account" or "no_tokens_found" => CalendarReadError.SignInAgain,
            "request_timeout" or "service_not_available" => CalendarReadError.Network,
            _ => CalendarReadError.Other,
        };
    }
}

/// <summary>
/// Microsoft 365 and Outlook.com through Microsoft Graph (spec 12 sections 2.2-2.7) [new for Windows]. Calendar views
/// go through <c>$batch</c> (up to 20 calendars per request) with UTC times and text bodies; pages follow
/// <c>@odata.nextLink</c>. Logs carry only status and error codes.
/// </summary>
public sealed class GraphCalendarProvider : ICalendarProvider, ICalendarWebLinks
{
    public const string GraphBase = "https://graph.microsoft.com/v1.0";
    public const int BatchSize = 20;

    private const string EventSelect =
        "id,subject,start,end,isAllDay,isCancelled,responseStatus,onlineMeeting,onlineMeetingUrl,location,body,attendees,organizer,webLink,lastModifiedDateTime,seriesMasterId,originalStart,type";

    private const string PreferHeader = "outlook.timezone=\"UTC\", outlook.body-content-type=\"text\"";

    private readonly CalendarOAuthConfig config;
    private readonly HttpClient http;
    private readonly IMicrosoftAuthorizer authorizer;
    private readonly TimeZoneInfo timeZone;
    private readonly Dictionary<string, IReadOnlyList<CalendarInfo>> calendarCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> webLinks = new(StringComparer.Ordinal);

    public GraphCalendarProvider(CalendarOAuthConfig config, HttpMessageHandler handler, IMicrosoftAuthorizer authorizer, TimeZoneInfo? timeZone = null)
    {
        this.config = config;
        http = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        this.authorizer = authorizer;
        this.timeZone = timeZone ?? TimeZoneInfo.Local;
    }

    public CalendarProvider Provider => CalendarProvider.Microsoft;

    public bool IsConfigured => config.MicrosoftConfigured;

    public string? WebLink(string meetingId) => webLinks.GetValueOrDefault(meetingId);

    public async Task<CalendarAccount> ConnectAsync(CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            throw new CalendarReadException(CalendarReadError.NotConfigured);
        }

        var signIn = await authorizer.SignInAsync(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, GraphBase + "/me?$select=displayName,mail,userPrincipalName");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", signIn.AccessToken);
        var me = await SendJsonAsync(request, cancellationToken);
        var email = Text(me, "mail") ?? Text(me, "userPrincipalName") ?? string.Empty;
        return new CalendarAccount(CalendarProvider.Microsoft, signIn.AccountKey, email, CalendarMeetingRules.NilIfBlank(Text(me, "displayName")));
    }

    public async Task RemoveAsync(CalendarAccount account, CancellationToken cancellationToken)
    {
        calendarCache.Remove(account.AccountKey);
        await authorizer.RemoveAsync(account.AccountKey, cancellationToken);
    }

    public async Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CalendarAccount account, CancellationToken cancellationToken)
    {
        var result = new List<CalendarInfo>();
        string? url = GraphBase + "/me/calendars?$select=id,name,hexColor,canEdit,owner,isDefaultCalendar&$top=100";
        while (url is not null)
        {
            var page = await GetAsync(account, url, cancellationToken);
            foreach (var item in page["value"]?.AsArray() ?? [])
            {
                if (item is JsonObject calendar && MapCalendar(account, calendar) is { } info)
                {
                    result.Add(info);
                }
            }

            url = Text(page, "@odata.nextLink");
        }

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

        var ids = calendarIds.Where(id => CalendarIds.BelongsTo(account, id)).ToList();
        var meetings = new List<CalendarMeeting>();
        foreach (var chunk in ids.Chunk(BatchSize))
        {
            var requests = new JsonArray();
            for (var i = 0; i < chunk.Length; i++)
            {
                var raw = CalendarIds.RawCalendarId(account, chunk[i])!;
                requests.Add(new JsonObject
                {
                    ["id"] = i.ToString(CultureInfo.InvariantCulture),
                    ["method"] = "GET",
                    ["url"] = "/me/calendars/" + Uri.EscapeDataString(raw) + "/calendarView?startDateTime=" + Uri.EscapeDataString(Iso(from))
                        + "&endDateTime=" + Uri.EscapeDataString(Iso(to)) + "&$top=100&$select=" + EventSelect,
                    ["headers"] = new JsonObject { ["Prefer"] = PreferHeader },
                });
            }

            var batch = await PostBatchAsync(account, new JsonObject { ["requests"] = requests }, cancellationToken);
            foreach (var node in batch["responses"]?.AsArray() ?? [])
            {
                if (node is not JsonObject response || !int.TryParse(Text(response, "id"), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                    || index < 0 || index >= chunk.Length)
                {
                    continue;
                }

                var status = response["status"] is JsonValue s && s.TryGetValue<int>(out var code) ? code : 0;
                if (status is < 200 or >= 300)
                {
                    var retry = response["headers"]?["Retry-After"] is JsonValue r && r.TryGetValue<string>(out var text)
                        && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var secondsValue) ? TimeSpan.FromSeconds(secondsValue) : (TimeSpan?)null;
                    Log.Network.Info($"graph batch item status={status} error={Log.Public(Text(response["body"]?["error"], "code") ?? "none")}");
                    throw ErrorFor(status, retry);
                }

                var calendarId = chunk[index];
                var calendar = calendars.FirstOrDefault(c => c.CalendarId == calendarId);
                var page = response["body"] as JsonObject ?? [];
                while (true)
                {
                    AddEvents(page, calendarId, calendar, account, meetings);
                    if (Text(page, "@odata.nextLink") is not { } next)
                    {
                        break;
                    }

                    page = await GetAsync(account, next, cancellationToken, prefer: true);
                }
            }
        }

        return meetings;
    }

    /// <summary>Section 2.5: one <c>/me/calendars</c> entry.</summary>
    public static CalendarInfo? MapCalendar(CalendarAccount account, JsonObject calendar)
    {
        if (Text(calendar, "id") is not { Length: > 0 } id)
        {
            return null;
        }

        var name = Text(calendar, "name") ?? id;
        var canEdit = Bool(calendar, "canEdit");
        var owner = Text(calendar["owner"], "address");
        // [unverified names] Outlook's birthday calendar is a read-only calendar named "Birthdays" / «Дні народження».
        var birthdays = !canEdit && name.Trim().ToLowerInvariant() is "birthdays" or "дні народження";
        var subscribed = !canEdit && owner is not null && !string.Equals(owner, account.Email, StringComparison.OrdinalIgnoreCase);
        return new CalendarInfo(CalendarIds.CalendarId(account, id), name, account, HexColor(Text(calendar, "hexColor")), canEdit, birthdays, subscribed);
    }

    /// <summary>Section 2.4: one event of <c>calendarView</c> (times in UTC, body as text).</summary>
    public static (CalendarMeeting Meeting, string? WebLink)? MapEvent(string calendarId, CalendarInfo? calendar, CalendarAccount account, JsonObject e, TimeZoneInfo timeZone)
    {
        if (Text(e, "id") is not { Length: > 0 } id)
        {
            return null;
        }

        var allDay = Bool(e, "isAllDay");
        if (When(e["start"], allDay, timeZone) is not { } start || When(e["end"], allDay, timeZone) is not { } end)
        {
            return null;
        }

        var attendees = new List<CalendarAttendee>();
        foreach (var node in e["attendees"]?.AsArray() ?? [])
        {
            if (node is not JsonObject a)
            {
                continue;
            }

            var email = CalendarMeetingRules.NilIfBlank(Text(a["emailAddress"], "address"));
            attendees.Add(new CalendarAttendee
            {
                Name = CalendarMeetingRules.NilIfBlank(Text(a["emailAddress"], "name")),
                Email = email,
                Response = Response(Text(a["status"], "response")),
                IsCurrentUser = email is not null && string.Equals(email, account.Email, StringComparison.OrdinalIgnoreCase),
            });
        }

        if (e["organizer"]?["emailAddress"] is JsonObject organizer)
        {
            var email = CalendarMeetingRules.NilIfBlank(Text(organizer, "address"));
            var index = email is null ? -1 : attendees.FindIndex(a => a.Email is not null && string.Equals(a.Email, email, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                attendees[index] = attendees[index] with { IsOrganizer = true };
            }
            else
            {
                attendees.Insert(0, new CalendarAttendee
                {
                    Name = CalendarMeetingRules.NilIfBlank(Text(organizer, "name")),
                    Email = email,
                    Response = CalendarResponse.Accepted,
                    IsOrganizer = true,
                    IsCurrentUser = email is not null && string.Equals(email, account.Email, StringComparison.OrdinalIgnoreCase),
                });
            }
        }

        var mine = Response(Text(e["responseStatus"], "response"));
        var location = Text(e["location"], "displayName");
        var body = Text(e["body"], "content");
        var url = new[] { Text(e["onlineMeeting"], "joinUrl"), Text(e, "onlineMeetingUrl"), location, body }
            .Select(CalendarMeetingRules.JoinUrl).FirstOrDefault(u => u is not null);
        var type = Text(e, "type");
        var occurrence = type is "occurrence" or "exception" ? CalendarIds.Occurrence(Date(Text(e, "originalStart"))) : "single";
        var meeting = new CalendarMeeting
        {
            Id = CalendarIds.EventId(calendarId, Text(e, "seriesMasterId") ?? id, occurrence),
            CalendarId = calendarId,
            Title = CalendarMeetingRules.NilIfBlank(Text(e, "subject")) ?? CalendarMeetingRules.UntitledEvent,
            Start = start,
            End = end,
            MeetingUrl = url,
            Cancelled = Bool(e, "isCancelled"),
            Declined = mine == CalendarResponse.Declined,
            AllDay = allDay,
            Notes = CalendarMeetingRules.CleanedNotes(body),
            Location = CalendarMeetingRules.NilIfBlank(location),
            Attendees = attendees.Count == 0 ? null : attendees,
            CalendarTitle = calendar?.Title,
            CalendarColorRgb = calendar?.ColorRgb,
            EventIdentifier = id,
            LastModified = Date(Text(e, "lastModifiedDateTime")),
            MyResponse = mine,
        };
        return (meeting, Text(e, "webLink"));
    }

    internal static CalendarReadException ErrorFor(int status, TimeSpan? retryAfter) => status switch
    {
        429 or 503 => new CalendarReadException(CalendarReadError.Throttled, retryAfter),
        401 => new CalendarReadException(CalendarReadError.SignInAgain),
        >= 500 => new CalendarReadException(CalendarReadError.Network),
        _ => new CalendarReadException(CalendarReadError.Other),
    };

    private void AddEvents(JsonObject page, string calendarId, CalendarInfo? calendar, CalendarAccount account, List<CalendarMeeting> meetings)
    {
        foreach (var item in page["value"]?.AsArray() ?? [])
        {
            if (item is JsonObject e && MapEvent(calendarId, calendar, account, e, timeZone) is { } mapped)
            {
                meetings.Add(mapped.Meeting);
                if (mapped.WebLink is { } link)
                {
                    webLinks[mapped.Meeting.Id] = link;
                }
            }
        }
    }

    /// <summary>accepted, organizer → accepted; tentativelyAccepted → tentative; declined; notResponded → pending; none → unknown.</summary>
    private static CalendarResponse Response(string? response) => response switch
    {
        "accepted" or "organizer" => CalendarResponse.Accepted,
        "tentativelyAccepted" => CalendarResponse.Tentative,
        "declined" => CalendarResponse.Declined,
        "notResponded" => CalendarResponse.Pending,
        _ => CalendarResponse.Unknown,
    };

    /// <summary>
    /// <c>{dateTime, timeZone: "UTC"}</c> (header <c>Prefer: outlook.timezone="UTC"</c>). An all-day event keeps its
    /// date at local midnight, as Google's <c>start.date</c>.
    /// </summary>
    private static DateTimeOffset? When(JsonNode? node, bool allDay, TimeZoneInfo timeZone)
    {
        if (Text(node, "dateTime") is not { } text
            || !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
        {
            return null;
        }

        return allDay ? CalendarMeetingRules.StartOf(utc.Date, timeZone) : new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
    }

    private static DateTimeOffset? Date(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value.ToUniversalTime() : null;

    private static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    internal static uint? HexColor(string? hex) => Google.GoogleCalendarProvider.HexColor(hex);

    private Task<JsonObject> GetAsync(CalendarAccount account, string url, CancellationToken cancellationToken, bool prefer = false) =>
        AuthorizedAsync(account, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (prefer)
            {
                request.Headers.TryAddWithoutValidation("Prefer", PreferHeader);
            }

            return request;
        }, cancellationToken);

    private Task<JsonObject> PostBatchAsync(CalendarAccount account, JsonObject body, CancellationToken cancellationToken) =>
        AuthorizedAsync(account, () => new HttpRequestMessage(HttpMethod.Post, GraphBase + "/$batch")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        }, cancellationToken);

    /// <summary>A 401 gets one silent token refresh; a second 401 is SignInAgain (section 2.7).</summary>
    private async Task<JsonObject> AuthorizedAsync(CalendarAccount account, Func<HttpRequestMessage> make, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await authorizer.AccessTokenAsync(account.AccountKey, forceRefresh: attempt > 0, cancellationToken);
            using var request = make();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            try
            {
                return await SendJsonAsync(request, cancellationToken);
            }
            catch (CalendarReadException ex) when (ex.Error == CalendarReadError.SignInAgain && attempt == 0)
            {
            }
        }
    }

    private async Task<JsonObject> SendJsonAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            Log.Network.Info($"graph request failed {Log.Error(ex)}");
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
                try
                {
                    return JsonNode.Parse(body) as JsonObject ?? [];
                }
                catch (System.Text.Json.JsonException)
                {
                    throw new CalendarReadException(CalendarReadError.Other);
                }
            }

            string? code = null;
            try
            {
                code = Text(JsonNode.Parse(body)?["error"], "code");
            }
            catch (System.Text.Json.JsonException)
            {
            }

            Log.Network.Info($"graph status={(int)response.StatusCode} error={Log.Public(code ?? "none")}");
            throw ErrorFor((int)response.StatusCode, response.Headers.RetryAfter?.Delta);
        }
    }

    private static string? Text(JsonNode? node, string key) => node?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool Bool(JsonNode? node, string key) => node?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}
