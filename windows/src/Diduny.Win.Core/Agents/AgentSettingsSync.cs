using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Agents;

// Port of: AgentSettingsSync (Diduny/Core/Agents/AgentSettingsSync.swift)
/// <summary>
/// Keeps the agent settings file and <see cref="SettingsStore"/> in step for the keys in <see cref="AgentSettings"/>.
/// settings.json stays the store; the file is a copy agents may edit (spec 15 section 4.1).
/// At launch and whenever Diduny changes a listed setting the file is rewritten with the values in use. When the file
/// changes on disk, valid values are applied, invalid ones are listed under "problems", and the file is rewritten. An
/// edit made while Diduny was closed is applied at the next launch. The host calls <see cref="Start"/> once, then
/// <see cref="Check"/> (debounced by 0.3 s) on a folder or settings change. Single-threaded: call on the UI thread.
/// </summary>
public sealed class AgentSettingsSync(SettingsStore settings, string filePath)
{
    /// <summary>A SHA-256 of the bytes Diduny last wrote (Mac keeps the bytes in UserDefaults).</summary>
    public const string LastWrittenKey = "agents.settingsFile.lastWritten";

    private List<string> lastProblems = [];

    public string FilePath => filePath;

    /// <summary>True for a settings.json key this sync mirrors (the host rewrites the file when one changes).</summary>
    public static bool IsMirrored(string settingsKey) => settingsKey is SettingsStore.Keys.WhisperPrompt or SettingsStore.Keys.WhisperLanguage
        or SettingsStore.Keys.ManualSpeechLanguageHints or SettingsStore.Keys.TranslationTargetLanguages or SettingsStore.Keys.MessageFormattingMode
        or SettingsStore.Keys.DictationSilenceAutoStopEnabled or SettingsStore.Keys.DictationSilenceAutoStopSeconds
        or SettingsStore.Keys.MeetingSilenceAutoStopEnabled or SettingsStore.Keys.MeetingSilenceAutoStopSeconds or SettingsStore.Keys.PlaySoundOnCompletion;

    public void Start()
    {
        // An edit made while Diduny was closed differs from what Diduny last wrote.
        if (ReadFile() is { } data && Hash(data) != settings.GetString(LastWrittenKey))
        {
            ApplyFile();
        }
        else
        {
            WriteFile();
        }
    }

    /// <summary>The coalesced check: a file edit seen in the burst wins over a settings change, so an edit is never lost.</summary>
    public void Check(bool fileChanged)
    {
        if (fileChanged)
        {
            ApplyFile();
        }
        else
        {
            WriteFile();
        }
    }

    /// <summary>Current values from the settings store, as JSON values.</summary>
    public static JsonObject CurrentValues(SettingsStore settings) => new()
    {
        ["whisperPrompt"] = settings.WhisperPrompt,
        ["whisperLanguage"] = settings.WhisperLanguage,
        ["speechLanguages"] = AgentJson.Strings(settings.ManualSpeechLanguageHints),
        ["translationTargetLanguages"] = AgentJson.Strings(settings.TranslationTargetLanguages),
        ["messageFormattingMode"] = settings.MessageFormattingMode.SettingsName(),
        ["dictationSilenceAutoStopEnabled"] = settings.DictationSilenceAutoStopEnabled,
        ["dictationSilenceAutoStopSeconds"] = settings.DictationSilenceAutoStopSeconds,
        ["meetingSilenceAutoStopEnabled"] = settings.MeetingSilenceAutoStopEnabled,
        ["meetingSilenceAutoStopSeconds"] = settings.MeetingSilenceAutoStopSeconds,
        ["playSoundOnCompletion"] = settings.PlaySoundOnCompletion,
    };

