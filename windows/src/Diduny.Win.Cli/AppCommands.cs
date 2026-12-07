using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Agents;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Vocabulary;

namespace Diduny.Win.Cli;

// Port of: AppCommands (DidunyCLI/AppCommands.swift)
/// <summary>
/// Changes go through the app: the tool drops a command file, Diduny applies it and answers (spec 15 section 4).
/// The tool never writes the library or the notes itself.
/// </summary>
public static class AppCommands
{
    public static string Send(AgentCommand command, CliLibrary library, CliEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!library.IsAppLibrary)
        {
            throw new CliException("Changes work only in the library of the Diduny app this tool ships with. A --library or DIDUNY_LIBRARY folder can be read, not changed.");
        }

        var inbox = Path.Combine(library.Directory, AgentCommandProtocol.InboxFolder);
        var results = Path.Combine(library.Directory, AgentCommandProtocol.ResultsFolder);
        var name = command.Id.ToString("D").ToUpperInvariant() + ".json";
        Directory.CreateDirectory(inbox);
        // Written under another name, then renamed: Diduny only reads finished `.json` files.
        var partial = Path.Combine(inbox, name + ".tmp");
        File.WriteAllBytes(partial, AgentCommandProtocol.Encode(command));
        File.Move(partial, Path.Combine(inbox, name));

        if (!environment.IsAppRunning())
        {
            return "Diduny is not running. It applies this when it starts.\n";
        }

        var resultPath = Path.Combine(results, name);
        var deadline = DateTime.UtcNow + environment.SendTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (TryRead(resultPath) is { } data && AgentCommandProtocol.Decode<AgentResult>(data) is { } result)
            {
                try
                {
                    File.Delete(resultPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Diduny tidies the folder; a leftover answer does no harm.
                }

                return result.Ok ? result.Message + "\n" : throw new CliException(result.Message);
            }

            Thread.Sleep(environment.PollInterval);
        }

