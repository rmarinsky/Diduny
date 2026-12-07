using System.Text.Json;
using System.Text.Json.Nodes;

namespace Diduny.Win.Core.Notes;

// Port of: CLIRunner.Result (Diduny/Core/Notes/NotesWriters.swift)
public sealed record CliRunResult(int Status, string Stdout, string Stderr)
{
    /// <summary>The last 400 characters of stderr, else stdout; null when both are blank (the caller shows "stopped with code").</summary>
    public string? ErrorSummary
    {
        get
        {
            var text = !string.IsNullOrWhiteSpace(Stderr) ? Stderr : !string.IsNullOrWhiteSpace(Stdout) ? Stdout : null;
            return text is null ? null : text.Length > 400 ? text[^400..] : text;
        }
    }
}

// Port of: ClaudeModel
public sealed record ClaudeModel(string Value, string Name);

// Port of: the pure parts of CLIWriter (Diduny/Core/Notes/NotesWriters.swift). OPEN-QUESTION Q61: the CLI writers do
// not run on Windows yet (docs/windows-handoff/p7-notes-cli-spike.md); their answer parsers are ported with the tests.
public static class NotesCli
{
    /// <summary>Settings that keep Codex from reading files, running commands or fetching pages (codex-cli 0.166.0).</summary>
    public static readonly IReadOnlyList<string> CodexLockdown =
    [
        "--config", "features.plugins=false", "--config", "features.apps=false",
        "--config", "features.shell_tool=false", "--config", "features.unified_exec=false",
        "--config", "features.browser_use=false", "--config", "features.computer_use=false",
        "--config", "features.in_app_browser=false", "--config", "features.code_mode_host=false",
        "--config", "web_search=\"disabled\"",
    ];

    /// <summary>A TOML basic string: quotes and backslashes escaped.</summary>
    public static string TomlString(string text) =>
        "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    /// <summary>Older CLIs print one result object; newer ones print every message as an array.</summary>
    public static string ParseClaude(CliRunResult run)
    {
        JsonNode? json;
        try
        {
            json = JsonNode.Parse(run.Stdout);
        }
        catch (JsonException)
        {
            json = null;
        }

        var result = json as JsonObject
            ?? (json as JsonArray)?.OfType<JsonObject>().LastOrDefault(o => Str(o["type"]) == "result");
        if (result is null)
        {
            throw new NotesException(NotesErrorKind.Tool, run.ErrorSummary);
        }

        if (result["is_error"]?.GetValueKind() == JsonValueKind.True)
        {
            throw new NotesException(NotesErrorKind.Tool, Str(result["result"]) ?? run.ErrorSummary);
        }

        if (result["structured_output"] is { } structured)
        {
            return structured.ToJsonString();
        }

        return Str(result["result"]) ?? string.Empty;
    }

    /// <summary><c>gemini -o json</c> prints <c>{"response": ...}</c> or <c>{"error": {"message": ...}}</c>.</summary>
    public static string ParseGemini(CliRunResult run)
    {
        var start = run.Stdout.IndexOf('{', StringComparison.Ordinal);
        var body = start >= 0 ? run.Stdout[start..] : run.Stdout;
        JsonObject? json;
        try
        {
            json = JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException)
        {
            json = null;
        }

        if (json is null)
        {
            throw new NotesException(NotesErrorKind.Tool, run.ErrorSummary);
        }

        if (json["error"] is JsonObject error)
        {
            throw new NotesException(NotesErrorKind.Tool, Str(error["message"]) ?? run.ErrorSummary);
        }

        return Str(json["response"]) ?? throw new NotesException(NotesErrorKind.Tool, run.ErrorSummary);
    }

    /// <summary>The models of Claude Code's <c>initialize</c> answer; null when none is listed.</summary>
    public static IReadOnlyList<ClaudeModel>? ParseClaudeModels(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            JsonObject? json;
            try
            {
                json = JsonNode.Parse(line) as JsonObject;
            }
            catch (JsonException)
            {
                continue;
            }

            if (json is null || Str(json["type"]) != "control_response"
                || (json["response"] as JsonObject)?["response"] is not JsonObject response
                || response["models"] is not JsonArray models)
            {
                continue;
            }

            var listed = models.OfType<JsonObject>()
                .Select(m => (Value: Str(m["value"]), Name: Str(m["displayName"])))
                .Where(m => !string.IsNullOrEmpty(m.Value))
                .Select(m => new ClaudeModel(m.Value!, m.Name ?? m.Value!))
                .ToList();
            return listed.Count == 0 ? null : listed;
        }

        return null;
    }

    /// <summary>"2.1.319 (Claude Code)" or "codex-cli 0.166.0" to "2.1.319" / "0.166.0".</summary>
    public static string ShortVersion(string text) =>
        text.Split([' ', '('], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(p => char.IsDigit(p[0])) ?? text;

    private static string? Str(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;
}
