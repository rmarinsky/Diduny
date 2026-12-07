using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Diduny.Win.Core.Notes;

// Port of: NotesDraft (Diduny/Core/Notes/NotesWriters.swift)
/// <summary>The fields every writer returns. Writers are asked for JSON with this schema, so the notes have no preamble.</summary>
public sealed record NotesDraft
{
    [JsonPropertyName("summary")] public required string Summary { get; init; }

    [JsonPropertyName("points")] public IReadOnlyList<string>? Points { get; init; }

    [JsonPropertyName("topics")] public IReadOnlyList<string>? Topics { get; init; }

    [JsonPropertyName("decisions")] public IReadOnlyList<DraftDecision>? Decisions { get; init; }

    [JsonPropertyName("actionItems")] public IReadOnlyList<DraftAction>? ActionItems { get; init; }

    [JsonPropertyName("openQuestions")] public IReadOnlyList<string>? OpenQuestions { get; init; }

    /// <summary>Strict schema: every property required, no extra properties.</summary>
    public static JsonObject Schema() => NotesJsonSchema.Object(new()
    {
        ["summary"] = NotesJsonSchema.String(),
        ["points"] = NotesJsonSchema.Array(NotesJsonSchema.String()),
        ["topics"] = NotesJsonSchema.Array(NotesJsonSchema.String()),
        ["decisions"] = NotesJsonSchema.Array(NotesJsonSchema.Object(new() { ["text"] = NotesJsonSchema.String(), ["time"] = NotesJsonSchema.String() })),
        ["actionItems"] = NotesJsonSchema.Array(NotesJsonSchema.Object(new()
        {
            ["owner"] = NotesJsonSchema.String(),
            ["task"] = NotesJsonSchema.String(),
            ["deadline"] = NotesJsonSchema.String(),
            ["time"] = NotesJsonSchema.String(),
        })),
        ["openQuestions"] = NotesJsonSchema.Array(NotesJsonSchema.String()),
    });

    public static NotesDraft Decode(string text) => NotesJsonSchema.Decode<NotesDraft>(text);
}

public sealed record DraftDecision
{
    [JsonPropertyName("text")] public required string Text { get; init; }

    [JsonPropertyName("time")] public string? Time { get; init; }
}

public sealed record DraftAction
{
    [JsonPropertyName("owner")] public string? Owner { get; init; }

    [JsonPropertyName("task")] public required string Task { get; init; }

    [JsonPropertyName("deadline")] public string? Deadline { get; init; }

    [JsonPropertyName("time")] public string? Time { get; init; }
}

// Port of: NotesCheckResult
/// <summary>The transcript check's answer: numbers of the items the transcript supports.</summary>
public sealed record NotesCheckResult
{
    [JsonPropertyName("supported")] public required IReadOnlyList<int> Supported { get; init; }

    public static JsonObject Schema() =>
        NotesJsonSchema.Object(new() { ["supported"] = NotesJsonSchema.Array(new JsonObject { ["type"] = "integer" }) });
}

// Port of: JSONSchema (Diduny/Core/Notes/NotesWriters.swift)
public static class NotesJsonSchema
{
    public static JsonObject String() => new() { ["type"] = "string" };

    public static JsonObject Array(JsonObject items) => new() { ["items"] = items, ["type"] = "array" };

    /// <summary>Keys sorted, as JSONSerialization .sortedKeys writes them.</summary>
    public static JsonObject Object(Dictionary<string, JsonObject> properties)
    {
        var props = new JsonObject();
        foreach (var key in properties.Keys.Order(StringComparer.Ordinal))
        {
            props[key] = properties[key];
        }

        var required = new JsonArray();
        foreach (var key in properties.Keys.Order(StringComparer.Ordinal))
        {
            required.Add(key);
        }

        return new JsonObject
        {
            ["additionalProperties"] = false,
            ["properties"] = props,
            ["required"] = required,
            ["type"] = "object",
        };
    }

    public static string Text(JsonObject schema) => schema.ToJsonString();

    /// <summary>Some models wrap the JSON in a code fence or add a line before it: the text from the first "{" to the last "}".</summary>
    public static T Decode<T>(string text)
    {
        var body = text.Trim();
        var open = body.IndexOf('{', StringComparison.Ordinal);
        var close = body.LastIndexOf('}');
        if (open >= 0 && close > open)
        {
            body = body[open..(close + 1)];
        }

        try
        {
            return JsonSerializer.Deserialize<T>(body) ?? throw new NotesException(NotesErrorKind.UnreadableAnswer);
        }
        catch (JsonException)
        {
            throw new NotesException(NotesErrorKind.UnreadableAnswer);
        }
    }
}

// Port of: NotesError (Diduny/Core/Notes/NotesWriters.swift). The UI text is the resource "Notes_Error_<kind>" with
// {0} = Detail. Logs write only the kind.
public enum NotesErrorKind
{
    NoWriter,
    NoTranscript,
    NotApproved,
    NotFound,

