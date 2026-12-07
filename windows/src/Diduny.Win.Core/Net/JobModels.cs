using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings.Speakers;

namespace Diduny.Win.Core.Net;

// Port of: JobSubmission (Diduny/Core/Models/JobModels.swift)
/// <summary>The answer of <c>POST /api/v1/jobs</c>.</summary>
public sealed record JobSubmission(string JobId, string Status, string CreatedAt)
{
    /// <summary>Null when a required field is missing or the JSON is bad.</summary>
    public static JobSubmission? Parse(byte[] body)
    {
        var node = JobJson.TryParse(body) as JsonObject;
        return node is not null && JobJson.String(node, "jobId") is { } jobId && JobJson.String(node, "status") is { } status
            && JobJson.String(node, "createdAt") is { } createdAt
            ? new JobSubmission(jobId, status, createdAt)
            : null;
    }
}

// Port of: JobStatusResponse (Diduny/Core/Models/JobModels.swift)
/// <summary>
/// The answer of <c>GET /api/v1/jobs/{id}</c>. Deviation: a missing <c>createdAt</c> or <c>updatedAt</c> reads as an
/// empty string (the Mac decode fails and counts as an unanswered poll); a fractional <c>progress</c> is rounded.
/// </summary>
public sealed record JobStatusResponse
{
    public required string JobId { get; init; }

    public required string Status { get; init; }

    public int? Progress { get; init; }

    public string CreatedAt { get; init; } = string.Empty;

    public string UpdatedAt { get; init; } = string.Empty;

    public JobTranscriptionResult? Result { get; init; }

    public string? Error { get; init; }

    public static JobStatusResponse? Parse(byte[] body) => Parse(JobJson.TryParse(body));

    public static JobStatusResponse? Parse(string json) => Parse(JobJson.TryParse(json));

    public static JobStatusResponse? Parse(JsonNode? node)
    {
        if (node is not JsonObject json || JobJson.String(json, "jobId") is not { } jobId || JobJson.String(json, "status") is not { } status)
        {
            return null;
        }

        return new JobStatusResponse
        {
            JobId = jobId,
            Status = status,
            Progress = JobJson.Number(json["progress"]) is { } progress ? (int)Math.Round(progress, MidpointRounding.AwayFromZero) : null,
            CreatedAt = JobJson.String(json, "createdAt") ?? string.Empty,
            UpdatedAt = JobJson.String(json, "updatedAt") ?? string.Empty,
            Result = json["result"] is JsonObject result ? JobTranscriptionResult.Parse(result) : null,
            Error = JobJson.String(json, "error"),
        };
    }
}

// Port of: JobTranscriptionToken (Diduny/Core/Models/JobModels.swift). The same key aliases and number forms.
public sealed record JobTranscriptionToken(string Text, int? StartMs = null, int? EndMs = null, string? Speaker = null, string? Language = null, double? Confidence = null)
{
    public static JobTranscriptionToken Parse(JsonObject json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return new JobTranscriptionToken(
            JobJson.RawString(json, "text", "token", "word") ?? string.Empty,
            JobJson.Milliseconds(json, ["start_ms", "startMs"], ["start_seconds", "startSeconds", "start"]),
            JobJson.Milliseconds(json, ["end_ms", "endMs"], ["end_seconds", "endSeconds", "end"]),
            JobJson.TrimmedString(json, "speaker", "speaker_id", "speaker_index"),
            JobJson.TrimmedString(json, "language"),
            JobJson.FirstNumber(json, "confidence"));
    }
}

// Port of: JobTranscriptionResult and JobResult (Diduny/Core/Models/JobModels.swift). One type: JobResult only copies it.
public sealed record JobTranscriptionResult(
    string Text,
    IReadOnlyList<JobTranscriptionToken> Tokens,
    IReadOnlyList<JobTranscriptionToken>? ProviderSegments = null,
    bool InsertsSpacesBetweenTokens = false)
{
    /// <summary>
    /// <c>segments</c> with any start time are the provider's segments; the tokens are <c>tokens</c>, else <c>words</c>
    /// (spaces go between them), else the segments. The text is <c>text</c>, else <c>transcript</c>, else the tokens joined.
    /// </summary>
    public static JobTranscriptionResult Parse(JsonObject json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var segments = ParseTokens(json["segments"]);
        var providerSegments = segments is not null && segments.Any(t => t.StartMs is not null) ? segments : null;
        IReadOnlyList<JobTranscriptionToken> tokens;
        var insertsSpaces = false;
        if (ParseTokens(json["tokens"]) is { } fromTokens)
        {
            tokens = fromTokens;
        }
        else if (ParseTokens(json["words"]) is { } fromWords)
        {
            tokens = fromWords;
            insertsSpaces = true;
        }
        else
        {
            tokens = providerSegments ?? [];
        }

        var text = JobJson.TrimmedString(json, "text", "transcript") ?? string.Concat(tokens.Select(t => t.Text));
        return new JobTranscriptionResult(text, tokens, providerSegments, insertsSpaces);
    }

    public GeneratedTranscript ToGeneratedTranscript(bool preferSpeakerDiarization) =>
        GeneratedTranscript.From(Text, Tokens, ProviderSegments, InsertsSpacesBetweenTokens, preferSpeakerDiarization);

    private static List<JobTranscriptionToken>? ParseTokens(JsonNode? node) =>
        node is JsonArray array && array.All(n => n is JsonObject)
            ? [.. array.Select(n => JobTranscriptionToken.Parse((JsonObject)n!))]
            : null;
}

