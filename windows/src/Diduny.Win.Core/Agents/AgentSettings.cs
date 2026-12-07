using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Agents;

// Port of: AgentSettings (Diduny/Core/Agents/AgentSettings.swift)
/// <summary>
/// Settings that local agents may change through <c>%USERPROFILE%\.config\diduny\settings.json</c> (spec 15 section 4.1).
/// Shared by the app (which applies them) and the <c>diduny</c> tool (which validates before writing). Settings that
/// could reroute audio (addresses), delete recordings (retention), or change hotkeys, devices and permissions are
/// deliberately not here. OPEN-QUESTION Q106: the Mac keys <c>fillerWords</c> and <c>speakerIdentificationEnabled</c>
/// are left out, Windows has no such setting yet.
/// </summary>
public static class AgentSettings
{
    public enum KindTag
    {
        Text,
        Bool,
        Number,
        Choice,
        Words,
        Languages,
        Language,
    }

    public sealed record Kind(KindTag Tag, int MaxLength = 0, double Min = 0, double Max = 0, IReadOnlyList<string>? Options = null, bool AllowAuto = false);

    public sealed record Key(string Name, Kind Kind, string Help);

    public static IReadOnlyList<Key> Keys { get; } =
    [
        new("whisperPrompt", new Kind(KindTag.Text, MaxLength: 2000),
            "Words and spelling hints for local (Whisper) transcription."),
        new("whisperLanguage", new Kind(KindTag.Language, AllowAuto: true),
            "Language for local transcription, a code such as \"uk\", or \"auto\"."),
        new("speechLanguages", new Kind(KindTag.Languages),
            "Languages you speak, as codes such as [\"uk\", \"en\"]. Helps cloud transcription."),
        new("translationTargetLanguages", new Kind(KindTag.Languages),
            "Languages Diduny offers to translate into, as codes."),
        new("messageFormattingMode", new Kind(KindTag.Choice, Options: ["normal", "chat"]),
            "\"chat\" formats pasted text for chat apps; \"normal\" leaves it as is."),
        new("dictationSilenceAutoStopEnabled", new Kind(KindTag.Bool),
            "Stop dictation after a pause."),
        new("dictationSilenceAutoStopSeconds", new Kind(KindTag.Number, Min: 1, Max: 10),
            "Seconds of silence before dictation stops, 1 to 10."),
        new("meetingSilenceAutoStopEnabled", new Kind(KindTag.Bool),
            "Stop a meeting recording after a long silence."),
        new("meetingSilenceAutoStopSeconds", new Kind(KindTag.Number, Min: 10, Max: 300),
            "Seconds of silence before a meeting recording stops, 10 to 300."),
        new("playSoundOnCompletion", new Kind(KindTag.Bool),
            "Play a sound when a transcription is ready."),
    ];

    public const string FileComment = "Diduny settings that local agents may change. Diduny applies valid changes within a second and rewrites this file with the settings in use. Invalid values are listed under \"problems\" and ignored. Run `diduny settings list` for what each setting does.";

    public static Key? Find(string name) => Keys.FirstOrDefault(k => k.Name == name);

    /// <summary>
    /// <c>%USERPROFILE%\.config\diduny\settings.json</c> for the release build, <c>settings.dev.json</c> for DEV,
    /// <c>settings.test.json</c> for TEST, so the builds never overwrite each other's file (OPEN-QUESTION Q105).
    /// </summary>
    public static string FilePath(string homeDirectory, AppChannel channel)
    {
        var suffix = channel switch
        {
            AppChannel.Dev => ".dev",
            AppChannel.Test => ".test",
            _ => string.Empty,
        };
        return Path.Combine(homeDirectory, ".config", "diduny", $"settings{suffix}.json");
    }

    public static string UnknownKey(string name) => $"{name}: not a setting agents can change";

    private static string Invalid(string name, string reason) => $"{name}: {reason}";

