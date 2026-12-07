using System.Text.Json.Nodes;
using Diduny.Win.Core.Agents;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Cli;

/// <summary>One run: the arguments, the library, the environment and the renderer.</summary>
public sealed class CliContext(CliArguments arguments, CliLibrary library, CliEnvironment environment)
{
    public CliArguments Arguments { get; } = arguments;

    public CliLibrary Library { get; } = library;

    public CliEnvironment Environment { get; } = environment;

    public Render Render { get; } = new(environment.Zone);

    public string CommandName => Environment.CommandName;

    // Port of: filtered (DidunyCLI/main.swift)
    public IReadOnlyList<Recording> Filtered(IReadOnlyList<Recording> recordings)
    {
        var rawType = Arguments.Option("--type") ?? "meetings";
        if (TypeFilters.Parse(rawType) is not { } type)
        {
            throw new CliException($"--type takes {string.Join(", ", TypeFilters.Names)}.");
        }

        DateTimeOffset? since = Arguments.Option("--since") is { } text ? TypeFilters.ParseSince(text, Environment.Now(), Environment.Zone) : null;
        var person = Arguments.Option("--person");
        var project = Arguments.Option("--project")?.ToLowerInvariant();
        var tag = Arguments.Option("--tag")?.ToLowerInvariant();
        return [.. recordings.Where(r =>
            type.Includes(r.Type) && (since is null || r.CreatedAt >= since)
            && (person is null || RecordingFacts.Involves(r, person))
            && (project is null || string.Equals(r.Project?.ToLowerInvariant(), project, StringComparison.Ordinal))
            && (tag is null || (r.Tags ?? []).Any(t => string.Equals(t.ToLowerInvariant(), tag, StringComparison.Ordinal))))];
    }
}

// Port of: main.swift (DidunyCLI/main.swift)
/// <summary>
/// <c>diduny</c>: Diduny meetings for local agents. Reads the library directly; changes (notes, tags, people,
/// transcribing again, settings) go through the app. Markdown by default, JSON with <c>--json</c> (spec 15).
/// Prints only to <paramref name="stdout"/> and <paramref name="stderr"/>; writes no log.
/// </summary>
public static class CliApp
{
    public static string Usage(string command) => $$"""
        Usage: {{command}} <command>

        Agents: run `{{command}} guide` once and follow what it prints.

          meetings list [--since 7d] [--type meetings|voice|translations|files|all] [--limit N] [--json]
                       [--person <name>] [--project <name>] [--tag <tag>]
          meetings show <id|latest> [--no-transcript] [--json]
          search "<text>" [--since 7d] [--type ...] [--person ...] [--project ...] [--limit N] [--json]
          audio <id|latest>
          typing list [--since 30d] [--kind hints|replacements|undos|kept] [--limit N] [--json]
          typing summary [--since 30d] [--json]     The same mistype, counted
          typing review [--since 30d] [--json]      Pairs plus vocabulary, rules and project names
          notes show <id|latest> [--json]
          status [--json]               What Diduny is transcribing and writing notes for now

        Changes (only when the user asked for them in the conversation; Diduny applies them):
          notes add <id> "<text>"       Adds a block marked "Added by Claude"; nothing else changes
          notes write <id>              Writes notes with the writer chosen in Diduny
          tag <id> <tag>...             untag <id> <tag>...
          project <id> "<name>"         project <id> --clear
          people <id> add|remove "<name>"...
          retranscribe <id> [--model <whisper model>]   Transcribes again with Whisper on this PC
          vocabulary accept word "<word>"           Adds a word; Diduny writes it
          vocabulary accept rule "<from>" "<to>"    Adds a replacement; Diduny writes it
          guide                         Full instructions for agents. Run this first
          help                          This list
          settings list [--json]        Settings agents may change, with current values
          settings get <key>
          settings set <key> <value>
          version

        Options: --library <folder> reads another Diduny library folder.
        """.Replace("\r\n", "\n", StringComparison.Ordinal);

    public static int Run(IReadOnlyList<string> args, CliEnvironment environment, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        try
        {
            stdout.Write(Execute(args, environment));
            return 0;
        }
        catch (CliException ex)
        {
            stderr.Write($"{environment.CommandName}: {ex.Message}\n");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The message names a path in the user's own folder; it goes only to this terminal.
            stderr.Write($"{environment.CommandName}: {ex.Message}\n");
            return 1;
        }
    }