// Port of: GeneratedTranscript (Diduny/Core/Models/JobModels.swift)
public sealed record GeneratedTranscript(string Text, IReadOnlyList<TimedTranscriptSegment> Segments)
{
    public GeneratedTranscript(string text)
        : this(text, [])
    {
    }

    public static GeneratedTranscript From(
        string sourceText,
        IReadOnlyList<JobTranscriptionToken> tokens,
        IReadOnlyList<JobTranscriptionToken>? providerSegments,
        bool insertsSpacesBetweenTokens,
        bool preferSpeakerDiarization)
    {
        var text = preferSpeakerDiarization
            ? DiarizedTranscriptFormatter.Format(providerSegments ?? tokens, sourceText, insertsSpacesBetweenTokens)
            : sourceText;
        var segments = DiarizedTranscriptFormatter.TimedSegments(providerSegments ?? tokens, providerSegments is not null, insertsSpacesBetweenTokens);
        return new GeneratedTranscript(text, segments);
    }
}

// Port of: JobStatus (Diduny/Core/Models/JobModels.swift)
public enum JobStatus
{
    Queued,
    Uploading,
    Processing,
    Finalizing,
    Completed,
    Error,
}

// Port of: JobProgressUpdate (Diduny/Core/Models/JobModels.swift)
public sealed record JobProgressUpdate
{
    public JobProgressUpdate(JobStatus status, int? progressPercent = null)
    {
        Status = status;
        FractionCompleted = progressPercent is { } percent ? Math.Clamp(percent / 100.0, 0, 1) : null;
    }

    public JobStatus Status { get; }

    public double? FractionCompleted { get; }

    /// <summary>The raw value (<c>queued</c>, <c>processing</c>, ...) or null.</summary>
    public static JobStatus? ParseStatus(string? raw) => raw switch
    {
        "queued" => JobStatus.Queued,
        "uploading" => JobStatus.Uploading,
        "processing" => JobStatus.Processing,
        "finalizing" => JobStatus.Finalizing,
        "completed" => JobStatus.Completed,
        "error" => JobStatus.Error,
        _ => null,
    };
}

/// <summary>The lenient reads of the Swift <c>KeyedDecodingContainer</c> helpers in JobModels.swift.</summary>
internal static class JobJson
{
    public static JsonNode? TryParse(byte[] body)
    {
        try
        {
            return JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonNode? TryParse(string json)
    {
        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A string value as it is; null when missing or not a string.</summary>
    public static string? String(JsonObject json, string key) =>
        json[key] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    /// <summary>Swift <c>decodeRawStringIfPresent</c>: the first string as it is, or number as text.</summary>
    public static string? RawString(JsonObject json, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (String(json, key) is { } text)
            {
                return text;
            }

            if (NumberText(json[key]) is { } number)
            {
                return number;
            }
        }

        return null;
    }

    /// <summary>Swift <c>decodeStringIfPresent</c>: the first non-empty trimmed string, or number as text.</summary>
    public static string? TrimmedString(JsonObject json, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (String(json, key)?.Trim() is { Length: > 0 } trimmed)
            {
                return trimmed;
            }

            if (NumberText(json[key]) is { } number)
            {
                return number;
            }
        }

        return null;
    }

    public static int? Milliseconds(JsonObject json, string[] millisecondKeys, string[] secondKeys)
    {
        foreach (var key in millisecondKeys)
        {
            if (NumericValue(json[key]) is { } value)
            {
                return (int)Math.Round(value, MidpointRounding.AwayFromZero);
            }
        }

        foreach (var key in secondKeys)
        {
            if (NumericValue(json[key]) is { } value)
            {
                return (int)Math.Round(value * 1000, MidpointRounding.AwayFromZero);
            }
        }

        return null;
    }

    public static double? FirstNumber(JsonObject json, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (NumericValue(json[key]) is { } value)
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>A finite JSON number.</summary>
    public static double? Number(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number
            : null;

    /// <summary>A finite number, or a string that holds one.</summary>
    private static double? NumericValue(JsonNode? node)
    {
        if (Number(node) is { } number)
        {
            return number;
        }

        return node is JsonValue value && value.GetValueKind() == JsonValueKind.String
            && double.TryParse(value.GetValue<string>().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)
            ? parsed
            : null;
    }

    private static string? NumberText(JsonNode? node) => Number(node) is { } number
        ? Math.Round(number) == number && Math.Abs(number) < long.MaxValue
            ? ((long)number).ToString(CultureInfo.InvariantCulture)
            : number.ToString("R", CultureInfo.InvariantCulture)
        : null;
}