    /// <summary>Checks a JSON value and returns it normalized (trimmed words, lowercased codes), or the problem.</summary>
    public static (JsonNode? Value, string? Error) Validate(string name, JsonNode? value)
    {
        if (Find(name) is not { } key)
        {
            return (null, UnknownKey(name));
        }

        var kind = key.Kind;
        switch (kind.Tag)
        {
            case KindTag.Text:
                if (AgentJson.Text(value) is not { } text)
                {
                    return (null, Invalid(name, "must be text"));
                }

                return text.Length > kind.MaxLength
                    ? (null, Invalid(name, $"longer than {kind.MaxLength} characters"))
                    : (JsonValue.Create(text), null);
            case KindTag.Bool:
                return AgentJson.Bool(value) is { } flag ? (JsonValue.Create(flag), null) : (null, Invalid(name, "must be true or false"));
            case KindTag.Number:
                if (AgentJson.Number(value) is not { } number)
                {
                    return (null, Invalid(name, "must be a number"));
                }

                return number >= kind.Min && number <= kind.Max
                    ? (JsonValue.Create(number), null)
                    : (null, Invalid(name, string.Create(CultureInfo.InvariantCulture, $"must be from {(int)kind.Min} to {(int)kind.Max}")));
            case KindTag.Choice:
                return AgentJson.Text(value) is { } choice && kind.Options!.Contains(choice)
                    ? (JsonValue.Create(choice), null)
                    : (null, Invalid(name, "must be one of: " + string.Join(", ", kind.Options!)));
            case KindTag.Words:
                if (StringList(value) is not { } words)
                {
                    return (null, Invalid(name, "must be a list of text"));
                }

                return (AgentJson.Strings(words.Select(w => w.Trim()).Where(w => w.Length > 0)), null);
            case KindTag.Languages:
                if (StringList(value) is not { } codes)
                {
                    return (null, Invalid(name, "must be a list of language codes"));
                }

                var result = new List<string>();
                foreach (var code in codes)
                {
                    if (SupportedLanguage.NormalizedCode(code) is not { } normalized)
                    {
                        return (null, Invalid(name, $"\"{code}\" is not a supported language code"));
                    }

                    if (!result.Contains(normalized))
                    {
                        result.Add(normalized);
                    }
                }

                return (AgentJson.Strings(result), null);
            default:
                return AgentJson.Text(value) is { } raw && SupportedLanguage.NormalizedCode(raw, kind.AllowAuto) is { } language
                    ? (JsonValue.Create(language), null)
                    : (null, Invalid(name, "must be a supported language code" + (kind.AllowAuto ? " or \"auto\"" : string.Empty)));
        }
    }

    /// <summary>
    /// Parses a command line value for <c>diduny settings set</c>: true/false, a number, a JSON array, or
    /// comma-separated items for lists. Anything else is text.
    /// </summary>
    public static JsonNode ParseArgument(string raw, string name)
    {
        if (Find(name) is not { } key)
        {
            return JsonValue.Create(raw);
        }

        switch (key.Kind.Tag)
        {
            case KindTag.Bool:
                return raw.ToLowerInvariant() switch
                {
                    "true" or "yes" or "on" or "1" => JsonValue.Create(true),
                    "false" or "no" or "off" or "0" => JsonValue.Create(false),
                    _ => JsonValue.Create(raw),
                };
            case KindTag.Number:
                return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    ? JsonValue.Create(number)
                    : JsonValue.Create(raw);
            case KindTag.Words:
            case KindTag.Languages:
                if (raw.StartsWith('['))
                {
                    try
                    {
                        if (JsonNode.Parse(raw) is JsonArray array && StringList(array) is { } list)
                        {
                            return AgentJson.Strings(list);
                        }
                    }
                    catch (JsonException)
                    {
                        // Not JSON: fall through to the comma list, as the Mac does.
                    }
                }

                return AgentJson.Strings(raw.Split(',').Select(p => p.Trim(' ')));
            default:
                return JsonValue.Create(raw);
        }
    }

    /// <summary>The file's JSON: comment, settings and problems, keys sorted, with a final newline.</summary>
    public static byte[] FileData(JsonObject settings, IReadOnlyList<string> problems)
    {
        var obj = new JsonObject
        {
            ["comment"] = FileComment,
            ["settings"] = settings.DeepClone(),
        };
        if (problems.Count > 0)
        {
            obj["problems"] = AgentJson.Strings(problems);
        }

        return AgentJson.WriteBytes(obj);
    }

    /// <summary>The <c>settings</c> object of a file, or null when the file is missing or not JSON.</summary>
    public static JsonObject? ReadSettings(string path)
    {
        try
        {
            return File.Exists(path) && JsonNode.Parse(File.ReadAllBytes(path)) is JsonObject obj && obj["settings"] is JsonObject settings
                ? (JsonObject)settings.DeepClone()
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Port of: SettingsCommand.display: how <c>settings list</c> and <c>get</c> print a value.</summary>
    public static string Display(JsonNode? value) => value switch
    {
        null => "(not set)",
        JsonArray list => "[" + string.Join(", ", list.Select(i => "\"" + (AgentJson.Text(i) ?? i?.ToJsonString()) + "\"")) + "]",
        _ when AgentJson.Text(value) is { } text => "\"" + text + "\"",
        _ when AgentJson.Bool(value) is { } flag => flag ? "true" : "false",
        _ when AgentJson.Number(value) is { } number => AgentJson.NumberText(number),
        _ => value.ToJsonString(),
    };

    private static List<string>? StringList(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return null;
        }

        var list = new List<string>();
        foreach (var item in array)
        {
            if (AgentJson.Text(item) is not { } text)
            {
                return null;
            }

            list.Add(text);
        }

        return list;
    }
}
