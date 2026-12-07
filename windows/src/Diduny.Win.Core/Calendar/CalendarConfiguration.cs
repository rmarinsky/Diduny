using System.Text.Json.Nodes;

namespace Diduny.Win.Core.Calendar;

/// <summary>Port of: CalendarConfiguration.ReminderStyle.</summary>
public enum CalendarReminderStyle
{
    FullScreen,
    Window,
    Off,
}

// Port of: CalendarConfiguration (Diduny/Core/Calendar/CalendarConnection.swift)
/// <summary>
/// The settings blob <c>calendar.connection.v1</c> (spec 12 section 2.1), plus <c>accounts</c> [new for Windows].
/// Saved settings from older releases lack newer keys; each missing key keeps its default.
/// </summary>
public sealed class CalendarConfiguration
{
    public int Version { get; set; } = 1;

    public bool Connected { get; set; }

    public HashSet<string> Selected { get; set; } = new(StringComparer.Ordinal);

    public int DisplayMinutes { get; set; } = 60;

    /// <summary>Minutes before the start for the compact heads-up; 0 turns it off.</summary>
    public int ReminderMinutes { get; set; } = 5;

    public bool Popup { get; set; }

    public bool FullScreen { get; set; } = true;

    public bool RecordOnJoin { get; set; } = true;

    /// <summary>Retired on the Mac; read and kept, never used.</summary>
    public bool LocalRecording { get; set; } = true;

    public bool RepeatDuringMeeting { get; set; } = true;

    /// <summary>Win: the <c>StartMenuInternet</c> key name of the chosen browser; null = the default browser.</summary>
    public string? BrowserBundleId { get; set; }

    public bool OpenInApps { get; set; }

    public bool HideNames { get; set; }

    public bool ShowTomorrow { get; set; } = true;

    public bool ShowWithoutLink { get; set; } = true;

    /// <summary>"Show agendas and people": agendas, places and attendees are read and past recordings are linked.</summary>
    public bool EventDetails { get; set; } = true;

    public CalendarReminderLedger Ledger { get; set; } = new();

    public bool MigratedToEarlyReminder { get; set; } = true;

    /// <summary>[new for Windows] The connected Microsoft and Google accounts (Q55: any number).</summary>
    public List<CalendarAccount> Accounts { get; set; } = [];

    public CalendarReminderStyle ReminderStyle
    {
        get => FullScreen ? CalendarReminderStyle.FullScreen : Popup ? CalendarReminderStyle.Window : CalendarReminderStyle.Off;
        set
        {
            FullScreen = value == CalendarReminderStyle.FullScreen;
            Popup = value == CalendarReminderStyle.Window;
        }
    }

    public CalendarConfiguration Clone() => FromJson(ToJson())!;

    public JsonObject ToJson()
    {
        var obj = new JsonObject
        {
            ["version"] = Version,
            ["connected"] = Connected,
            ["selected"] = new JsonArray([.. Selected.Order(StringComparer.Ordinal).Select(s => (JsonNode)s)]),
            ["displayMinutes"] = DisplayMinutes,
            ["reminderMinutes"] = ReminderMinutes,
            ["popup"] = Popup,
            ["fullScreen"] = FullScreen,
            ["recordOnJoin"] = RecordOnJoin,
            ["localRecording"] = LocalRecording,
            ["repeatDuringMeeting"] = RepeatDuringMeeting,
            ["openInApps"] = OpenInApps,
            ["hideNames"] = HideNames,
            ["showTomorrow"] = ShowTomorrow,
            ["showWithoutLink"] = ShowWithoutLink,
            ["eventDetails"] = EventDetails,
            ["ledger"] = Ledger.ToJson(),
            ["migratedToEarlyReminder"] = MigratedToEarlyReminder,
            ["accounts"] = new JsonArray([.. Accounts.Select(a => (JsonNode)AccountJson(a))]),
        };
        if (BrowserBundleId is not null)
        {
            obj["browserBundleID"] = BrowserBundleId;
        }

        return obj;
    }