    /// <summary>A message the server sent (Detail).</summary>
    Server,

    /// <summary>A message the CLI printed (Detail).</summary>
    Tool,
    UnreadableAnswer,
    TimedOut,
    ChooseModel,
    InvalidAddress,

    /// <summary>"No answer from {0}." Detail = the host.</summary>
    NoAnswer,

    /// <summary>"The server answered with error {0}." Detail = the status code.</summary>
    ServerStatus,
    Declined,
    EnterApiKey,
    EnterModelName,
    TranscriptNotReady,

    /// <summary>Any other failure (a file write); Detail is the exception type.</summary>
    Unexpected,

    /// <summary>Q61: a CLI writer whose lockdown is not proven on Windows.</summary>
    NotAvailableOnWindows,
}

public sealed class NotesException(NotesErrorKind kind, string? detail = null) : Exception(kind.ToString())
{
    public NotesErrorKind Kind { get; } = kind;

    public string? Detail { get; } = detail;

    public string ResourceKey => "Notes_Error_" + NotesKinds.Raw(Kind);
}

// Port of: NotesWriter (Diduny/Core/Notes/NotesWriters.swift)
public interface INotesWriter
{
    NotesWriterKind Kind { get; }

    string DisplayName { get; }

    /// <summary>Whole transcripts fit when null; local models get the transcript in parts.</summary>
    int? PartCharacters { get; }

    /// <summary>The model's answer as JSON text that follows <paramref name="schema"/>.</summary>
    Task<string> CompleteAsync(string prompt, JsonObject schema, CancellationToken cancellationToken);
}

// Port of: LocalServerWriter
/// <summary>Ollama (<c>/api/chat</c>), or LM Studio and other OpenAI-compatible servers (<c>/v1/chat/completions</c>).</summary>
public sealed class LocalServerWriter(NotesWriterKind kind, string address, string model, NotesHttp http, string label) : INotesWriter
{
    public const int PartLimit = 24000;

    public NotesWriterKind Kind => kind;

    /// <param name="label">"Ollama", "LM Studio", or the localized "Local server".</param>
    public string DisplayName => $"{label}, {model}";

    public int? PartCharacters => PartLimit;

    public async Task<string> CompleteAsync(string prompt, JsonObject schema, CancellationToken cancellationToken)
    {
        if (model.Length == 0)
        {
            throw new NotesException(NotesErrorKind.ChooseModel);
        }

        if (kind == NotesWriterKind.Ollama)
        {
            var reply = await http.PostAsync(address + "/api/chat", new JsonObject
            {
                ["model"] = model,
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
                ["stream"] = false,
                ["format"] = schema.DeepClone(),
                ["options"] = new JsonObject { ["num_ctx"] = 16384, ["temperature"] = 0.2 },
            }, null, cancellationToken).ConfigureAwait(true);
            return (reply["message"] as JsonObject)?["content"]?.GetValueKind() == JsonValueKind.String
                ? reply["message"]!["content"]!.GetValue<string>()
                : throw new NotesException(NotesErrorKind.UnreadableAnswer);
        }

        return await OpenAIChat.CompleteAsync(http, address, null, model, prompt, schema, cancellationToken).ConfigureAwait(true);
    }

    public sealed record Model(string Name, long? Size = null);

