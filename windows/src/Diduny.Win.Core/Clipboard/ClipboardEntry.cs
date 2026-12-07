using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Diduny.Win.Core.Clipboard;

// Port of: ClipboardEntry.Kind (Diduny/Features/Clipboard/ClipboardEntry.swift)
public enum ClipboardEntryKind
{
    /// <summary>Text copied in an app.</summary>
    Text,

    /// <summary>An image copied in an app, or a screenshot.</summary>
    Image,

    /// <summary>Text that Diduny itself delivered.</summary>
    Diduny,

    /// <summary>Files copied in Explorer or another app. Only their paths are kept, never their content.</summary>
    Files,
}

// Port of: ClipboardEntry.Origin
/// <summary>What Diduny did with the text of a <see cref="ClipboardEntryKind.Diduny"/> entry.</summary>
public enum ClipboardEntryOrigin
{
    Dictated,
    Translated,
}

// Port of: ClipboardEntry (Diduny/Features/Clipboard/ClipboardEntry.swift). Spec 10 section 15.2.
/// <summary>
/// One line of <c>index.jsonl</c>, in the Mac shape: camelCase keys in sorted order, the id as an uppercase UUID, dates
/// as ISO-8601 without fractions, missing values left out. Image bytes are never here; <see cref="ImageFile"/> and
/// <see cref="ThumbnailFile"/> name files in the store's <c>Images</c> folder.
/// </summary>
public sealed record ClipboardEntry
{
    /// <summary>The foreground app at capture time; for a Diduny entry, the app that received the paste.</summary>
    [JsonPropertyName("appName")]
    public string? AppName { get; init; }

    /// <summary>Windows: the process image name ("chrome.exe"), so the file shape stays the Mac one.</summary>
    [JsonPropertyName("bundleID")]
    public string? BundleId { get; init; }

    [JsonPropertyName("date")]
    [JsonConverter(typeof(IsoSecondsDateConverter))]
    public required DateTimeOffset Date { get; init; }

    /// <summary>Absolute paths of a files entry, in copy order.</summary>
    [JsonPropertyName("filePaths")]
    public IReadOnlyList<string>? FilePaths { get; init; }

    [JsonPropertyName("id")]
    [JsonConverter(typeof(UpperGuidConverter))]
    public required Guid Id { get; init; }

    /// <summary>Size of the image file, for the size cap.</summary>
    [JsonPropertyName("imageBytes")]
    public long? ImageBytes { get; init; }

    [JsonPropertyName("imageFile")]
    public string? ImageFile { get; init; }

    [JsonPropertyName("kind")]
    public required ClipboardEntryKind Kind { get; init; }

    [JsonPropertyName("origin")]
    public ClipboardEntryOrigin? Origin { get; init; }

    [JsonPropertyName("pixelHeight")]
    public int? PixelHeight { get; init; }

    [JsonPropertyName("pixelWidth")]
    public int? PixelWidth { get; init; }

    /// <summary>Hex SHA-256 of the copied text, image data or file paths; finds a repeated copy.</summary>
    [JsonPropertyName("signature")]
    public required string Signature { get; init; }

    /// <summary>The full plain text, up to <see cref="ClipboardHistoryStore.TextCharacterCap"/> characters.</summary>
    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("thumbnailFile")]
    public string? ThumbnailFile { get; init; }

    [JsonIgnore]
    public IReadOnlyList<string> FileNames => (FilePaths ?? []).Select(p => Path.GetFileName(p.TrimEnd('\\', '/'))).ToList();

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public string ToJsonLine() => JsonSerializer.Serialize(this, JsonOptions);

    public static ClipboardEntry? FromJsonLine(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<ClipboardEntry>(line, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Swift <c>JSONEncoder.dateEncodingStrategy = .iso8601</c>: "2027-01-15T08:00:00Z". Swift cannot read fractions.</summary>
    private sealed class IsoSecondsDateConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            DateTimeOffset.Parse(reader.GetString() ?? throw new JsonException(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }

    /// <summary>Swift encodes a UUID in capitals.</summary>
    private sealed class UpperGuidConverter : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            Guid.Parse(reader.GetString() ?? throw new JsonException());

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("D").ToUpperInvariant());
    }
}

// Port of: ClipboardSourceApp (Diduny/Features/Clipboard/ClipboardEntry.swift)
/// <summary>The foreground app when something was copied or pasted. <see cref="BundleId"/> is the process image name.</summary>
public sealed record ClipboardSourceApp(string? Name, string? BundleId)
{
    public static readonly ClipboardSourceApp Unknown = new(null, null);
}

/// <summary>An image read from the clipboard, already encoded by the platform: the PNG, its JPEG thumbnail and its size.</summary>
public sealed record ClipboardImage(byte[] Png, byte[]? ThumbnailJpeg, int PixelWidth, int PixelHeight);
