using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Diduny.Win.Core.Diagnostics;

/// <summary>
/// The second privacy guard of a diagnostics export (AGENTS.md "Privacy and logs"; Mac DiagnosticsExporter: "no audio,
/// transcripts, titles, file names, emails, keys or tokens"). The logs are already private by construction (Log writes
/// strings as &lt;private&gt;); this pass also removes what a mistake could leak: only lines in the log format stay, and
/// URLs, emails, paths, file names, quoted text and non-ASCII words in them are replaced. Settings keep only numbers,
/// booleans and short identifier-like strings.
/// </summary>
public static partial class DiagnosticsSanitizer
{
    public const string Redacted = "<redacted>";

    /// <summary>One log file: lines that are not in the FileLogSink format are dropped, the others are cleaned.</summary>
    public static string SanitizeLog(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var output = new StringBuilder();
        foreach (var line in text.Split('\n'))
        {
            var match = LogLine().Match(line.TrimEnd('\r'));
            if (match.Success)
            {
                output.Append(match.Groups["head"].Value).Append(SanitizeText(match.Groups["message"].Value)).Append('\n');
            }
        }

        return output.ToString();
    }

    /// <summary>Replaces URLs, emails, paths, file names, quoted text and runs of non-ASCII text.</summary>
    public static string SanitizeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = Url().Replace(text, Redacted);
        text = Email().Replace(text, Redacted);
        text = WindowsPath().Replace(text, Redacted);
        text = UnixPath().Replace(text, Redacted);
        text = Quoted().Replace(text, Redacted);
        text = FileName().Replace(text, Redacted);
        return NonAscii().Replace(text, Redacted);
    }

    /// <summary>A copy of settings.json with every value that could hold text, a path, a name or a secret replaced.</summary>
    public static JsonNode? SanitizeSettings(JsonNode? node, string? key = null)
    {
        if (key is not null && IsSensitiveKey(key))
        {
            return node is null ? null : JsonValue.Create(Redacted);
        }

        switch (node)
        {
            case JsonObject obj:
                var copy = new JsonObject();
                foreach (var (name, value) in obj)
                {
                    copy[name] = SanitizeSettings(value, name);
                }

                return copy;
            case JsonArray array:
                return new JsonArray([.. array.Select(item => SanitizeSettings(item))]);
            case JsonValue value when value.TryGetValue<string>(out var text):
                return JsonValue.Create(SafeValue().IsMatch(text) ? text : Redacted);
            case null:
                return null;
            default:
                return node.DeepClone();
        }
    }

    [GeneratedRegex(@"^(?<head>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} \[(Debug|Info|Warning|Error)\] [A-Za-z0-9_-]+: )(?<message>.*)$")]
    private static partial Regex LogLine();

    [GeneratedRegex(@"\b[A-Za-z][A-Za-z0-9+.-]*://\S*")]
    private static partial Regex Url();

    [GeneratedRegex(@"[^\s@<>""']+@[^\s@<>""']+")]
    private static partial Regex Email();

    [GeneratedRegex(@"(\b[A-Za-z]:[\\/]|\\\\)[^\s""'<>|]*")]
    private static partial Regex WindowsPath();

    [GeneratedRegex(@"(?<![\w>])/(Users|home|tmp|var|mnt)/\S*")]
    private static partial Regex UnixPath();

    [GeneratedRegex(@"""[^""]*""|'[^']*'|«[^»]*»")]
    private static partial Regex Quoted();

    /// <summary>name.ext with a letter in the extension (a version such as 10.0.26100 stays).</summary>
    [GeneratedRegex(@"[^\s\\/:*?""<>|=()\[\],]+\.[A-Za-z][A-Za-z0-9]{0,4}\b")]
    private static partial Regex FileName();

    [GeneratedRegex(@"[^\x00-\x7F]+(\s+[^\x00-\x7F]+)*")]
    private static partial Regex NonAscii();

    /// <summary>A key with a word (camelCase or snake_case) that names a secret, a person, a place or text.</summary>
    public static bool IsSensitiveKey(string key) =>
        KeyWords().Split(key).Any(word => SensitiveWords.Contains(word.ToLowerInvariant()));

    private static readonly HashSet<string> SensitiveWords =
    [
        "token", "tokens", "secret", "password", "credential", "credentials", "cookie", "api", "email", "mail", "url", "urls",
        "uri", "path", "paths", "folder", "directory", "dir", "file", "files", "device", "name", "names", "text", "transcript",
        "vocabulary", "word", "words", "prompt", "title", "note", "notes", "account", "user", "id", "uid",
    ];

    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])|[_\-.\s]+")]
    private static partial Regex KeyWords();

    /// <summary>Enum values, language codes, versions: short, no spaces, dots only between digits.</summary>
    [GeneratedRegex(@"^([A-Za-z0-9_+-]{1,40}|\d+(\.\d+){1,3})$")]
    private static partial Regex SafeValue();
}