        return $"Sent. Diduny did not answer within {(int)environment.SendTimeout.TotalSeconds} s; it applies the change when it can.\n";
    }

    public static string Status(CliLibrary library, CliEnvironment environment, Render render, bool json)
    {
        var running = environment.IsAppRunning();
        var status = TryRead(Path.Combine(library.Directory, AgentCommandProtocol.StatusFile)) is { } data
            ? AgentCommandProtocol.Decode<AgentStatus>(data)
            : null;
        if (json)
        {
            var row = new JsonObject { ["appRunning"] = running };
            if (running && status is not null)
            {
                row["queuedRecordings"] = status.QueuedRecordings;
                row["queuedNotes"] = status.QueuedNotes;
                row["working"] = new JsonArray([.. status.Working.Select(item =>
                {
                    var entry = new JsonObject
                    {
                        ["id"] = item.RecordingId.ToString("D").ToUpperInvariant(),
                        ["title"] = item.Title,
                        ["kind"] = item.Kind,
                        ["lane"] = item.Lane,
                    };
                    if (item.Stage is { } stage)
                    {
                        entry["stage"] = stage;
                    }

                    if (item.Percent is { } percent)
                    {
                        entry["percent"] = percent;
                    }

                    return (JsonNode)entry;
                })]);
            }

            return Render.Json(row);
        }

        if (!running)
        {
            return "Diduny is not running, so nothing is being processed.\n";
        }

        if (status is null || (status.Working.Count == 0 && status.QueuedRecordings == 0 && status.QueuedNotes == 0))
        {
            return "Diduny is idle.\n";
        }

        var lines = status.Working.Select(item =>
        {
            var what = item.Kind switch
            {
                "notes" => "Writing notes",
                "translation" => "Translating",
                _ => "Transcribing",
            };
            var where = item.Lane switch
            {
                "cloud" => " in the cloud",
                "onThisPC" or "onThisMac" => " on this PC",
                _ => string.Empty,
            };
            var detail = string.Join(", ", new[] { item.Stage, item.Percent is { } p ? string.Create(CultureInfo.InvariantCulture, $"{p}%") : null }.OfType<string>());
            return $"- {what}{where}: {item.Title} ({Render.ShortId(item.RecordingId)})" + (detail.Length == 0 ? string.Empty : ", " + detail);
        }).ToList();
        if (status.QueuedRecordings > 0)
        {
            lines.Add($"- {status.QueuedRecordings} recording(s) waiting to be transcribed");
        }

        if (status.QueuedNotes > 0)
        {
            lines.Add($"- {status.QueuedNotes} recording(s) waiting for notes");
        }

        return render.Untrusted("status", string.Join("\n", lines)) + "\n";
    }

    internal static byte[]? TryRead(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

// Port of: NotesCommand (DidunyCLI/AppCommands.swift)
/// <summary><c>diduny notes show|add|write</c>. Reads <c>notes.json</c>; changes go through the app.</summary>
public static class NotesCommand
{
    public static string Run(IReadOnlyList<string> rest, CliContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (rest.Count < 2)
        {
            throw new CliException($"Usage: {context.CommandName} notes show|add|write <id> ...");
        }

        var all = context.Library.Load();
        var recording = CliLibrary.Find(rest[1], rest[1] == "latest" ? context.Filtered(all) : all);
        switch (rest[0])
        {
            case "show":
                if (Note(recording.Id, context.Library) is not { } note)
                {
                    return $"No notes for this recording yet. `{context.CommandName} notes write {Render.ShortId(recording)}` writes them.\n";
                }

                return context.Arguments.Json ? Render.Json(note) : Markdown(note, recording, context.Render);
            case "add":
                var text = string.Join(" ", rest.Skip(2)).Trim();
                if (text.Length == 0)
                {
                    throw new CliException($"Usage: {context.CommandName} notes add <id> \"<text>\"");
                }

                return AppCommands.Send(new AgentCommand { Action = AgentAction.AddToNotes, RecordingId = recording.Id, Values = [text] }, context.Library, context.Environment);
            case "write":
                return AppCommands.Send(new AgentCommand { Action = AgentAction.WriteNotes, RecordingId = recording.Id }, context.Library, context.Environment);
            default:
                throw new CliException($"Unknown: notes {rest[0]}. Use show, add or write.");
        }
    }

    public static JsonObject? Note(Guid id, CliLibrary library)
    {
        var path = Path.Combine(library.Directory, "notes.json");
        if (AppCommands.TryRead(path) is not { } data)
        {
            return null;
        }

        JsonArray? notes;
        try
        {
            notes = JsonNode.Parse(data) as JsonArray;
        }
        catch (JsonException)
        {
            notes = null;
        }

        if (notes is null)
        {
            throw new CliException($"Could not read {path}.");
        }

        var key = id.ToString("D");
        return notes.OfType<JsonObject>().FirstOrDefault(n => string.Equals(AgentJson.Text(n["recordingID"]), key, StringComparison.OrdinalIgnoreCase));
    }

    public static string Markdown(JsonObject note, Recording recording, Render render)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(render);
        List<string> Strings(string key) => note[key] is JsonArray a ? [.. a.Select(AgentJson.Text).OfType<string>()] : [];
        List<JsonObject> Items(string key) => note[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];
        static string Str(JsonObject item, string key) => AgentJson.Text(item[key]) ?? string.Empty;

        var output = new List<string> { "## Summary", AgentJson.Text(note["summary"]) ?? string.Empty };
        void Section(string title, IEnumerable<string> rows)
        {
            var list = rows.ToList();
            if (list.Count == 0)
            {
                return;
            }

            output.AddRange([string.Empty, $"## {title}"]);
            output.AddRange(list.Select(r => $"- {r}"));
        }

        Section("Topics", Strings("topics"));
        Section("Points", Strings("points"));
        Section("Decisions", Items("decisions").Select(item =>
        {
            var time = Str(item, "time");
            return Str(item, "text") + (time.Length == 0 ? string.Empty : $" [{time}]");
        }));
        Section("Action items", Items("actionItems").Select(item =>
        {
            var owner = Str(item, "owner") is { Length: > 0 } o ? o : "No owner";
            var deadline = Str(item, "deadline");
            var time = Str(item, "time");
            return $"[{(AgentJson.Bool(item["done"]) == true ? "x" : " ")}] {owner}: {Str(item, "task")}"
                + (deadline.Length == 0 ? string.Empty : $", {deadline}") + (time.Length == 0 ? string.Empty : $" [{time}]");
        }));
        Section("Open questions", Strings("openQuestions"));
        foreach (var addition in Items("additions"))
        {
            output.AddRange([string.Empty, $"## Added by {AgentJson.Text(addition["author"]) ?? "an agent"}, {Str(addition, "addedAt")}", Str(addition, "text")]);
        }

        var header = $"# Notes for {Render.ShortId(recording)}, written by {AgentJson.Text(note["writer"]) ?? "a model"}\n\n";
        // Notes are a model's summary of what other people said.
        return header + render.Untrusted("notes", string.Join("\n", output)) + "\n";
    }
}