    /// <summary>Models the server has that can write text (embedding models are left out).</summary>
    public static async Task<IReadOnlyList<Model>> ModelsAsync(NotesHttp http, NotesWriterKind kind, string address, CancellationToken cancellationToken)
    {
        List<Model> models;
        if (kind == NotesWriterKind.Ollama)
        {
            var reply = await http.GetAsync(address + "/api/tags", cancellationToken).ConfigureAwait(true);
            models = (reply["models"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(r => r["name"]?.GetValueKind() == JsonValueKind.String)
                .Select(r => new Model(r["name"]!.GetValue<string>(), r["size"]?.GetValueKind() == JsonValueKind.Number ? r["size"]!.GetValue<long>() : null))
                .ToList();
        }
        else
        {
            var reply = await http.GetAsync(address + "/v1/models", cancellationToken).ConfigureAwait(true);
            models = (reply["data"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(r => r["id"]?.GetValueKind() == JsonValueKind.String)
                .Select(r => new Model(r["id"]!.GetValue<string>()))
                .ToList();
        }

        return models.Where(m => !m.Name.Contains("embed", StringComparison.OrdinalIgnoreCase)).ToList();
    }
}

// Port of: OpenAIChat
public static class OpenAIChat
{
    public static async Task<string> CompleteAsync(NotesHttp http, string address, string? key, string model, string prompt, JsonObject schema, CancellationToken cancellationToken)
    {
        var reply = await http.PostAsync(address + "/v1/chat/completions", new JsonObject
        {
            ["model"] = model,
            ["temperature"] = 0.2,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "notes", ["strict"] = true, ["schema"] = schema.DeepClone() },
            },
        }, key is null ? null : new Dictionary<string, string> { ["Authorization"] = "Bearer " + key }, cancellationToken).ConfigureAwait(true);
        var content = ((reply["choices"] as JsonArray)?.FirstOrDefault() as JsonObject)?["message"]?["content"];
        return content?.GetValueKind() == JsonValueKind.String ? content.GetValue<string>() : throw new NotesException(NotesErrorKind.UnreadableAnswer);
    }
}

// Port of: APIKeyWriter. OPEN-QUESTION Q60: the user's own key calls the vendor directly (not through the proxy).
/// <summary>An API key the user entered: Anthropic Messages API (structured outputs), OpenAI, or another address.</summary>
public sealed class ApiKeyWriter(NotesApiProvider provider, string key, string model, string address, NotesHttp http, string providerLabel) : INotesWriter
{
    public const string AnthropicUrl = "https://api.anthropic.com/v1/messages";
    public const string OpenAIAddress = "https://api.openai.com";

    public NotesWriterKind Kind => NotesWriterKind.ApiKey;

    public string DisplayName => $"{providerLabel}, {model}";

    public int? PartCharacters => null;

    public async Task<string> CompleteAsync(string prompt, JsonObject schema, CancellationToken cancellationToken)
    {
        switch (provider)
        {
            case NotesApiProvider.Anthropic:
                // Current models reject a forced tool_choice, so the JSON comes from structured outputs.
                var reply = await http.PostAsync(AnthropicUrl, new JsonObject
                {
                    ["model"] = model,
                    ["max_tokens"] = 16000,
                    ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
                    ["output_config"] = new JsonObject { ["format"] = new JsonObject { ["type"] = "json_schema", ["schema"] = schema.DeepClone() } },
                }, new Dictionary<string, string> { ["x-api-key"] = key, ["anthropic-version"] = "2023-06-01" }, cancellationToken).ConfigureAwait(true);
                if (reply["stop_reason"]?.GetValueKind() == JsonValueKind.String && reply["stop_reason"]!.GetValue<string>() == "refusal")
                {
                    throw new NotesException(NotesErrorKind.Declined);
                }

                var text = (reply["content"] as JsonArray ?? []).OfType<JsonObject>()
                    .FirstOrDefault(b => b["type"]?.GetValueKind() == JsonValueKind.String && b["type"]!.GetValue<string>() == "text")?["text"];
                return text?.GetValueKind() == JsonValueKind.String ? text.GetValue<string>() : throw new NotesException(NotesErrorKind.UnreadableAnswer);
            case NotesApiProvider.OpenAI:
                return await OpenAIChat.CompleteAsync(http, OpenAIAddress, key, model, prompt, schema, cancellationToken).ConfigureAwait(true);
            default:
                return await OpenAIChat.CompleteAsync(http, address, key, model, prompt, schema, cancellationToken).ConfigureAwait(true);
        }
    }
}

// Port of: HTTPJSON. GET 5 s, POST 1,800 s.
public sealed class NotesHttp(HttpClient client)
{
    public static readonly TimeSpan GetTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan PostTimeout = TimeSpan.FromSeconds(1800);

    public Task<JsonObject> GetAsync(string url, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, url, null, null, GetTimeout, cancellationToken);

    public Task<JsonObject> PostAsync(string url, JsonObject body, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, url, body, headers, PostTimeout, cancellationToken);

    private async Task<JsonObject> SendAsync(HttpMethod method, string url, JsonObject? body, IReadOnlyDictionary<string, string>? headers, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new NotesException(NotesErrorKind.InvalidAddress);
        }

        using var request = new HttpRequestMessage(method, uri);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        HttpResponseMessage response;
        string text;
        try
        {
            response = await client.SendAsync(request, timeoutSource.Token).ConfigureAwait(true);
            text = await response.Content.ReadAsStringAsync(timeoutSource.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new NotesException(NotesErrorKind.TimedOut);
        }
        catch (HttpRequestException)
        {
            throw new NotesException(NotesErrorKind.NoAnswer, uri.Host);
        }

        using (response)
        {
            JsonObject json;
            try
            {
                json = JsonNode.Parse(text) as JsonObject ?? [];
            }
            catch (JsonException)
            {
                json = [];
            }

            var status = (int)response.StatusCode;
            if (status >= 400)
            {
                var error = json["error"];
                var message = error?.GetValueKind() == JsonValueKind.String
                    ? error.GetValue<string>()
                    : (error as JsonObject)?["message"]?.GetValueKind() == JsonValueKind.String ? error!["message"]!.GetValue<string>() : null;
                throw message is not null
                    ? new NotesException(NotesErrorKind.Server, message)
                    : new NotesException(NotesErrorKind.ServerStatus, status.ToString(CultureInfo.InvariantCulture));
            }

            return json;
        }
    }
}
