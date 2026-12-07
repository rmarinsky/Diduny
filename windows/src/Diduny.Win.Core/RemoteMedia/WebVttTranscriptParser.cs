using System.Text.RegularExpressions;

namespace Diduny.Win.Core.RemoteMedia;

// Port of: WebVTTTranscriptParser (Diduny/Core/Services/RemoteMediaService.swift)
/// <summary>Caption text from a WebVTT file (spec 14 section 7.5): timing, cue numbers, notes, styles and tags out; repeated frames once.</summary>
public static partial class WebVttTranscriptParser
{
    public static string Parse(string value)
    {
        var result = new List<string>();
        foreach (var rawLine in value.Split(["\r\n", "\n", "\r", "\u2028", "\u2029", "\u0085"], StringSplitOptions.None))
        {
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0
                || trimmed == "WEBVTT"
                || trimmed.Contains("-->", StringComparison.Ordinal)
                || IsInteger(trimmed)
                || trimmed.StartsWith("NOTE", StringComparison.Ordinal)
                || trimmed.StartsWith("STYLE", StringComparison.Ordinal))
            {
                continue;
            }

            var decoded = Tags().Replace(trimmed, string.Empty)
                .Replace("&amp;", "&", StringComparison.Ordinal)
                .Replace("&lt;", "<", StringComparison.Ordinal)
                .Replace("&gt;", ">", StringComparison.Ordinal)
                .Trim();
            if (decoded.Length == 0 || (result.Count > 0 && result[^1] == decoded))
            {
                continue;
            }

            result.Add(decoded);
        }

        return string.Join('\n', result);
    }

    // Swift Int(String): optional sign, ASCII digits, fits in 64 bits.
    private static bool IsInteger(string value) =>
        long.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out _);

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();
}