// Port of: VocabularyCommand (DidunyCLI/AppCommands.swift)
/// <summary>Words and replacements the running Diduny app keeps. The tool only asks; the app writes them.</summary>
public static class VocabularyCommand
{
    public static string Run(IReadOnlyList<string> args, CliContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var usage = $"Usage: {context.CommandName} vocabulary accept word \"<word>\" | rule \"<from>\" \"<to>\"";
        if (args.Count < 3 || args[0] != "accept")
        {
            throw new CliException(usage);
        }

        switch (args[1])
        {
            case "word":
                return AppCommands.Send(new AgentCommand { Action = AgentAction.AddVocabularyWord, Values = [string.Join(" ", args.Skip(2))] }, context.Library, context.Environment);
            case "rule":
                if (args.Count < 4)
                {
                    throw new CliException($"Usage: {context.CommandName} vocabulary accept rule \"<from>\" \"<to>\"");
                }

                return AppCommands.Send(new AgentCommand { Action = AgentAction.AddReplacement, Values = [args[2], args[3]] }, context.Library, context.Environment);
            default:
                throw new CliException(usage);
        }
    }
}

// Port of: TypingCommand (DidunyCLI/AppCommands.swift)
/// <summary>The typing log on this PC: what was typed, what it became, and how often.</summary>
public static class TypingCommand
{
    public static string Run(IReadOnlyList<string> args, CliContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Arguments;
        var sub = args.Count > 0 ? args[0] : "summary";
        DateTimeOffset? since = options.Option("--since") is { } text ? TypeFilters.ParseSince(text, context.Environment.Now(), context.Environment.Zone) : null;
        var events = TypingLog.Events(context.Library.Directory, since);
        var render = context.Render;
        switch (sub)
        {
            case "list":
                {
                    var kind = options.Option("--kind");
                    var allowed = kind switch
                    {
                        null => null,
                        "undos" => "undone",
                        "replacements" => "replaced",
                        "hints" => "hint",
                        _ => kind,
                    };
                    if (allowed is not null && allowed is not ("hint" or "replaced" or "kept" or "undone"))
                    {
                        throw new CliException("--kind takes hints, replacements, undos or kept.");
                    }

                    var rows = events.Where(e => allowed is null || e.Kind == allowed).OrderByDescending(e => e.At).Take(Math.Max(0, options.Limit(200))).ToList();
                    if (options.Json)
                    {
                        return Render.Json(new JsonArray([.. rows.Select(e => (JsonNode)EventJson(e, render))]));
                    }

                    var lines = rows.Select(e => $"{render.Date(e.At)}  {e.Kind}  {e.From} → {e.To}  {e.Origin}" + (e.App is { } app ? $"  {app}" : string.Empty)).ToList();
                    return render.Untrusted("typing", lines.Count == 0 ? "No typing rows in this range." : string.Join("\n", lines)) + "\n";
                }

            case "summary":
            case "review":
                {
                    var saved = AgentReadOnlyFiles.Vocabulary(context.Library.SettingsPath);
                    var extras = AgentReadOnlyFiles.Extras(context.Library.Directory);
                    var library = RecordingsContext(context.Library);
                    var blobs = library.Blobs.Concat(saved.Terms).ToList();
                    var pairs = TypingReview.Pairs(events, blobs, saved.Terms, [.. saved.Rules.Select(r => r.From)], context.Environment.Zone);
                    var shown = sub == "review" ? pairs.Where(p => p.Suggestion is "rule" or "vocabulary").ToList() : [.. pairs];
                    if (options.Json)
                    {
                        var packet = new JsonObject { ["pairs"] = new JsonArray([.. shown.Select(p => (JsonNode)PairJson(p, render))]) };
                        if (sub == "review")
                        {
                            packet["vocabulary"] = AgentJson.Strings(saved.Terms);
                            packet["rules"] = new JsonArray([.. saved.Rules.Select(r => (JsonNode)new JsonObject { ["from"] = r.From, ["to"] = r.To })]);
                            packet["projects"] = AgentJson.Strings(library.Projects);
                            packet["people"] = AgentJson.Strings(library.People);
                            packet["tags"] = AgentJson.Strings(library.Tags);
                            packet["pending"] = new JsonArray([.. extras.Pending.Select(p => (JsonNode)PendingJson(p))]);
                            packet["ignored"] = AgentJson.Strings(extras.Ignored);
                            packet["removedAuto"] = AgentJson.Strings(extras.RemovedAuto);
                            packet["omitted"] = pairs.Count - shown.Count;
                        }

                        return Render.Json(packet);
                    }

                    var lines = shown.Select(pair =>
                    {
                        var line = $"{pair.From} → {pair.To}  {pair.Origin}  {pair.Replacements} replacements, {pair.Hints} hints, {pair.Kept} kept, {pair.Undos} undos, {pair.Days} days, last {render.Date(pair.Last)}";
                        if (pair.Apps.Count > 0)
                        {
                            line += "  " + string.Join(", ", pair.Apps);
                        }

                        line += $"  {pair.Suggestion}";
                        if (pair.Term.Length > 0)
                        {
                            line += $" \"{pair.Term}\"";
                        }

                        return line;
                    }).ToList();
                    if (sub == "review")
                    {
                        static string List(IEnumerable<string> items)
                        {
                            var joined = string.Join(", ", items);
                            return joined.Length == 0 ? "(none)" : joined;
                        }

                        lines.Add(string.Empty);
                        lines.Add("Vocabulary: " + List(saved.Terms));
                        lines.Add("Rules: " + List(saved.Rules.Select(r => $"{r.From} → {r.To}")));
                        lines.Add("Projects: " + List(library.Projects));
                        lines.Add("People: " + List(library.People));
                        lines.Add("Tags: " + List(library.Tags));
                        var pending = string.Join("; ", extras.Pending.Select(PendingText));
                        lines.Add("Pending: " + (pending.Length == 0 ? "(none)" : pending));
                        lines.Add($"{pairs.Count - shown.Count} other pairs are one-offs, often undone, cut off, or already saved.");
                    }

                    var body = lines.Count == 0 ? "No typing rows in this range." : string.Join("\n", lines);
                    return render.Untrusted("typing", body) + "\n";
                }

            default:
                throw new CliException($"Unknown: typing {sub}. Use list, summary or review.");
        }
    }

