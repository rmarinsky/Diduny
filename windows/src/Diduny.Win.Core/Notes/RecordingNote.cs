using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Notes;

// Port of: RecordingNote (Diduny/Core/Notes/RecordingNote.swift). JSON keys are the Mac Codable keys; dates are
// ISO-8601 without fractions (JSONEncoder .iso8601), UUIDs upper case as Foundation writes them.
/// <summary>
/// Notes written by a model from one recording's transcript. Stored apart from the recording (<c>notes.json</c>), so
/// deleting the notes leaves the recording alone.
/// </summary>
public sealed record RecordingNote
{
    [JsonPropertyName("id")] public required Guid Id { get; init; }

    [JsonPropertyName("recordingID")] public required Guid RecordingId { get; init; }

    [JsonPropertyName("createdAt")] public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Display name of the tool or model that wrote the notes, e.g. "Ollama, qwen3:8b".</summary>
    [JsonPropertyName("writer")] public required string Writer { get; init; }

    [JsonPropertyName("template")] public required NotesTemplate Template { get; init; }

    [JsonPropertyName("summary")] public required string Summary { get; init; }

    [JsonPropertyName("decisions")] public IReadOnlyList<NoteItem> Decisions { get; init; } = [];

    [JsonPropertyName("actionItems")] public IReadOnlyList<NoteActionItem> ActionItems { get; init; } = [];

    [JsonPropertyName("openQuestions")] public IReadOnlyList<string> OpenQuestions { get; init; } = [];

    /// <summary>Points of a voice note; empty for meetings.</summary>
    [JsonPropertyName("points")] public IReadOnlyList<string> Points { get; init; } = [];

    [JsonPropertyName("topics")] public IReadOnlyList<string>? Topics { get; init; }

    /// <summary>Items the transcript check did not find in the transcript, kept so the user can see them.</summary>
    [JsonPropertyName("removedItems")] public IReadOnlyList<string>? RemovedItems { get; init; }

    /// <summary>Names the model wrote that are not in the calendar event or the terms.</summary>
    [JsonPropertyName("unknownNames")] public IReadOnlyList<string>? UnknownNames { get; init; }

    /// <summary>Seconds the model took.</summary>
    [JsonPropertyName("seconds")] public int? Seconds { get; init; }

    /// <summary>Blocks an agent added at the user's request; kept when the notes are written again.</summary>
    [JsonPropertyName("additions")] public IReadOnlyList<NoteAddition>? Additions { get; init; }

    /// <summary><c>processedAt</c> of the transcript the notes were written from. Null on notes from older builds.</summary>
    [JsonPropertyName("transcriptProcessedAt")] public DateTimeOffset? TranscriptProcessedAt { get; init; }

    /// <summary>The recording's transcript was redone or edited after these notes were written.</summary>
    public bool IsStale(Recording recording) =>
        TranscriptProcessedAt is { } written && recording.ProcessedAt is { } processed
        && Math.Abs((processed - written).TotalSeconds) >= 1;

    /// <summary>
    /// The transcript a note was written from is no longer the recording's transcript. Dates are compared to the
    /// second: notes.json stores them without fractions.
    /// </summary>
    public static bool TranscriptChanged(Recording written, Recording? current)
    {
        if (current is null || !NotesService.IsReady(current))
        {
            return true;
        }

        if (current.TranscriptionText != written.TranscriptionText)
        {
            return true;
        }

        return (written.ProcessedAt, current.ProcessedAt) switch
        {
            (null, null) => false,
            ({ } old, { } now) => Math.Abs((now - old).TotalSeconds) >= 1,
            _ => true,
        };
    }

    /// <summary>The Mac Markdown layout (<c>RecordingNote.markdown</c>), without a title.</summary>
    /// <param name="text">Resource key to UI text.</param>
    /// <param name="date">Date and time as the Mac <c>.abbreviated, .shortened</c>.</param>
    public string Markdown(Func<string, string> text, Func<DateTimeOffset, string> date)
    {
        var lines = new List<string> { "## " + text("Notes_Section_summary"), Summary, string.Empty };
        void Section(string title, IEnumerable<string> rows)
        {
            var list = rows.ToList();
            if (list.Count == 0)
            {
                return;
            }

            lines.Add("## " + title);
            lines.AddRange(list.Select(r => "- " + r));
            lines.Add(string.Empty);
        }

        Section(text("Notes_Section_topics"), Topics ?? []);
        Section(text("Notes_Points"), Points);
        Section(text("Notes_Section_decisions"), Decisions.Select(d => d.Time.Length == 0 ? d.Text : $"{d.Text} [{d.Time}]"));
        Section(text("Notes_Section_actionItems"), ActionItems.Select(a => a.MarkdownLine(text)));
        Section(text("Notes_Section_openQuestions"), OpenQuestions);
        foreach (var addition in Additions ?? [])
        {
            lines.Add("## " + string.Format(CultureInfo.CurrentCulture, text("Notes_AddedBy"), addition.Author, date(addition.AddedAt)));
            lines.Add(addition.Text);
            lines.Add(string.Empty);
        }

        return string.Join("\n", lines).Trim();
    }