    /// <summary>Port of: CalendarConfiguration.init(from:). Null when <paramref name="node"/> is not an object.</summary>
    public static CalendarConfiguration? FromJson(JsonNode? node)
    {
        if (node is not JsonObject obj)
        {
            return null;
        }

        var defaults = new CalendarConfiguration();
        var configuration = new CalendarConfiguration
        {
            Version = Int(obj, "version") ?? defaults.Version,
            Connected = Bool(obj, "connected") ?? defaults.Connected,
            Selected = obj["selected"] is JsonArray selected
                ? selected.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal),
            // Values outside the current pickers snap to the nearest choice instead of showing blank.
            DisplayMinutes = Nearest(Int(obj, "displayMinutes") ?? defaults.DisplayMinutes, [15, 60, 1440]),
            ReminderMinutes = Nearest(Int(obj, "reminderMinutes") ?? defaults.ReminderMinutes, [0, 1, 5, 15, 60]),
            Popup = Bool(obj, "popup") ?? defaults.Popup,
            FullScreen = Bool(obj, "fullScreen") ?? defaults.FullScreen,
            RecordOnJoin = Bool(obj, "recordOnJoin") ?? defaults.RecordOnJoin,
            LocalRecording = Bool(obj, "localRecording") ?? defaults.LocalRecording,
            RepeatDuringMeeting = Bool(obj, "repeatDuringMeeting") ?? defaults.RepeatDuringMeeting,
            BrowserBundleId = obj["browserBundleID"] is JsonValue browser && browser.TryGetValue<string>(out var b) ? b : null,
            OpenInApps = Bool(obj, "openInApps") ?? defaults.OpenInApps,
            HideNames = Bool(obj, "hideNames") ?? defaults.HideNames,
            ShowTomorrow = Bool(obj, "showTomorrow") ?? defaults.ShowTomorrow,
            ShowWithoutLink = Bool(obj, "showWithoutLink") ?? defaults.ShowWithoutLink,
            EventDetails = Bool(obj, "eventDetails") ?? defaults.EventDetails,
            Ledger = CalendarReminderLedger.FromJson(obj["ledger"]),
            Accounts = obj["accounts"] is JsonArray accounts ? [.. accounts.Select(ReadAccount).OfType<CalendarAccount>()] : [],
        };
        if (Bool(obj, "migratedToEarlyReminder") != true)
        {
            // "At start time" was the old single reminder; it is now the full-screen one, plus the heads-up.
            if (configuration.ReminderMinutes == 0)
            {
                configuration.ReminderMinutes = defaults.ReminderMinutes;
            }

            configuration.RecordOnJoin = true;
        }

        configuration.MigratedToEarlyReminder = true;
        return configuration;
    }

    public static string ProviderName(CalendarProvider provider) => provider == CalendarProvider.Microsoft ? "microsoft" : "google";

    private static JsonObject AccountJson(CalendarAccount account)
    {
        var obj = new JsonObject
        {
            ["provider"] = ProviderName(account.Provider),
            ["accountKey"] = account.AccountKey,
            ["email"] = account.Email,
        };
        if (account.DisplayName is not null)
        {
            obj["displayName"] = account.DisplayName;
        }

        return obj;
    }

    private static CalendarAccount? ReadAccount(JsonNode? node)
    {
        if (node is not JsonObject obj)
        {
            return null;
        }

        string? Text(string key) => obj[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        CalendarProvider? provider = Text("provider") switch
        {
            "microsoft" => CalendarProvider.Microsoft,
            "google" => CalendarProvider.Google,
            _ => null,
        };
        return provider is { } p && Text("accountKey") is { Length: > 0 } key
            ? new CalendarAccount(p, key, Text("email") ?? string.Empty, Text("displayName"))
            : null;
    }

    private static int Nearest(int value, int[] choices) => choices.MinBy(c => Math.Abs(c - value));

    private static bool? Bool(JsonObject obj, string key) => obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    private static int? Int(JsonObject obj, string key)
    {
        if (obj[key] is not JsonValue v)
        {
            return null;
        }

        if (v.TryGetValue<int>(out var i))
        {
            return i;
        }

        return v.TryGetValue<double>(out var d) && double.IsFinite(d) ? (int)d : null;
    }
}