    private static (List<string> Blobs, List<string> Projects, List<string> People, List<string> Tags) RecordingsContext(CliLibrary library)
    {
        IReadOnlyList<Recording> recordings;
        try
        {
            recordings = library.Load();
        }
        catch (CliException)
        {
            recordings = [];
        }

        var blobs = new List<string>();
        var projects = new HashSet<string>(StringComparer.Ordinal);
        var people = new HashSet<string>(StringComparer.Ordinal);
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var recording in recordings)
        {
            if (recording.Project is { Length: > 0 } project)
            {
                projects.Add(project);
                blobs.Add(project);
            }

            foreach (var tag in (recording.Tags ?? []).Where(t => t.Length > 0))
            {
                tags.Add(tag);
            }

            var all = RecordingFacts.AllPeople(recording);
            foreach (var person in all.Where(p => p.Length > 0))
            {
                people.Add(person);
            }

            blobs.AddRange(recording.Tags ?? []);
            blobs.AddRange(all);
            blobs.Add(RecordingFacts.DisplayTitle(recording));
        }

        static List<string> Sorted(IEnumerable<string> items) => [.. items.Order(StringComparer.CurrentCultureIgnoreCase)];
        return (blobs, Sorted(projects), Sorted(people), Sorted(tags));
    }

    private static JsonObject EventJson(TypingEvent e, Render render)
    {
        var row = new JsonObject { ["at"] = render.Date(e.At), ["kind"] = e.Kind, ["from"] = e.From, ["to"] = e.To, ["origin"] = e.Origin };
        if (e.App is { } app)
        {
            row["app"] = app;
        }

        if (e.Truncated)
        {
            row["truncated"] = true;
        }

        return row;
    }

    private static JsonObject PairJson(TypingPair pair, Render render)
    {
        var row = new JsonObject
        {
            ["from"] = pair.From,
            ["to"] = pair.To,
            ["origin"] = pair.Origin,
            ["replacements"] = pair.Replacements,
            ["hints"] = pair.Hints,
            ["kept"] = pair.Kept,
            ["undos"] = pair.Undos,
            ["days"] = pair.Days,
            ["last"] = render.Date(pair.Last),
            ["apps"] = AgentJson.Strings(pair.Apps),
            ["suggestion"] = pair.Suggestion,
        };
        if (pair.Term.Length > 0)
        {
            row["term"] = pair.Term;
        }

        if (pair.Truncated)
        {
            row["truncated"] = true;
        }

        return row;
    }

    private static JsonObject PendingJson(VocabularyPendingItem item) => item.Kind switch
    {
        VocabularyPendingKind.Word word => new JsonObject { ["kind"] = "word", ["word"] = word.Text, ["count"] = item.Evidence.Count, ["days"] = item.Evidence.Days },
        VocabularyPendingKind.Replacement rule => new JsonObject { ["kind"] = "replacement", ["from"] = rule.From, ["to"] = rule.To, ["count"] = item.Evidence.Count, ["days"] = item.Evidence.Days },
        _ => [],
    };

    private static string PendingText(VocabularyPendingItem item) => item.Kind switch
    {
        VocabularyPendingKind.Word word => $"word {word.Text}",
        VocabularyPendingKind.Replacement rule => $"{rule.From} → {rule.To}",
        _ => string.Empty,
    };
}