    /// <summary>Lowercased text the Notes page search reads.</summary>
    public string SearchableText =>
        string.Join('\0', new[] { Writer, Summary }
            .Concat(Points)
            .Concat(Topics ?? [])
            .Concat(Decisions.Select(d => d.Text))
            .Concat(OpenQuestions)
            .Concat(ActionItems.SelectMany(a => new[] { a.Owner, a.Task }))
            .Concat((Additions ?? []).Select(a => a.Text))).ToLowerInvariant();

    public bool Equals(RecordingNote? other) =>
        other is not null && Id == other.Id && RecordingId == other.RecordingId && CreatedAt == other.CreatedAt
        && Writer == other.Writer && Template == other.Template && Summary == other.Summary
        && Decisions.SequenceEqual(other.Decisions) && ActionItems.SequenceEqual(other.ActionItems)
        && OpenQuestions.SequenceEqual(other.OpenQuestions) && Points.SequenceEqual(other.Points)
        && (Topics ?? []).SequenceEqual(other.Topics ?? []) && Seconds == other.Seconds
        && TranscriptProcessedAt == other.TranscriptProcessedAt;

    public override int GetHashCode() => HashCode.Combine(Id, RecordingId, Summary);
}

// Port of: RecordingNote.Item
public sealed record NoteItem
{
    [JsonPropertyName("text")] public required string Text { get; init; }

    /// <summary><c>mm:ss</c> in the transcript where it was said; empty when unknown.</summary>
    [JsonPropertyName("time")] public string Time { get; init; } = string.Empty;
}

// Port of: RecordingNote.ActionItem
public sealed record NoteActionItem
{
    [JsonPropertyName("id")] public Guid Id { get; init; } = Guid.NewGuid();

    [JsonPropertyName("owner")] public string Owner { get; init; } = string.Empty;

    [JsonPropertyName("task")] public required string Task { get; init; }

    [JsonPropertyName("deadline")] public string Deadline { get; init; } = string.Empty;

    [JsonPropertyName("time")] public string Time { get; init; } = string.Empty;

    [JsonPropertyName("done")] public bool Done { get; init; }

    /// <summary>Port of: RecordingNote.ActionItem.markdownLine.</summary>
    public string MarkdownLine(Func<string, string> text)
    {
        var line = $"[{(Done ? "x" : " ")}] {(Owner.Length == 0 ? text("Notes_NoOwner") : Owner)}: {Task}";
        if (Deadline.Length > 0)
        {
            line += ", " + Deadline;
        }

        if (Time.Length > 0)
        {
            line += $" [{Time}]";
        }

        return line;
    }
}

// Port of: RecordingNote.Addition
public sealed record NoteAddition
{
    [JsonPropertyName("text")] public required string Text { get; init; }

    [JsonPropertyName("addedAt")] public required DateTimeOffset AddedAt { get; init; }

    /// <summary>"Claude", "Codex": who added it.</summary>
    [JsonPropertyName("author")] public required string Author { get; init; }

    [JsonPropertyName("commandID")] public Guid? CommandId { get; init; }
}

/// <summary>The notes.json format: the Mac JSONEncoder with <c>.iso8601</c> dates.</summary>
public static class NotesJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        options.Converters.Add(new IsoDateConverter());
        options.Converters.Add(new UpperGuidConverter());
        options.Converters.Add(new RawEnumConverter<NotesTemplate>());
        return options;
    }

    private sealed class IsoDateConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            DateTimeOffset.Parse(reader.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }

    private sealed class UpperGuidConverter : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => Guid.Parse(reader.GetString()!);

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("D").ToUpperInvariant());
    }

    private sealed class RawEnumConverter<T> : JsonConverter<T>
        where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            NotesKinds.Parse(reader.GetString(), default(T));

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(NotesKinds.Raw(value));
    }
}
