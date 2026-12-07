namespace Diduny.Win.Core.Notes;

// Port of: NotesWriterGroup (Diduny/Core/Notes/NotesSettings.swift). The four choices at the top of Notes settings.
public enum NotesWriterGroup
{
    Local,
    Subscription,
    Cloud,
    Off,
}

// Port of: NotesWriterKind (Diduny/Core/Notes/NotesSettings.swift). Raw values are the Mac ones.
/// <summary>
/// The program or service that writes the notes. Local servers keep the transcript on this PC; the CLIs and the API key
/// send it to their vendor under the user's account.
/// </summary>
public enum NotesWriterKind
{
    Off,
    Ollama,
    LmStudio,
    OpenAICompatible,
    ClaudeCode,
    Codex,
    Gemini,
    ApiKey,
}

// Port of: NotesModelTier (Diduny/Core/Notes/NotesSettings.swift).
public enum NotesModelTier
{
    Standard,
    Faster,
    Capable,
}

// Port of: NotesAPIProvider (Diduny/Core/Notes/NotesSettings.swift).
public enum NotesApiProvider
{
    Anthropic,
    OpenAI,
    Other,
}

// Port of: NotesMeetingTiming (Diduny/Core/Notes/NotesSettings.swift).
public enum NotesMeetingTiming
{
    WhenIdle,
    AfterRecording,
    OnRequest,
}

// Port of: NotesVoiceTiming (Diduny/Core/Notes/NotesSettings.swift).
public enum NotesVoiceTiming
{
    OnRequest,
    Over2,
    Over5,
}

// Port of: NotesLanguage (Diduny/Core/Notes/NotesSettings.swift).
public enum NotesLanguage
{
    Same,
    Ukrainian,
    English,
}

// Port of: NotesNoOwner (Diduny/Core/Notes/NotesSettings.swift).
public enum NotesNoOwner
{
    WriteNoOwner,
    LeaveOut,
}

// Port of: NotesTemplate (Diduny/Core/Notes/RecordingNote.swift).
public enum NotesTemplate
{
    Meeting,
    OneOnOne,
    Interview,
    VoiceNote,
}

// Port of: NotesSection (Diduny/Core/Notes/RecordingNote.swift).
public enum NotesSection
{
    Summary,
    Topics,
    Decisions,
    ActionItems,
    OpenQuestions,
}

// Port of: NotesLength (Diduny/Core/Notes/RecordingNote.swift).
public enum NotesLength
{
    Short,
    Standard,
    Detailed,
}

/// <summary>Raw values (the Mac <c>rawValue</c>s), resource keys and the fixed values of the notes enums.</summary>
public static class NotesKinds
{
    public static readonly IReadOnlyList<NotesWriterKind> LocalServers = [NotesWriterKind.Ollama, NotesWriterKind.LmStudio, NotesWriterKind.OpenAICompatible];

    public static readonly IReadOnlyList<NotesWriterKind> SubscriptionTools = [NotesWriterKind.ClaudeCode, NotesWriterKind.Codex, NotesWriterKind.Gemini, NotesWriterKind.ApiKey];

    /// <summary>The Mac rawValue: the first letter lowercased ("lmStudio", "openAICompatible", "apiKey").</summary>
    public static string Raw<T>(T value)
        where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    /// <summary>Reads a Mac rawValue; unknown or missing gives <paramref name="fallback"/>.</summary>
    public static T Parse<T>(string? raw, T fallback)
        where T : struct, Enum
    {
        if (string.IsNullOrEmpty(raw))
        {
            return fallback;
        }

        foreach (var value in Enum.GetValues<T>())
        {
            if (Raw(value) == raw)
            {
                return value;
            }
        }

        return fallback;
    }

    public static bool IsLocal(this NotesWriterKind kind) => LocalServers.Contains(kind);

    public static bool IsCli(this NotesWriterKind kind) => kind is NotesWriterKind.ClaudeCode or NotesWriterKind.Codex or NotesWriterKind.Gemini;

    public static string? ExecutableName(this NotesWriterKind kind) => kind switch
    {
        NotesWriterKind.ClaudeCode => "claude",
        NotesWriterKind.Codex => "codex",
        NotesWriterKind.Gemini => "gemini",
        _ => null,
    };