// Port of: TypingLog (DidunyCLI/AppCommands.swift)
/// <summary>Reads the typing files the app writes (<c>Typing\</c>). Never writes them.</summary>
public static class TypingLog
{
    public static IReadOnlyList<TypingEvent> Events(string directory, DateTimeOffset? since)
    {
        var folder = Path.Combine(directory, "Typing");
        return [.. Read(Path.Combine(folder, "auto-fix-decisions.jsonl")).Select(r => Decision(r, since)).OfType<TypingEvent>(),
            .. Read(Path.Combine(folder, "replacement-history.jsonl")).Select(r => Undo(r, since)).OfType<TypingEvent>()];
    }

    private static List<JsonObject> Read(string path)
    {
        string text;
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var rows = new List<JsonObject>();
        foreach (var line in text.Split('\n', '\r'))
        {
            if (line.Length == 0)
            {
                continue;
            }

            try
            {
                if (JsonNode.Parse(line) is JsonObject row)
                {
                    rows.Add(row);
                }
            }
            catch (JsonException)
            {
                // Mac `try? JSONSerialization`: a broken line is skipped.
            }
        }

        return rows;
    }

    private static TypingEvent? Decision(JsonObject row, DateTimeOffset? since)
    {
        if (AgentJson.Bool(row["aggregateOnly"]) == true)
        {
            return null;
        }

        if (AgentJson.Text(row["timestamp"]) is not { } stamp || TypingReview.ParseDate(stamp) is not { } at
            || (since is { } s && at < s) || AgentJson.Text(row["source"]) is not { Length: > 0 } from)
        {
            return null;
        }

        var to = AgentJson.Text(row["selectedCandidate"]) ?? string.Empty;
        string kind;
        switch (AgentJson.Text(row["outcome"]))
        {
            case "replaced" or "ruleApplied":
                if (to.Length == 0)
                {
                    return null;
                }

                kind = "replaced";
                break;
            case "proposed":
                if (to.Length == 0)
                {
                    return null;
                }

                kind = "hint";
                break;
            case "skipped" when AgentJson.Text(row["signalKind"]) == "spellingSuggestion":
                kind = "kept";
                break;
            default:
                return null;
        }

        return new TypingEvent(at, kind, from, to, OriginName(AgentJson.Text(row["candidateOrigin"])), AgentJson.Text(row["bundleID"]), Truncated(from) || Truncated(to));
    }

    private static TypingEvent? Undo(JsonObject row, DateTimeOffset? since)
    {
        if (AgentJson.Text(row["kind"]) != "autoFixUndone" || AgentJson.Text(row["timestamp"]) is not { } stamp
            || TypingReview.ParseDate(stamp) is not { } at || (since is { } s && at < s)
            || AgentJson.Text(row["original"]) is not { } from || AgentJson.Text(row["converted"]) is not { } to)
        {
            return null;
        }

        var marked = AgentJson.Bool(row["originalTruncated"]) == true || AgentJson.Bool(row["convertedTruncated"]) == true;
        return new TypingEvent(at, "undone", from, to, "unknown", AgentJson.Text(row["bundleID"]), marked || Truncated(from) || Truncated(to));
    }

    private static string OriginName(string? raw) => raw switch
    {
        "keyboardLayout" => "layout",
        "spelling" => "spelling",
        "customRule" => "rule",
        _ => "unknown",
    };

    private static bool Truncated(string text) =>
        text.Contains('…', StringComparison.Ordinal) || new StringInfo(text).LengthInTextElements >= 80;
}
