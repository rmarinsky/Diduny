using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Agents;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Search;

namespace Diduny.Win.Cli;

/// <summary>Port of the facts the Mac tool reads from <c>Recording</c> (Diduny/Core/Models/Recording.swift).</summary>
public static class RecordingFacts
{
    /// <summary>Port of: Recording.libraryDisplayName in English (the Mac tool has no localization bundle).</summary>
    public static string TypeName(Recording recording) => recording.IsYouTubeVideo ? "YouTube Video" : recording.Type switch
    {
        RecordingType.Voice => "Voice",
        RecordingType.Translation => "Translation",
        RecordingType.Meeting => "Meeting",
        RecordingType.MeetingTranslation => "Meeting Translation",
        _ => "File Transcription",
    };

    /// <summary>Port of: Recording.displayTitle.</summary>
    public static string DisplayTitle(Recording recording) => RecordingsSearch.SpecificTitle(recording) ?? TypeName(recording);

    /// <summary>Port of: Recording.allPeople: attendees, linked people and named speakers, repeats removed (case-insensitive).</summary>
    public static IReadOnlyList<string> AllPeople(Recording recording)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var names = (recording.CalendarMeeting?.Attendees ?? []).Select(a => a.Name ?? a.Email).OfType<string>()
            .Concat(recording.People ?? [])
            .Concat((recording.SpeakerNames?.Values ?? []).Order(StringComparer.Ordinal));
        return [.. names.Where(n => n.Length > 0 && seen.Add(n.ToLowerInvariant()))];
    }

    /// <summary>Port of: Recording.involves(person:): a case-insensitive part of an attendee, linked person, named speaker or email.</summary>
    public static bool Involves(Recording recording, string person)
    {
        var query = person.ToLowerInvariant();
        var emails = (recording.CalendarMeeting?.Attendees ?? []).Select(a => a.Email).OfType<string>();
        return AllPeople(recording).Concat(emails).Any(n => n.ToLowerInvariant().Contains(query, StringComparison.Ordinal));
    }

    /// <summary>Port of: CalendarAttendee.displayName.</summary>
    public static string DisplayName(CalendarAttendee attendee) =>
        NilIfBlank(attendee.Name) ?? attendee.Email ?? "Unknown attendee";

    public static string? NilIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}

// Port of: Render (DidunyCLI/Render.swift)
/// <summary>Markdown for people and agents, JSON with <c>--json</c>.</summary>
public sealed class Render(TimeZoneInfo zone)
{
    /// <summary>A random tag per run: text inside cannot close the block, because it cannot know the tag.</summary>
    public string UntrustedTag { get; } = "untrusted-" + Guid.NewGuid().ToString("N")[..8];

    public static string Time(double seconds)
    {
        var total = Math.Max(0, (int)seconds);
        return total >= 3600
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", total / 3600, total % 3600 / 60, total % 60)
            : string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", total / 60, total % 60);
    }