    public static string Vendor(this NotesWriterKind kind) => kind switch
    {
        NotesWriterKind.ClaudeCode => "Anthropic",
        NotesWriterKind.Codex => "OpenAI",
        NotesWriterKind.Gemini => "Google",
        _ => string.Empty,
    };

    public static string DefaultAddress(this NotesWriterKind kind) => kind switch
    {
        NotesWriterKind.Ollama => "http://127.0.0.1:11434",
        NotesWriterKind.LmStudio => "http://127.0.0.1:1234",
        NotesWriterKind.OpenAICompatible => "http://127.0.0.1:8080",
        _ => string.Empty,
    };

    public static Uri? DownloadPage(this NotesWriterKind kind) => kind switch
    {
        NotesWriterKind.Ollama => new Uri("https://ollama.com"),
        NotesWriterKind.LmStudio => new Uri("https://lmstudio.ai"),
        _ => null,
    };

    /// <summary>A brand name, or null when the label is UI text (<see cref="LabelKey"/>).</summary>
    public static string? BrandName(this NotesWriterKind kind) => kind switch
    {
        NotesWriterKind.Ollama => "Ollama",
        NotesWriterKind.LmStudio => "LM Studio",
        NotesWriterKind.ClaudeCode => "Claude Code",
        NotesWriterKind.Codex => "Codex",
        NotesWriterKind.Gemini => "Gemini CLI",
        _ => null,
    };

    /// <summary>The resource key of a writer label that is UI text: Off, OpenAICompatible, ApiKey.</summary>
    public static string LabelKey(this NotesWriterKind kind) => "Notes_Writer_" + Raw(kind);

    /// <summary>The writer label: the brand, else the UI text through <paramref name="text"/>.</summary>
    public static string Label(this NotesWriterKind kind, Func<string, string> text) => kind.BrandName() ?? text(kind.LabelKey());

    public static string ClaudeAlias(this NotesModelTier tier) => tier switch
    {
        NotesModelTier.Faster => "haiku",
        NotesModelTier.Capable => "opus",
        _ => "sonnet",
    };

    public static string AnthropicModel(this NotesModelTier tier) => tier switch
    {
        NotesModelTier.Faster => "claude-haiku-5-5",
        NotesModelTier.Capable => "claude-opus-5-5",
        _ => "claude-sonnet-5-5",
    };

    /// <summary>Codex keeps the user's configured model; the tier sets how hard it thinks.</summary>
    public static string? CodexEffort(this NotesModelTier tier) => tier switch
    {
        NotesModelTier.Faster => "low",
        NotesModelTier.Capable => "high",
        _ => null,
    };

    public static string ApiProviderLabel(this NotesApiProvider provider, Func<string, string> text) => provider switch
    {
        NotesApiProvider.Anthropic => "Anthropic",
        NotesApiProvider.OpenAI => "OpenAI",
        _ => text("Notes_Api_Other"),
    };

    public static double? MinimumSeconds(this NotesVoiceTiming timing) => timing switch
    {
        NotesVoiceTiming.Over2 => 120,
        NotesVoiceTiming.Over5 => 300,
        _ => null,
    };

    public static string PromptValue(this NotesLanguage language) => language switch
    {
        NotesLanguage.Ukrainian => "Ukrainian",
        NotesLanguage.English => "English",
        _ => "the language the transcript is mostly spoken in",
    };

    public static string Instruction(this NotesLength length) => length switch
    {
        NotesLength.Short => "Keep the notes short: only the most important items, one short line each.",
        NotesLength.Detailed => "Write detailed notes: include every item that was said, with the context needed to understand it.",
        _ => string.Empty,
    };

    /// <summary>Resource key of the UI label of any notes enum value: <c>Notes_&lt;Type&gt;_&lt;raw&gt;</c>.</summary>
    public static string Key<T>(T value)
        where T : struct, Enum => "Notes_" + typeof(T).Name.Replace("Notes", string.Empty, StringComparison.Ordinal) + "_" + Raw(value);
}
