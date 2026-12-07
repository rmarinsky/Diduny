using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: ReplacementHistoryEntry (Packages/PapugaKit/Sources/PapugaKit/Core/ReplacementHistoryEntry.swift)
/// <summary>
/// One line of <c>replacement-history.jsonl</c> (spec 13 section 15). Texts longer than 80 graphemes keep 79 and an
/// ellipsis, with the truncated flag set. <see cref="AppId"/>: the Mac <c>bundleID</c> key; on Windows the process
/// image name.
/// </summary>
public sealed record ReplacementHistoryEntry
{
    public const int MaxStoredCharCount = 80;

    public ReplacementHistoryEntry(
        ReplacementHistoryKind kind,
        string original,
        string converted,
        DateTimeOffset timestamp,
        string? sourceLayoutId = null,
        string? targetLayoutId = null,
        string? appId = null,
        bool? verificationSucceeded = null,
        Guid? id = null)
    {
        (Original, OriginalTruncated) = Truncated(original);
        (Converted, ConvertedTruncated) = Truncated(converted);
        Id = id ?? Guid.NewGuid();
        Timestamp = timestamp;
        Kind = kind;
        SourceLayoutId = sourceLayoutId;
        TargetLayoutId = targetLayoutId;
        AppId = appId;
        VerificationSucceeded = verificationSucceeded;
    }

    private ReplacementHistoryEntry(Guid id, DateTimeOffset timestamp, ReplacementHistoryKind kind, string original, string converted, bool originalTruncated, bool convertedTruncated)
    {
        Id = id;
        Timestamp = timestamp;
        Kind = kind;
        Original = original;
        Converted = converted;
        OriginalTruncated = originalTruncated;
        ConvertedTruncated = convertedTruncated;
    }

    public Guid Id { get; }

    public DateTimeOffset Timestamp { get; }

    public ReplacementHistoryKind Kind { get; }

    public string Original { get; }

    public string Converted { get; }

    public bool OriginalTruncated { get; }

    public bool ConvertedTruncated { get; }

    public string? SourceLayoutId { get; private init; }

    public string? TargetLayoutId { get; private init; }

    public string? AppId { get; private init; }

    /// <summary>Null for legacy records; false for copy-only or unverified insertion.</summary>
    public bool? VerificationSucceeded { get; private init; }

    public static (string Text, bool Truncated) Truncated(string text)
    {
        if (Graphemes.Count(text) <= MaxStoredCharCount)
        {
            return (text, false);
        }

        return (Graphemes.Prefix(text, Math.Max(0, MaxStoredCharCount - 1)) + "…", true);
    }

    // MARK: JSON (Mac JSONEncoder: .iso8601 dates, nil optionals omitted, UUID upper case, raw UTF-8, no escaped slashes)

    private static readonly JsonSerializerOptions WriteOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>One JSON line without the newline.</summary>
    public string ToJsonLine()
    {
        var item = new JsonObject
        {
            ["id"] = Id.ToString().ToUpperInvariant(),
            ["timestamp"] = Timestamp.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["kind"] = SwiftRawValue.Of(Kind),
            ["original"] = Original,
            ["converted"] = Converted,
            ["originalTruncated"] = OriginalTruncated,
            ["convertedTruncated"] = ConvertedTruncated,
        };
        if (SourceLayoutId is not null)
        {
            item["sourceLayoutID"] = SourceLayoutId;
        }

        if (TargetLayoutId is not null)
        {
            item["targetLayoutID"] = TargetLayoutId;
        }

        if (AppId is not null)
        {
            item["bundleID"] = AppId;
        }

        if (VerificationSucceeded is { } verified)
        {
            item["verificationSucceeded"] = verified;
        }

        return item.ToJsonString(WriteOptions);
    }

    /// <summary>Null when the line is not a valid entry (Mac: <c>try? decode</c> skips it).</summary>
    public static ReplacementHistoryEntry? FromJsonLine(string line)
    {
        try
        {
            if (JsonNode.Parse(line) is not JsonObject item
                || !Guid.TryParse(Text(item["id"]), out var id)
                || !DateTimeOffset.TryParse(Text(item["timestamp"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp)
                || SwiftRawValue.Parse<ReplacementHistoryKind>(Text(item["kind"])) is not { } kind
                || Text(item["original"]) is not { } original
                || Text(item["converted"]) is not { } converted
                || Flag(item["originalTruncated"]) is not { } originalTruncated
                || Flag(item["convertedTruncated"]) is not { } convertedTruncated)
            {
                return null;
            }

            return new ReplacementHistoryEntry(id, timestamp, kind, original, converted, originalTruncated, convertedTruncated)
            {
                SourceLayoutId = Text(item["sourceLayoutID"]),
                TargetLayoutId = Text(item["targetLayoutID"]),
                AppId = Text(item["bundleID"]),
                VerificationSucceeded = Flag(item["verificationSucceeded"]),
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool? Flag(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;
}

// Port of: ReplacementHistoryEntry.Kind (Packages/PapugaKit/Sources/PapugaKit/Core/ReplacementHistoryEntry.swift)
public enum ReplacementHistoryKind
{
    ManualSwitch,
    AutoFixApplied,
    AutoRuleApplied,
    AutoFixUndone,
}