    public string Date(DateTimeOffset date) =>
        TimeZoneInfo.ConvertTime(date, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static string Iso(DateTimeOffset date) => LibraryJson.FormatDate(date);

    public static string Minutes(Recording recording) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)Math.Round(recording.EffectiveDurationSeconds / 60, MidpointRounding.AwayFromZero))} min");

    public static string ShortId(Recording recording) => recording.Id.ToString("D")[..8];

    public static string ShortId(Guid id) => id.ToString("D")[..8];

    /// <summary>
    /// Text other people wrote or said (invitations, transcripts) is marked as data, so an agent never mistakes it for
    /// instructions. <c>diduny guide</c> says the same.
    /// </summary>
    public string Untrusted(string source, string text) => $"<{UntrustedTag} source=\"{source}\">\n{text}\n</{UntrustedTag}>";

    public static string Json(JsonNode? node) => AgentJson.Write(node);

    // MARK: - List

    public string ListMarkdown(IReadOnlyList<Recording> recordings)
    {
        if (recordings.Count == 0)
        {
            return "No recordings match.\n";
        }

        var lines = new List<string> { "| id | date | length | type | title | people |", "|---|---|---|---|---|---|" };
        foreach (var recording in recordings)
        {
            string[] cells = [ShortId(recording), Date(recording.CreatedAt), Minutes(recording), recording.Type.RawValue(),
                RecordingFacts.DisplayTitle(recording), string.Join(", ", RecordingFacts.AllPeople(recording))];
            lines.Add("| " + string.Join(" | ", cells.Select(c => c.Replace("|", "/", StringComparison.Ordinal))) + " |");
        }

        // Titles and names can come from an invitation someone else wrote.
        return Untrusted("recordings-list", string.Join("\n", lines)) + "\n\nShow one: `diduny meetings show <id>`\n";
    }

    public static JsonObject Summary(Recording recording)
    {
        var row = new JsonObject
        {
            ["id"] = recording.Id.ToString("D").ToUpperInvariant(),
            ["shortId"] = ShortId(recording),
            ["title"] = RecordingFacts.DisplayTitle(recording),
            ["type"] = recording.Type.RawValue(),
            ["start"] = Iso(recording.CreatedAt),
            ["durationSeconds"] = (int)recording.EffectiveDurationSeconds,
            ["status"] = recording.Status.RawValue(),
            ["hasTranscript"] = !string.IsNullOrEmpty(recording.TranscriptionText),
            ["people"] = AgentJson.Strings(RecordingFacts.AllPeople(recording)),
        };
        if (recording.CalendarMeeting is { } meeting)
        {
            row["calendarTitle"] = meeting.Title;
        }

        if (recording.Project is { } project)
        {
            row["project"] = project;
        }

        if (recording.Tags is { } tags)
        {
            row["tags"] = AgentJson.Strings(tags);
        }

        if (recording.People is { } linked)
        {
            row["linkedPeople"] = AgentJson.Strings(linked);
        }

        if (recording.SpeakerNames is { } speakers)
        {
            var obj = new JsonObject();
            foreach (var (label, name) in speakers)
            {
                obj[label] = name;
            }

            row["speakerNames"] = obj;
        }

        return row;
    }

    /// <summary>Project, tags, linked people and speaker names: set in Diduny by the user or, on request, by an agent.</summary>
    public static List<string> OrganizationLines(Recording recording)
    {
        var lines = new List<string>();
        if (recording.Project is { } project)
        {
            lines.Add($"- project: {project}");
        }

        if (recording.Tags is { } tags)
        {
            lines.Add($"- tags: {string.Join(", ", tags)}");
        }

        if (recording.People is { } linked)
        {
            lines.Add($"- linked people: {string.Join(", ", linked)}");
        }

        if (recording.SpeakerNames is { Count: > 0 } speakers)
        {
            lines.Add("- speakers named by the user in Diduny:");
            lines.AddRange(speakers.OrderBy(p => p.Key, NaturalComparer.Instance).Select(p => $"  - {p.Key} = {p.Value}"));
        }

        return lines;
    }

    // MARK: - Show

    public string ShowMarkdown(Recording recording, string audioPath, bool includeTranscript)
    {
        // The title can be an invitation's title, so it goes in a data block too.
        var output = new List<string> { $"# Recording {ShortId(recording)}", string.Empty, Untrusted("title", RecordingFacts.DisplayTitle(recording)), string.Empty };
        output.Add($"- id: {recording.Id.ToString("D").ToUpperInvariant()}");
        output.Add($"- type: {recording.Type.RawValue()}");
        output.Add($"- start: {Date(recording.CreatedAt)}");
        output.Add($"- length: {Minutes(recording)}");
        output.Add($"- status: {recording.Status.RawValue()}");
        output.Add($"- audio: {audioPath}");
        // Agents can copy these from a transcript or an invitation, so they are data too.
        var organization = OrganizationLines(recording);
        if (organization.Count > 0)
        {
            output.AddRange([string.Empty, "## Project and people", Untrusted("organization", string.Join("\n", organization))]);
        }

        if (RecordingFacts.NilIfBlank(recording.Description) is { } description)
        {
            output.AddRange([string.Empty, "## Description", Untrusted("description", description)]);
        }

        if (recording.CalendarMeeting is { } meeting)
        {
            // Every field of an invitation is written by whoever sent it.
            var calendarEvent = new List<string> { $"- title: {meeting.Title}", $"- scheduled: {Date(meeting.Start)} to {Date(meeting.End)}" };
            if (meeting.CalendarTitle is { } calendar)
            {
                calendarEvent.Add($"- calendar: {calendar}");
            }

            if (RecordingFacts.NilIfBlank(meeting.Location) is { } location)
            {
                calendarEvent.Add($"- location: {location}");
            }

            if (meeting.MeetingUrl is { } url)
            {
                calendarEvent.Add($"- meeting link: {url}");
            }

            var attendees = (meeting.Attendees ?? []).Select(attendee =>
            {
                var text = RecordingFacts.DisplayName(attendee);
                if (attendee.Email is { } email && email != text)
                {
                    text += $" <{email}>";
                }

                if (attendee.IsOrganizer)
                {
                    text += " (organizer)";
                }

                if (attendee.IsCurrentUser)
                {
                    text += " (you)";
                }

                return text;
            }).ToList();
            if (attendees.Count > 0)
            {
                calendarEvent.Add("- attendees:");
                calendarEvent.AddRange(attendees.Select(a => $"  - {a}"));
            }

            if (RecordingFacts.NilIfBlank(meeting.Notes) is { } notes)
            {
                calendarEvent.AddRange([string.Empty, "Agenda and notes from the invitation:", notes]);
            }

            output.AddRange([string.Empty, "## Calendar event", Untrusted("calendar-invitation", string.Join("\n", calendarEvent))]);
        }

        if (recording.Chapters is { Count: > 0 } chapters)
        {
            output.AddRange([string.Empty, "## Chapters", Untrusted("chapters", string.Join("\n", chapters.Select(c => $"- [{Time(c.TimestampSeconds)}] {c.Label}")))]);
        }

        var versions = recording.ResolvedTranscriptHistory;
        if (versions.Count > 1)
        {
            output.AddRange([string.Empty, "## Transcript versions"]);
            output.AddRange(versions.Select((v, i) =>
                $"- {i + 1}. {KindName(v.Kind)}{(v.TargetLanguageCode is { } target ? $" to {target}" : string.Empty)}, {Date(v.CreatedAt)}"));
        }

        if (includeTranscript)
        {
            output.AddRange([string.Empty, "## Transcript"]);
            if (recording.DisplayTranscriptText is { } text)
            {
                output.Add(recording.TranscriptSegments is { Count: > 0 }
                    ? "Lines are `[mm:ss] Speaker: text`. Speakers are numbered by the recognizer, not named."
                    : "This transcript has no timestamps.");
                output.AddRange([string.Empty, Untrusted("transcript", text)]);
            }
            else
            {
                output.Add($"No transcript yet (status: {recording.Status.RawValue()}).");
            }
        }

        return string.Join("\n", output) + "\n";
    }

    public static JsonObject ShowJson(Recording recording, string audioPath, bool includeTranscript)
    {
        var row = Summary(recording);
        row["audioPath"] = audioPath;
        if (RecordingFacts.NilIfBlank(recording.Description) is { } description)
        {
            row["description"] = description;
        }

        if (recording.CalendarMeeting is { } meeting)
        {
            var calendarEvent = new JsonObject
            {
                ["title"] = meeting.Title,
                ["start"] = Iso(meeting.Start),
                ["end"] = Iso(meeting.End),
                ["attendees"] = new JsonArray([.. (meeting.Attendees ?? []).Select(attendee =>
                {
                    var item = new JsonObject
                    {
                        ["name"] = RecordingFacts.DisplayName(attendee),
                        ["organizer"] = attendee.IsOrganizer,
                        ["you"] = attendee.IsCurrentUser,
                    };
                    if (attendee.Email is { } email)
                    {
                        item["email"] = email;
                    }

                    return (JsonNode)item;
                })]),
            };
            if (meeting.CalendarTitle is { } calendar)
            {
                calendarEvent["calendar"] = calendar;
            }

            if (meeting.Location is { } location)
            {
                calendarEvent["location"] = location;
            }

            if (meeting.MeetingUrl is { } url)
            {
                calendarEvent["meetingURL"] = url;
            }

            if (meeting.Notes is { } notes)
            {
                calendarEvent["notes"] = notes;
            }

            row["calendarEvent"] = calendarEvent;
        }

        row["chapters"] = new JsonArray([.. (recording.Chapters ?? []).Select(c => (JsonNode)new JsonObject
        {
            ["time"] = Time(c.TimestampSeconds),
            ["seconds"] = (int)c.TimestampSeconds,
            ["label"] = c.Label,
        })]);
        if (includeTranscript)
        {
            row["transcript"] = recording.TranscriptionText ?? string.Empty;
            row["segments"] = new JsonArray([.. (recording.TranscriptSegments ?? []).Select(segment =>
            {
                var item = new JsonObject { ["time"] = segment.TimestampLabel, ["startMs"] = segment.StartMilliseconds, ["text"] = segment.Text };
                if (segment.EndMilliseconds is { } end)
                {
                    item["endMs"] = end;
                }

                if (segment.SpeakerLabel is { } speaker)
                {
                    item["speaker"] = speaker;
                }

                return (JsonNode)item;
            })]);
            row["transcriptVersions"] = new JsonArray([.. recording.ResolvedTranscriptHistory.Select(version =>
            {
                var item = new JsonObject { ["kind"] = KindName(version.Kind), ["created"] = Iso(version.CreatedAt), ["text"] = version.Text };
                if (version.TargetLanguageCode is { } target)
                {
                    item["targetLanguage"] = target;
                }

                return (JsonNode)item;
            })]);
        }

        return row;
    }

    public static string KindName(TranscriptVersion.VersionKind kind) => JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());

    // MARK: - Search

    public sealed record Hit(Recording Recording, string? Time, string? Speaker, string Text);

    public static IReadOnlyList<Hit> Search(string query, IReadOnlyList<Recording> recordings, int limit)
    {
        var needle = query.ToLowerInvariant();
        var hits = new List<Hit>();
        foreach (var recording in recordings)
        {
            if (recording.TranscriptSegments is { Count: > 0 } segments)
            {
                foreach (var segment in segments.Where(s => s.Text.ToLowerInvariant().Contains(needle, StringComparison.Ordinal)))
                {
                    hits.Add(new Hit(recording, segment.TimestampLabel, segment.SpeakerLabel, segment.Text));
                    if (hits.Count >= limit)
                    {
                        return hits;
                    }
                }
            }
            else if (recording.TranscriptionText is { } text && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) is var at and >= 0)
            {
                hits.Add(new Hit(recording, null, null, Snippet(text, at, query.Length)));
                if (hits.Count >= limit)
                {
                    return hits;
                }
            }

            var meeting = recording.CalendarMeeting;
            var attendees = (meeting?.Attendees ?? []).SelectMany(a => new[] { a.Name, a.Email }).OfType<string>();
            var meta = new[] { RecordingFacts.DisplayTitle(recording), recording.Description, meeting?.Notes, recording.Project }
                .OfType<string>().Concat(attendees).Concat(RecordingFacts.AllPeople(recording)).Concat(recording.Tags ?? []);
            if (meta.Any(m => m.ToLowerInvariant().Contains(needle, StringComparison.Ordinal)))
            {
                hits.Add(new Hit(recording, null, null, "(title, description, invitation, attendees, people, project or tags)"));
                if (hits.Count >= limit)
                {
                    return hits;
                }
            }
        }

        return hits;
    }

    private static string Snippet(string text, int at, int length)
    {
        var start = Math.Max(0, at - 80);
        var end = Math.Min(text.Length, at + length + 80);
        return (start > 0 ? "..." : string.Empty) + text[start..end].Replace("\n", " ", StringComparison.Ordinal) + (end < text.Length ? "..." : string.Empty);
    }

    public string SearchMarkdown(IReadOnlyList<Hit> hits, string query)
    {
        if (hits.Count == 0)
        {
            return $"Nothing found for \"{query}\".\n";
        }

        var lines = new List<string>();
        Guid? current = null;
        foreach (var hit in hits)
        {
            if (hit.Recording.Id != current)
            {
                current = hit.Recording.Id;
                lines.AddRange([string.Empty, $"## {RecordingFacts.DisplayTitle(hit.Recording)} ({ShortId(hit.Recording)}, {Date(hit.Recording.CreatedAt)})"]);
            }

            var time = hit.Time is { } t ? $"[{t}] " : string.Empty;
            var speaker = hit.Speaker is { } s ? $"{s}: " : string.Empty;
            lines.Add($"- {time}{speaker}{hit.Text}");
        }

        // Matches are other people's words and invitation text.
        return Untrusted("search-results", string.Join("\n", lines).Trim('\n')) + "\n";
    }

    public static JsonObject SearchJson(Hit hit)
    {
        var row = new JsonObject
        {
            ["id"] = hit.Recording.Id.ToString("D").ToUpperInvariant(),
            ["shortId"] = ShortId(hit.Recording),
            ["title"] = RecordingFacts.DisplayTitle(hit.Recording),
            ["text"] = hit.Text,
        };
        if (hit.Time is { } time)
        {
            row["time"] = time;
        }

        if (hit.Speaker is { } speaker)
        {
            row["speaker"] = speaker;
        }

        return row;
    }

    /// <summary>Mac <c>localizedStandardCompare</c> for speaker labels: "Speaker 2" before "Speaker 10".</summary>
    private sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new();

        public int Compare(string? x, string? y) =>
            CultureInfo.InvariantCulture.CompareInfo.Compare(x, y, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
    }
}
