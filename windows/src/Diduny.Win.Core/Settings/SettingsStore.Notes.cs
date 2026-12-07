using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Notes;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Settings;

// Port of: NotesSettings (Diduny/Core/Notes/NotesSettings.swift). Spec 12 sections 11.3, 11.6, 11.7. Every key starts
// with "notes."; defaults are the Mac ones. The API key lives in Credential Manager (NotesApiKey), not here.
public sealed partial class SettingsStore
{
    /// <summary>Names Claude Code resolves to its latest model of that family; shown until it lists its own.</summary>
    public static readonly IReadOnlyList<string> NotesClaudeAliases = ["sonnet", "haiku", "opus", "fable"];

    private static readonly IReadOnlySet<NotesSection> DefaultNotesSections =
        new HashSet<NotesSection> { NotesSection.Summary, NotesSection.Decisions, NotesSection.ActionItems, NotesSection.OpenQuestions };

    private T NotesValue<T>(string key, T fallback)
        where T : struct, Enum => NotesKinds.Parse(GetString("notes." + key), fallback);

    private void SetNotesValue<T>(string key, T value)
        where T : struct, Enum => Set("notes." + key, NotesKinds.Raw(value));

    private DateTimeOffset? GetDate(string key) =>
        GetString(key) is { } raw && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? date : null;