    public static string Execute(IReadOnlyList<string> raw, CliEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var args = new CliArguments(raw);
        var commandName = environment.CommandName;
        if (args.Positional.Count == 0 || args.Positional[0] == "help" || args.Flags.Contains("--help") || args.Flags.Contains("-h"))
        {
            if (args.Flags.Contains("--version") && args.Positional.Count == 0)
            {
                return Version(CliLibrary.Locate(args.Option("--library"), environment), environment);
            }

            return Usage(commandName) + "\n";
        }

        var command = args.Positional[0];
        var library = CliLibrary.Locate(args.Option("--library"), environment);
        var context = new CliContext(args, library, environment);
        var rest = args.Positional.Skip(1).ToList();

        switch (command)
        {
            case "guide":
                return Guide.Text(commandName);
            case "version":
                return Version(library, environment);
            case "meetings":
            case "recordings":
                {
                    var sub = rest.Count > 0 ? rest[0] : "list";
                    var all = library.Load();
                    var recordings = context.Filtered(all);
                    switch (sub)
                    {
                        case "list":
                            var rows = recordings.Take(Math.Max(0, args.Limit(50))).ToList();
                            return args.Json ? Render.Json(new JsonArray([.. rows.Select(r => (JsonNode)Render.Summary(r))])) : context.Render.ListMarkdown(rows);
                        case "show":
                            if (rest.Count < 2)
                            {
                                throw new CliException($"Usage: {commandName} meetings show <id|latest>");
                            }

                            // An id is looked up across every type, so ids printed by `--type all` work too.
                            var recording = CliLibrary.Find(rest[1], rest[1] == "latest" ? recordings : all);
                            var path = library.AudioPath(recording);
                            var full = !args.Flags.Contains("--no-transcript");
                            return args.Json ? Render.Json(Render.ShowJson(recording, path, full)) : context.Render.ShowMarkdown(recording, path, full);
                        default:
                            throw new CliException($"Unknown: meetings {sub}. Use list or show.");
                    }
                }

            case "search":
                {
                    if (rest.Count == 0 || rest[0].Length == 0)
                    {
                        throw new CliException($"Usage: {commandName} search \"<text>\"");
                    }

                    var hits = Render.Search(rest[0], context.Filtered(library.Load()), args.Limit(100));
                    return args.Json ? Render.Json(new JsonArray([.. hits.Select(h => (JsonNode)Render.SearchJson(h))])) : context.Render.SearchMarkdown(hits, rest[0]);
                }

            case "audio":
                {
                    if (rest.Count == 0)
                    {
                        throw new CliException($"Usage: {commandName} audio <id|latest>");
                    }

                    var all = library.Load();
                    var recording = CliLibrary.Find(rest[0], rest[0] == "latest" ? context.Filtered(all) : all);
                    var path = library.AudioPath(recording);
                    // Prints the path only; the tool never opens or plays the file.
                    return File.Exists(path) && recording.HasAttachedAudio
                        ? path + "\n"
                        : throw new CliException($"The audio file of this recording is not on this PC ({path}).");
                }

            case "typing":
                return TypingCommand.Run(rest, context);
            case "vocabulary":
                return VocabularyCommand.Run(rest, context);
            case "settings":
                return SettingsCommand.Run(rest, context);
            case "notes":
                return NotesCommand.Run(rest, context);
            case "status":
                return AppCommands.Status(library, environment, context.Render, args.Json);
            case "tag":
            case "untag":
            case "project":
            case "people":
            case "retranscribe":
                return Change(command, rest, context);
            default:
                throw new CliException($"Unknown command {command}.\n\n{Usage(commandName)}");
        }
    }

    private static string Version(CliLibrary library, CliEnvironment environment) =>
        $"{environment.CommandName} {environment.Version}, library {library.Directory}\n";

    private static string Change(string command, List<string> rest, CliContext context)
    {
        var commandName = context.CommandName;
        if (rest.Count == 0)
        {
            throw new CliException($"Usage: {commandName} {command} <id> ...");
        }

        var all = context.Library.Load();
        var recording = CliLibrary.Find(rest[0], rest[0] == "latest" ? context.Filtered(all) : all);
        var values = rest.Skip(1).ToList();
        AgentAction action;
        switch (command)
        {
            case "tag":
                action = AgentAction.AddTags;
                break;
            case "untag":
                action = AgentAction.RemoveTags;
                break;
            case "project":
                action = AgentAction.SetProject;
                if (context.Arguments.Flags.Contains("--clear"))
                {
                    values = [];
                }
                else if (values.Count == 0)
                {
                    throw new CliException($"Usage: {commandName} project <id> \"<name>\" or --clear");
                }

                values = values.Count == 0 ? [] : [string.Join(" ", values)];
                break;
            case "people":
                if (values.Count < 2 || values[0] is not ("add" or "remove"))
                {
                    throw new CliException($"Usage: {commandName} people <id> add|remove \"<name>\"...");
                }

                action = values[0] == "add" ? AgentAction.AddPeople : AgentAction.RemovePeople;
                values.RemoveAt(0);
                break;
            default:
                action = AgentAction.Retranscribe;
                break;
        }

        if (action is AgentAction.AddTags or AgentAction.RemoveTags && values.Count == 0)
        {
            throw new CliException("Give at least one tag.");
        }

        return AppCommands.Send(
            new AgentCommand { Action = action, RecordingId = recording.Id, Values = values, Model = context.Arguments.Option("--model") },
            context.Library,
            context.Environment);
    }
}