    /// <summary>Writes one validated value through the settings store, so the app reacts as if the user changed it.</summary>
    public static void Apply(SettingsStore settings, string name, JsonNode value)
    {
        ArgumentNullException.ThrowIfNull(settings);
        switch (name)
        {
            case "whisperPrompt": settings.WhisperPrompt = AgentJson.Text(value) ?? settings.WhisperPrompt; break;
            case "whisperLanguage": settings.WhisperLanguage = AgentJson.Text(value) ?? settings.WhisperLanguage; break;
            case "speechLanguages": settings.ManualSpeechLanguageHints = Strings(value); break;
            case "translationTargetLanguages":
                if (Strings(value) is { Count: > 0 } codes)
                {
                    settings.TranslationTargetLanguages = codes;
                }

                break;
            case "messageFormattingMode": settings.MessageFormattingMode = MessageFormatting.ParseMode(AgentJson.Text(value)); break;
            case "dictationSilenceAutoStopEnabled": settings.DictationSilenceAutoStopEnabled = AgentJson.Bool(value) ?? settings.DictationSilenceAutoStopEnabled; break;
            case "dictationSilenceAutoStopSeconds": settings.DictationSilenceAutoStopSeconds = AgentJson.Number(value) ?? settings.DictationSilenceAutoStopSeconds; break;
            case "meetingSilenceAutoStopEnabled": settings.MeetingSilenceAutoStopEnabled = AgentJson.Bool(value) ?? settings.MeetingSilenceAutoStopEnabled; break;
            case "meetingSilenceAutoStopSeconds": settings.MeetingSilenceAutoStopSeconds = AgentJson.Number(value) ?? settings.MeetingSilenceAutoStopSeconds; break;
            case "playSoundOnCompletion": settings.PlaySoundOnCompletion = AgentJson.Bool(value) ?? settings.PlaySoundOnCompletion; break;
            default: break;
        }
    }

    /// <summary>Validates every key of an edited file and applies the valid ones that differ. Returns the problems, sorted.</summary>
    public static IReadOnlyList<string> ApplyEdits(SettingsStore settings, JsonObject edited, JsonObject current)
    {
        ArgumentNullException.ThrowIfNull(edited);
        ArgumentNullException.ThrowIfNull(current);
        var problems = new List<string>();
        foreach (var (name, raw) in edited)
        {
            var (value, error) = AgentSettings.Validate(name, raw);
            if (error is not null)
            {
                problems.Add(error);
            }
            else if (!JsonNode.DeepEquals(value, current[name]))
            {
                Apply(settings, name, value!);
            }
        }

        return [.. problems.Order(StringComparer.Ordinal)];
    }

    private void ApplyFile()
    {
        if (ReadFile() is not { } data)
        {
            WriteFile();
            return;
        }

        if (Hash(data) == settings.GetString(LastWrittenKey))
        {
            return;
        }

        if (AgentSettings.ReadSettings(filePath) is not { } edited)
        {
            lastProblems = ["The file is not valid JSON with a \"settings\" object, so it was rewritten with the settings in use."];
            Log.App.Error($"agent settings file was not readable; rewriting it");
            WriteFile();
            return;
        }

        lastProblems = [.. ApplyEdits(settings, edited, CurrentValues(settings))];
        if (lastProblems.Count > 0)
        {
            Log.App.Info($"agent settings: {lastProblems.Count} values ignored");
        }

        WriteFile();
    }

    private void WriteFile()
    {
        var data = AgentSettings.FileData(CurrentValues(settings), lastProblems);
        var hash = Hash(data);
        if (ReadFile() is { } existing && existing.AsSpan().SequenceEqual(data))
        {
            if (settings.GetString(LastWrittenKey) != hash)
            {
                settings.Set(LastWrittenKey, hash);
            }

            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            settings.Set(LastWrittenKey, hash);
            var temp = filePath + ".tmp";
            File.WriteAllBytes(temp, data);
            File.Move(temp, filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.App.Error($"could not write the agent settings file {Log.Error(ex)}");
        }
    }

    private byte[]? ReadFile()
    {
        try
        {
            return File.Exists(filePath) ? File.ReadAllBytes(filePath) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static List<string> Strings(JsonNode? node) =>
        node is JsonArray array ? [.. array.Select(AgentJson.Text).OfType<string>()] : [];
}