    private void SetDate(string key, DateTimeOffset? value) =>
        Set(key, value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    // MARK: - Who writes

    public NotesWriterGroup NotesGroup
    {
        get => NotesValue("group", NotesWriterGroup.Off);
        set => SetNotesValue("group", value);
    }

    public NotesWriterKind NotesLocalServer
    {
        get => NotesValue("localServer", NotesWriterKind.Ollama);
        set => SetNotesValue("localServer", value);
    }

    public NotesWriterKind NotesSubscriptionTool
    {
        get => NotesValue("subscriptionTool", NotesWriterKind.ClaudeCode);
        set => SetNotesValue("subscriptionTool", value);
    }

    /// <summary>The writer that runs. Diduny cloud has no writer yet, so it counts as nobody.</summary>
    public NotesWriterKind NotesWriter => NotesGroup switch
    {
        NotesWriterGroup.Local => NotesLocalServer,
        NotesWriterGroup.Subscription => NotesSubscriptionTool,
        _ => NotesWriterKind.Off,
    };

    public string NotesAddress(NotesWriterKind kind) =>
        GetString("notes.address." + NotesKinds.Raw(kind)) is { } value && !string.IsNullOrWhiteSpace(value) ? value : kind.DefaultAddress();

    public void SetNotesAddress(string value, NotesWriterKind kind) => Set("notes.address." + NotesKinds.Raw(kind), value);

    /// <summary>Model name for a local server or an OpenAI-style API.</summary>
    public string NotesModel(NotesWriterKind kind) => GetString("notes.model." + NotesKinds.Raw(kind)) ?? string.Empty;

    public void SetNotesModel(string value, NotesWriterKind kind) => Set("notes.model." + NotesKinds.Raw(kind), value);

    /// <summary>Claude Code's <c>--model</c>; until the user picks one, the alias of the tier chosen earlier.</summary>
    public string NotesClaudeModel =>
        NotesModel(NotesWriterKind.ClaudeCode) is { Length: > 0 } model && !string.IsNullOrWhiteSpace(model)
            ? model
            : NotesTier(NotesWriterKind.ClaudeCode).ClaudeAlias();

    public NotesModelTier NotesTier(NotesWriterKind kind) => NotesValue("tier." + NotesKinds.Raw(kind), NotesModelTier.Standard);

    public void SetNotesTier(NotesModelTier tier, NotesWriterKind kind) => SetNotesValue("tier." + NotesKinds.Raw(kind), tier);

    public NotesApiProvider NotesApiProvider
    {
        get => NotesValue("apiProvider", Notes.NotesApiProvider.Anthropic);
        set => SetNotesValue("apiProvider", value);
    }

    public string NotesApiAddress
    {
        get => GetString(Keys.NotesApiAddress) ?? string.Empty;
        set => Set(Keys.NotesApiAddress, value);
    }

    // MARK: - When

    public NotesMeetingTiming NotesMeetingTiming
    {
        get => NotesValue("meetingTiming2", Notes.NotesMeetingTiming.AfterRecording);
        set
        {
            var wasOn = NotesMeetingTiming != Notes.NotesMeetingTiming.OnRequest;
            SetNotesValue("meetingTiming2", value);
            if (value == Notes.NotesMeetingTiming.OnRequest)
            {
                NotesMeetingAutoSince = null;
            }
            else if (!wasOn || NotesMeetingAutoSince is null)
            {
                NotesMeetingAutoSince = DateTimeOffset.Now;
            }
        }
    }

    public NotesVoiceTiming NotesVoiceTiming
    {
        get => NotesValue("voiceTiming2", Notes.NotesVoiceTiming.OnRequest);
        set
        {
            var wasOn = NotesVoiceTiming != Notes.NotesVoiceTiming.OnRequest;
            SetNotesValue("voiceTiming2", value);
            if (value == Notes.NotesVoiceTiming.OnRequest)
            {
                NotesVoiceAutoSince = null;
            }
            else if (!wasOn || NotesVoiceAutoSince is null)
            {
                NotesVoiceAutoSince = DateTimeOffset.Now;
            }
        }
    }

    /// <summary>Automatic notes cover only recordings made after they were turned on, per kind.</summary>
    public DateTimeOffset? NotesMeetingAutoSince
    {
        get => GetDate(Keys.NotesMeetingAutoSince);
        set => SetDate(Keys.NotesMeetingAutoSince, value);
    }

    public DateTimeOffset? NotesVoiceAutoSince
    {
        get => GetDate(Keys.NotesVoiceAutoSince);
        set => SetDate(Keys.NotesVoiceAutoSince, value);
    }

    /// <summary>
    /// Meeting notes are on unless the user chose "Only when I ask". Someone who never chose gets them from the first
    /// check with a writer set up; earlier meetings still go through Earlier recordings.
    /// </summary>
    public void StartDefaultMeetingNotes()
    {
        if (NotesMeetingTiming != Notes.NotesMeetingTiming.OnRequest && NotesMeetingAutoSince is null)
        {
            NotesMeetingAutoSince = DateTimeOffset.Now;
        }
    }

    public bool NotesWaitForPower
    {
        get => GetBool("notes.waitForPower") ?? true;
        set => Set("notes.waitForPower", value);
    }

    public bool NotesNotifyWhenReady
    {
        get => GetBool("notes.notify") ?? false;
        set => Set("notes.notify", value);
    }

    // MARK: - Contents

    public NotesTemplate NotesMeetingTemplate
    {
        get => NotesValue("meetingTemplate", NotesTemplate.Meeting);
        set => SetNotesValue("meetingTemplate", value);
    }

    /// <summary>Stored as a JSON string array, as the Mac string array.</summary>
    public IReadOnlySet<NotesSection> NotesSections
    {
        get
        {
            if (GetString(Keys.NotesSections) is not { } raw)
            {
                return DefaultNotesSections;
            }

            try
            {
                var list = JsonSerializer.Deserialize<List<string>>(raw) ?? [];
                return list.Select(r => (Ok: Enum.GetValues<NotesSection>().Any(s => NotesKinds.Raw(s) == r), Value: NotesKinds.Parse(r, NotesSection.Summary)))
                    .Where(p => p.Ok).Select(p => p.Value).ToHashSet();
            }
            catch (JsonException)
            {
                return DefaultNotesSections;
            }
        }

        set => Set(Keys.NotesSections, JsonSerializer.Serialize(value.OrderBy(s => s).Select(NotesKinds.Raw).ToList()));
    }

    public NotesLanguage NotesLanguage
    {
        get => NotesValue("language2", Notes.NotesLanguage.Same);
        set => SetNotesValue("language2", value);
    }

    public NotesLength NotesLength
    {
        get => NotesValue("length", Notes.NotesLength.Standard);
        set => SetNotesValue("length", value);
    }

    public string NotesTerms
    {
        get => GetString("notes.terms") ?? string.Empty;
        set => Set("notes.terms", value);
    }

    public bool NotesUseCalendarNames
    {
        get => GetBool("notes.calendarNames") ?? true;
        set => Set("notes.calendarNames", value);
    }

    public string? NotesCustomPrompt(NotesTemplate template) =>
        GetString("notes.prompt." + NotesKinds.Raw(template)) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;

    public void SetNotesCustomPrompt(string? value, NotesTemplate template) => Set("notes.prompt." + NotesKinds.Raw(template), value);

    public string NotesPrompt(NotesTemplate template) => NotesCustomPrompt(template) ?? NotesPrompts.DefaultPrompt(template);

    // MARK: - Checking

    public bool NotesCheckAgainstTranscript
    {
        get => GetBool("notes.check") ?? false;
        set => Set("notes.check", value);
    }

    public bool NotesShowTimes
    {
        get => GetBool("notes.showTimes") ?? true;
        set => Set("notes.showTimes", value);
    }

    public NotesNoOwner NotesNoOwner
    {
        get => NotesValue("noOwner", Notes.NotesNoOwner.WriteNoOwner);
        set => SetNotesValue("noOwner", value);
    }

    public bool NotesMarkUnknownNames
    {
        get => GetBool("notes.markUnknownNames") ?? true;
        set => Set("notes.markUnknownNames", value);
    }

    // MARK: - Last run

    public NotesLastRun? GetNotesLastRun(NotesWriterKind kind)
    {
        if (GetString("notes.lastRun." + NotesKinds.Raw(kind)) is not { } raw)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<NotesLastRun>(raw);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void SetNotesLastRun(Recording recording, int seconds, string writer, NotesWriterKind kind)
    {
        var run = new NotesLastRun(seconds, Math.Max(1, (int)(recording.EffectiveDurationSeconds / 60)), writer, recording.Id);
        Set("notes.lastRun." + NotesKinds.Raw(kind), JsonSerializer.Serialize(run));
    }

    /// <summary>Seconds per recording minute from the last run, used for time estimates.</summary>
    public double? NotesSecondsPerMinute(NotesWriterKind kind) =>
        GetNotesLastRun(kind) is { } run ? (double)run.Seconds / run.RecordingMinutes : null;

    // MARK: - CLI approval (kept for the Q61 CLI writers; unused while they are not available on Windows)

    public string? NotesApprovedPath(NotesWriterKind kind) => GetString($"notes.approval.{NotesKinds.Raw(kind)}.path");

    public DateTimeOffset? NotesApprovalDate(NotesWriterKind kind) => GetDate($"notes.approval.{NotesKinds.Raw(kind)}.date");

    public void ApproveNotesTool(NotesWriterKind kind, string path)
    {
        Set($"notes.approval.{NotesKinds.Raw(kind)}.path", path);
        SetDate($"notes.approval.{NotesKinds.Raw(kind)}.date", DateTimeOffset.Now);
    }

    public void RevokeNotesTool(NotesWriterKind kind)
    {
        Set<string>($"notes.approval.{NotesKinds.Raw(kind)}.path", null);
        Set<string>($"notes.approval.{NotesKinds.Raw(kind)}.date", null);
    }

    /// <summary>Automatic-note failures (AutomaticNotesFailures), as JSON.</summary>
    public string? NotesAutomaticFailures
    {
        get => GetString(Keys.NotesAutomaticFailures);
        set => Set(Keys.NotesAutomaticFailures, value);
    }

    public static partial class Keys
    {
        public const string NotesApiAddress = "notes.apiAddress";
        public const string NotesMeetingAutoSince = "notes.meetingAutoSince";
        public const string NotesVoiceAutoSince = "notes.voiceAutoSince";
        public const string NotesSections = "notes.sections";
        public const string NotesAutomaticFailures = "notes.automaticFailures";
    }
}

// Port of: NotesSettings.LastRun
public sealed record NotesLastRun(
    [property: JsonPropertyName("seconds")] int Seconds,
    [property: JsonPropertyName("recordingMinutes")] int RecordingMinutes,
    [property: JsonPropertyName("writer")] string Writer,
    [property: JsonPropertyName("recordingID")] Guid? RecordingId);

/// <summary>The notes API key in Credential Manager (<c>Diduny/&lt;channel&gt;/notes.apiKey</c>, spec 12 section 12.3).</summary>
public sealed class NotesApiKey(ISecretStore secrets)
{
    public const string SecretKey = "notes.apiKey";

    public string? Value
    {
        get => secrets.Read(SecretKey) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                secrets.Delete(SecretKey);
            }
            else
            {
                secrets.Write(SecretKey, value);
            }
        }
    }
}
