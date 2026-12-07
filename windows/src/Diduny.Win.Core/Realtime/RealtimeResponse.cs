using System.Globalization;
using System.Text.Json;

namespace Diduny.Win.Core.Realtime;

// Port of: RealtimeResponse (Diduny/Core/Models/RealtimeTranscription.swift)
/// <summary>A server frame with tokens, <c>finished</c> or an engine error. Keys are read leniently: snake or camel
/// case, and numbers, booleans or strings where the Mac decoder accepts them.</summary>
public sealed record RealtimeResponse(
    IReadOnlyList<RealtimeResponse.Token>? Tokens,
    bool? Finished,
    string? ErrorCode,
    string? ErrorMessage)
{
    /// <summary>Decodes a top-level JSON object. Throws <see cref="JsonException"/> for anything else.</summary>
    public static RealtimeResponse Decode(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Realtime frame is not an object");
        }

        var tokens = DecodeTokens(root, "tokens") ?? DecodeTokens(root, "words");
        return new RealtimeResponse(
            tokens,
            DecodeBool(root, "finished", "is_finished"),
            DecodeString(root, "error_code", "errorCode"),
            DecodeString(root, "error_message", "errorMessage", "message"));
    }

    private static List<Token>? DecodeTokens(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var result = new List<Token>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                // Swift decodes the whole array or nothing.
                return null;
            }

            result.Add(Token.Decode(item));
        }

        return result;
    }

    public sealed record Token(
        string Text,
        bool IsFinal,
        string? Speaker,
        int? StartMs,
        int? EndMs,
        string? Language,
        string? SourceLanguage,
        string? TranslationStatus)
    {
        public static Token Decode(JsonElement item) => new(
            // Keep token spacing exactly as sent: space and newline tokens are meaningful.
            DecodeRawString(item, "text", "token", "word") ?? string.Empty,
            DecodeBool(item, "is_final", "isFinal", "final") ?? false,
            DecodeString(item, "speaker", "speaker_id", "speaker_index"),
            DecodeInt(item, "start_ms", "startMs"),
            DecodeInt(item, "end_ms", "endMs"),
            DecodeString(item, "language"),
            DecodeString(item, "source_language", "sourceLanguage"),
            DecodeString(item, "translation_status", "translationStatus"));
    }

    internal static string? DecodeRawString(JsonElement obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!obj.TryGetProperty(key, out var value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }

            if (ScalarText(value) is { } text)
            {
                return text;
            }
        }

        return null;
    }

    internal static string? DecodeString(JsonElement obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!obj.TryGetProperty(key, out var value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                var trimmed = value.GetString()!.Trim();
                if (trimmed.Length > 0)
                {
                    return trimmed;
                }

                continue;
            }

            if (ScalarText(value) is { } text)
            {
                return text;
            }
        }

        return null;
    }

    internal static bool? DecodeBool(JsonElement obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!obj.TryGetProperty(key, out var value))
            {
                continue;
            }

            switch (value.ValueKind)
            {
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                case JsonValueKind.Number:
                    return value.GetDouble() != 0;
                case JsonValueKind.String:
                    switch (value.GetString()!.Trim().ToLowerInvariant())
                    {
                        case "1" or "true" or "t" or "yes" or "y" or "final":
                            return true;
                        case "0" or "false" or "f" or "no" or "n":
                            return false;
                    }

                    break;
            }
        }

        return null;
    }

    internal static int? DecodeInt(JsonElement obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!obj.TryGetProperty(key, out var value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.Number)
            {
                if (value.TryGetInt32(out var i))
                {
                    return i;
                }

                var d = value.GetDouble();
                if (double.IsFinite(d) && Math.Abs(d) < int.MaxValue)
                {
                    return (int)Math.Round(d, MidpointRounding.AwayFromZero);
                }
            }
            else if (value.ValueKind == JsonValueKind.String)
            {
                var trimmed = value.GetString()!.Trim();
                if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
                {
                    return i;
                }

                if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                    && double.IsFinite(d) && Math.Abs(d) < int.MaxValue)
                {
                    return (int)Math.Round(d, MidpointRounding.AwayFromZero);
                }
            }
        }

        return null;
    }

    /// <summary>Numbers and booleans as Swift's <c>String(Int)</c> / <c>String(Double)</c> / "true".</summary>
    private static string? ScalarText(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Number:
                if (value.TryGetInt64(out var l))
                {
                    return l.ToString(CultureInfo.InvariantCulture);
                }

                var d = value.GetDouble();
                if (!double.IsFinite(d))
                {
                    return null;
                }

                return Math.Round(d) == d && Math.Abs(d) < long.MaxValue
                    ? ((long)d).ToString(CultureInfo.InvariantCulture)
                    : d.ToString("R", CultureInfo.InvariantCulture);
            case JsonValueKind.True:
                return "true";
            case JsonValueKind.False:
                return "false";
            default:
                return null;
        }
    }
}
