using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Library;

/// <summary>
/// JSON rules of the library files (spec 08 section 3): ISO 8601 UTC dates without fractional seconds, uppercase
/// UUIDs, null fields left out, unknown keys ignored, enums as the Swift raw strings, a missing required key fails.
/// </summary>
public static class LibraryJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            IgnoreReadOnlyProperties = true,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
            WriteIndented = false,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { SwiftAcronymNames } },
        };

        // P9 batches (spec 14 section 1.2): Swift enums without a raw type. Before the string enum converter.
        options.Converters.Add(new SwiftCaseEnumConverter<BatchItemStatus>(BatchItemStatus.Failed));
        options.Converters.Add(new SwiftCaseEnumConverter<RemoteArtifactWork>(RemoteArtifactWork.All));
        options.Converters.Add(new AbsoluteUriConverter());
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new UppercaseGuidConverter());
        options.Converters.Add(new Iso8601SecondsConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>
    /// P9 batch types keep the Mac key names (spec 14 section 1.1): a camel-case name that ends in <c>Id</c>,
    /// <c>Ids</c> or <c>Url</c> is written <c>ID</c>, <c>IDs</c>, <c>URL</c> (<c>recordingIDs</c>, <c>sourceURL</c>).
    /// </summary>
    private static void SwiftAcronymNames(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object || info.Type.Namespace != typeof(TranscriptionBatch).Namespace)
        {
            return;
        }

        foreach (var property in info.Properties)
        {
            property.Name = SwiftAcronymName(property.Name);

            // Swift decodeIfPresent: an optional positional value may be absent (ImportedMediaIdentity.fileSizeBytes).
            if (property.AssociatedParameter is not null && (Nullable.GetUnderlyingType(property.PropertyType) is not null || property.IsSetNullable))
            {
                property.IsRequired = false;
            }
        }
    }

    internal static string SwiftAcronymName(string name)
    {
        foreach (var (suffix, swift) in (ReadOnlySpan<(string, string)>)[("Ids", "IDs"), ("Id", "ID"), ("Url", "URL")])
        {
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal))
            {
                return string.Concat(name.AsSpan(0, name.Length - suffix.Length), swift);
            }
        }

        return name;
    }

    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    public static T? Deserialize<T>(byte[] data) => JsonSerializer.Deserialize<T>(data, Options);

    /// <summary>Formats a date as the library stores it: <c>2026-12-03T09:41:07Z</c>.</summary>
    public static string FormatDate(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Absolute URLs as strings, as Swift <c>URL</c> writes them (<c>file:///C:/a%20b.m4a</c>).</summary>
    private sealed class AbsoluteUriConverter : JsonConverter<Uri>
    {
        public override Uri Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            Uri.TryCreate(reader.GetString(), UriKind.Absolute, out var uri) ? uri : throw new JsonException("Invalid URL");

        public override void Write(Utf8JsonWriter writer, Uri value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.IsAbsoluteUri ? value.AbsoluteUri : value.OriginalString);
    }

    private sealed class UppercaseGuidConverter : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            Guid.TryParse(reader.GetString(), out var id) ? id : throw new JsonException("Invalid UUID");

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("D").ToUpperInvariant());
    }

    private sealed class Iso8601SecondsConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            // Swift's .iso8601 decoder rejects fractional seconds; Windows reads them too, and writes none.
            var text = reader.GetString();
            return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value)
                ? value.ToUniversalTime()
                : throw new JsonException("Invalid ISO 8601 date");
        }

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(FormatDate(value));
    }
}

// Port of: Swift synthesized Codable of an enum without a raw type (SE-0295), spec 14 section 1.2.
/// <summary>
/// A case without a payload is an object with one empty member: <c>{"queued":{}}</c>. Reading also accepts a bare
/// string. An unknown case reads as <c>fallback</c>, so an item from a newer build never drops its batch.
/// </summary>
public sealed class SwiftCaseEnumConverter<T>(T fallback) : JsonConverter<T>
    where T : struct, Enum
{
    private static readonly Dictionary<string, T> ByName =
        Enum.GetValues<T>().ToDictionary(v => JsonNamingPolicy.CamelCase.ConvertName(v.ToString()), v => v, StringComparer.Ordinal);

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return ByName.TryGetValue(reader.GetString() ?? string.Empty, out var named) ? named : fallback;
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("Expected a Swift enum case");
        }

        T? value = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString() ?? string.Empty;
            reader.Read();
            reader.Skip();
            value ??= ByName.TryGetValue(name, out var found) ? found : fallback;
        }

        return value ?? fallback;
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteStartObject(JsonNamingPolicy.CamelCase.ConvertName(value.ToString()));
        writer.WriteEndObject();
        writer.WriteEndObject();
    }
}

/// <summary>Atomic JSON writes (spec 08 section 2): a temp file in the same folder, flushed to disk, then replace.</summary>
public static class AtomicFile
{
    public static void WriteAllBytes(string path, byte[] data)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tmp = Path.Combine(directory ?? string.Empty, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    /// <summary>Writes JSON atomically; false (logged without the path) when the write failed.</summary>
    public static bool TryWriteJson<T>(string path, T value, string what)
    {
        try
        {
            WriteAllBytes(path, LibraryJson.Serialize(value));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.App.Error($"Failed to save {Log.Public(what)}: {Log.Error(ex)}");
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Files and folders, for paths that can be either (an in-progress folder is staged like a file).</summary>
internal static class FsItem
{
    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    public static void Move(string from, string to)
    {
        if (Directory.Exists(from))
        {
            Directory.Move(from, to);
        }
        else
        {
            File.Move(from, to, overwrite: false);
        }
    }

    public static void Remove(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
        else
        {
            File.Delete(path);
        }
    }

    public static bool IsIoError(Exception ex) => ex is IOException or UnauthorizedAccessException or NotSupportedException;

    public static StringComparison PathComparison => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public static StringComparer PathComparer => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
}
