using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Diduny.Win.Core.Agents;

// Port of: AgentCommandProtocol (Diduny/Core/Agents/AgentCommandProtocol.swift)
/// <summary>
/// Changes the <c>diduny</c> tool asks the app to make (spec 15 section 4). The app is the only writer of the library and
/// the notes: the tool drops a command file into <c>AgentCommands\</c>, the app applies it and writes the answer to
/// <c>AgentResults\&lt;id&gt;.json</c>. Shared by the app and the tool. Same files as the Mac.
/// </summary>
public static class AgentCommandProtocol
{
    public const string InboxFolder = "AgentCommands";
    public const string ResultsFolder = "AgentResults";
    public const string StatusFile = "agent_status.json";

    /// <summary>Mac <c>JSONEncoder</c> with <c>.iso8601</c> dates and <c>.prettyPrinted, .sortedKeys</c>.</summary>
    public static JsonSerializerOptions Json { get; } = CreateJson();

    public static byte[] Encode<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);

    /// <summary>Null when the bytes are not this type (Mac <c>try? decode</c>).</summary>
    public static T? Decode<T>(byte[] data)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(data, Json);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new IsoDate());
        options.Converters.Add(new UpperGuid());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private sealed class IsoDate : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            DateTimeOffset.Parse(reader.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime();

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }

    private sealed class UpperGuid : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => Guid.Parse(reader.GetString()!);

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("D").ToUpperInvariant());
    }
}

// Port of: AgentCommandProtocol.Command.Action
public enum AgentAction
{
    /// <summary>Appends a block marked "Added by Claude" to the recording's notes.</summary>
    AddToNotes,
    WriteNotes,
    AddTags,
    RemoveTags,
    SetProject,
    AddPeople,
    RemovePeople,
    Retranscribe,

    /// <summary>Adds one word to Vocabulary. <c>values</c> is the word. No recording.</summary>
    AddVocabularyWord,

    /// <summary>Adds one replacement. <c>values</c> is the typed text, then what it should become.</summary>
    AddReplacement,
}

// Port of: AgentCommandProtocol.Command
public sealed record AgentCommand
{
    [JsonPropertyName("id")] public Guid Id { get; init; } = Guid.NewGuid();

    [JsonPropertyName("action")] public required AgentAction Action { get; init; }

    /// <summary>Full recording id. Null for vocabulary changes, which are not about one recording.</summary>
    [JsonPropertyName("recordingID")] public Guid? RecordingId { get; init; }

    /// <summary>Note text, tags, people or the project name, by action.</summary>
    [JsonPropertyName("values")] public IReadOnlyList<string> Values { get; init; } = [];

    /// <summary>Whisper model for <c>retranscribe</c>; null uses the model chosen in Settings.</summary>
    [JsonPropertyName("model")] public string? Model { get; init; }

    [JsonPropertyName("createdAt")] public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Seconds since 1970 with fractions: commands sent within one second keep their order. Null in old files.</summary>
    [JsonPropertyName("order")] public double? Order { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    [JsonIgnore] public double SortKey => Order ?? CreatedAt.ToUnixTimeSeconds();
}

// Port of: AgentCommandProtocol.Result
public sealed record AgentResult(
    [property: JsonPropertyName("commandID")] Guid CommandId,
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("message")] string Message);

// Port of: AgentCommandProtocol.Status.Item
public sealed record AgentStatusItem
{
    [JsonPropertyName("recordingID")] public required Guid RecordingId { get; init; }

    [JsonPropertyName("title")] public required string Title { get; init; }

    /// <summary>transcription, translation or notes.</summary>
    [JsonPropertyName("kind")] public required string Kind { get; init; }

    /// <summary>onThisPC, cloud or notes (Mac onThisMac).</summary>
    [JsonPropertyName("lane")] public required string Lane { get; init; }

    [JsonPropertyName("stage")] public string? Stage { get; init; }

    [JsonPropertyName("percent")] public int? Percent { get; init; }
}

// Port of: AgentCommandProtocol.Status
/// <summary>What the app is doing, written whenever it changes, for <c>diduny status</c>.</summary>
public sealed record AgentStatus
{
    [JsonPropertyName("updatedAt")] public required DateTimeOffset UpdatedAt { get; init; }

    [JsonPropertyName("working")] public required IReadOnlyList<AgentStatusItem> Working { get; init; }

    [JsonPropertyName("queuedRecordings")] public required int QueuedRecordings { get; init; }

    [JsonPropertyName("queuedNotes")] public required int QueuedNotes { get; init; }
}
