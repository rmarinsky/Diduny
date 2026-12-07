using System.Net;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Notes;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Notes;

/// <summary>A temp folder with a settings file; deleted on dispose.</summary>
internal sealed class NotesFolder : IDisposable
{
    public NotesFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "diduny-notes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
        Settings = SettingsStore.Load(System.IO.Path.Combine(Path, "settings.json"));
    }

    public string Path { get; }

    public SettingsStore Settings { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

internal static class NotesFixtures
{
    /// <summary>The English UI text of the keys the Markdown uses.</summary>
    public static string Text(string key) => key switch
    {
        "Notes_Section_summary" => "Summary",
        "Notes_Section_topics" => "Topics",
        "Notes_Points" => "Points",
        "Notes_Section_decisions" => "Decisions",
        "Notes_Section_actionItems" => "Action items",
        "Notes_Section_openQuestions" => "Open questions",
        "Notes_NoOwner" => "No owner",
        "Notes_AddedBy" => "Added by {0}, {1}",
        _ => key,
    };

    public static Recording Recording(
        string? text = "We agreed.",
        DateTimeOffset? processedAt = null,
        ProcessingStatus status = ProcessingStatus.Transcribed,
        DateTimeOffset? createdAt = null,
        RecordingType type = RecordingType.Meeting,
        double duration = 60,
        IReadOnlyList<TimedTranscriptSegment>? segments = null) => new()
        {
            Id = Guid.NewGuid(),
            CreatedAt = createdAt ?? DateTimeOffset.UtcNow,
            Type = type,
            AudioFileName = "a.flac",
            DurationSeconds = duration,
            FileSizeBytes = 10,
            Status = status,
            TranscriptionText = text,
            ProcessedAt = processedAt ?? DateTimeOffset.FromUnixTimeSeconds(1000),
            TranscriptSegments = segments,
        };

    public static RecordingNote Note(Guid? recordingId = null) => new()
    {
        Id = Guid.NewGuid(),
        RecordingId = recordingId ?? Guid.NewGuid(),
        CreatedAt = DateTimeOffset.UtcNow,
        Writer = "test",
        Template = NotesTemplate.Meeting,
        Summary = "S",
    };
}

internal sealed class FakeLibrary : INotesLibrary
{
    public List<Recording> Items { get; } = [];

    public IReadOnlyList<Recording> Recordings => Items;

    public bool HasLoaded { get; set; } = true;

    public bool LoadIsComplete { get; set; } = true;
}

internal sealed class MemorySecrets : ISecretStore
{
    private readonly Dictionary<string, string> values = [];

    public string? Read(string key) => values.GetValueOrDefault(key);

    public void Write(string key, string value) => values[key] = value;

    public void Delete(string key) => values.Remove(key);
}

/// <summary>Answers each request from a queue and keeps what was sent. Never reaches a network.</summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    public Queue<(HttpStatusCode Status, string Body)> Replies { get; } = new();

    public List<(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, JsonObject? Body)> Sent { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken)) as JsonObject;
        Sent.Add((request.Method, request.RequestUri!, request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value)), body));
        if (Replies.Count == 0)
        {
            throw new HttpRequestException("no reply");
        }

        var (status, text) = Replies.Dequeue();
        return new HttpResponseMessage(status) { Content = new StringContent(text) };
    }
}

/// <summary>A writer that returns answers in order and keeps the prompts.</summary>
internal sealed class FakeWriter(int? partCharacters, params string[] answers) : INotesWriter
{
    private readonly Queue<string> answers = new(answers);

    public List<string> Prompts { get; } = [];

    public NotesWriterKind Kind => NotesWriterKind.Ollama;

    public string DisplayName => "Fake, model";

    public int? PartCharacters => partCharacters;

    public Task<string> CompleteAsync(string prompt, JsonObject schema, CancellationToken cancellationToken)
    {
        Prompts.Add(prompt);
        return Task.FromResult(answers.Dequeue());
    }
}
