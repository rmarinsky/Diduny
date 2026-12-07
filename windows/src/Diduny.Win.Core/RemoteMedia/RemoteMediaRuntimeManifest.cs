using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Diduny.Win.Core.RemoteMedia;

/// <summary>One downloadable file: URL, SHA-256 (lower-case hex) and size in bytes (for the first-use note).</summary>
public sealed record RuntimeAsset
{
    [JsonPropertyName("url")]
    public required string Url { get; init; }

    [JsonPropertyName("sha256")]
    public required string Sha256 { get; init; }

    [JsonPropertyName("size")]
    public long? Size { get; init; }
}

public sealed record RuntimeLicense
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("url")]
    public required string Url { get; init; }

    [JsonPropertyName("sha256")]
    public required string Sha256 { get; init; }
}

public sealed record RuntimeComponent
{
    [JsonPropertyName("version")]
    public required string Version { get; init; }

    [JsonPropertyName("x64")]
    public required RuntimeAsset X64 { get; init; }

    [JsonPropertyName("arm64")]
    public required RuntimeAsset Arm64 { get; init; }

    [JsonPropertyName("licenses")]
    public IReadOnlyList<RuntimeLicense> Licenses { get; init; } = [];

    public RuntimeAsset For(bool arm64) => arm64 ? Arm64 : X64;
}

/// <summary>
/// <c>remote-media-runtime.json</c> (spec 14 section 7.3, Q93): the yt-dlp and QuickJS-NG builds the app may run. Read
/// from the repo's <c>gh-pages</c> branch; <see cref="Pin"/> is the compiled-in floor used when the manifest cannot be
/// read, and a manifest lower than the pin is ignored.
/// </summary>
public sealed record RemoteMediaRuntimeManifest
{
    public const int SupportedSchema = 1;

    /// <summary>Where CI publishes the manifest (gh-pages, <c>windows/remote-media-runtime.json</c>).</summary>
    public static readonly Uri DefaultUrl = new("https://rmarinsky.github.io/Diduny/windows/remote-media-runtime.json");

    [JsonPropertyName("schema")]
    public required int Schema { get; init; }

    [JsonPropertyName("ytdlp")]
    public required RuntimeComponent YtDlp { get; init; }

    [JsonPropertyName("qjs")]
    public required RuntimeComponent QuickJs { get; init; }

    /// <summary>The runtime folder name: <c>&lt;ytdlpVersion&gt;-qjs-&lt;qjsVersion&gt;</c>.</summary>
    [JsonIgnore]
    public string FolderName => YtDlp.Version + "-qjs-" + QuickJs.Version;

    /// <summary>
    /// The compiled-in pin: yt-dlp 2026.10.26 (the Mac pin) and QuickJS-NG 0.18.0. Hashes from the upstream release
    /// digests (yt-dlp also in its SHA2-256SUMS) and, for the licence files, the Mac build script. QuickJS-NG has no
    /// Windows arm64 build: arm64 runs the x64 exe under emulation (Q94).
    /// </summary>
    public static RemoteMediaRuntimeManifest Pin { get; } = new()
    {
        Schema = 1,
        YtDlp = new RuntimeComponent
        {
            Version = "2026.10.26",
            X64 = new RuntimeAsset
            {
                Url = "https://github.com/yt-dlp/yt-dlp/releases/download/2026.10.26/yt-dlp_win.zip",
                Sha256 = "fd51b212cf8380c7a52ee08c0d6be7f3c59b2f2c832eaf7b45acfae6eab57419",
                Size = 23885596,
            },
            Arm64 = new RuntimeAsset
            {
                Url = "https://github.com/yt-dlp/yt-dlp/releases/download/2026.10.26/yt-dlp_win_arm64.zip",
                Sha256 = "5eaa4c61f3c09189f3a551bf1855c13aad61fb865cc33f06012a6c2dbe287a45",
                Size = 23179217,
            },
            Licenses =
            [
                new RuntimeLicense { Name = "yt-dlp-LICENSE.txt", Url = "https://raw.githubusercontent.com/yt-dlp/yt-dlp/2026.10.26/LICENSE", Sha256 = "7e12e5df4bae12cb21581ba157ced20e1986a0508dd10d0e8a4ab9a4cf94e85c" },
                new RuntimeLicense { Name = "yt-dlp-THIRD-PARTY-LICENSES.txt", Url = "https://raw.githubusercontent.com/yt-dlp/yt-dlp/2026.10.26/THIRD_PARTY_LICENSES.txt", Sha256 = "472aefe951c7db35e1657c1d13fd337140511ed6f2b329205105ad441c5a02b7" },
            ],
        },
        QuickJs = new RuntimeComponent
        {
            Version = "0.18.0",
            X64 = new RuntimeAsset
            {
                Url = "https://github.com/quickjs-ng/quickjs/releases/download/v0.18.0/qjs-windows-x86_64.exe",
                Sha256 = "ff03398d74ea6e6bd3a8e58058f7003225abcac229d7d57775b7aaae812a49c7",
                Size = 1873152,
            },
            Arm64 = new RuntimeAsset
            {
                Url = "https://github.com/quickjs-ng/quickjs/releases/download/v0.18.0/qjs-windows-x86_64.exe",
                Sha256 = "ff03398d74ea6e6bd3a8e58058f7003225abcac229d7d57775b7aaae812a49c7",
                Size = 1873152,
            },
            Licenses =
            [
                new RuntimeLicense { Name = "qjs-LICENSE.txt", Url = "https://raw.githubusercontent.com/quickjs-ng/quickjs/v0.18.0/LICENSE", Sha256 = "96f73f9d2a16c21a36b418f06073be26e7d6d5e7c1bc99756b21a4f2c74ef171" },
            ],
        },
    };

    /// <summary>Parses a manifest; null when it is not valid JSON, has another schema or a field is missing.</summary>
    public static RemoteMediaRuntimeManifest? Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize(json, RuntimeManifestJsonContext.Default.RemoteMediaRuntimeManifest);
            return manifest is { Schema: SupportedSchema } && manifest.IsWellFormed() ? manifest : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, RuntimeManifestJsonContext.Default.RemoteMediaRuntimeManifest);

    /// <summary>Compares (yt-dlp version, QuickJS version) part by part as numbers.</summary>
    public int CompareVersion(RemoteMediaRuntimeManifest other)
    {
        var ytdlp = CompareVersions(YtDlp.Version, other.YtDlp.Version);
        return ytdlp != 0 ? ytdlp : CompareVersions(QuickJs.Version, other.QuickJs.Version);
    }

    /// <summary>The manifest to install: the read one when it is higher than the pin, else the pin.</summary>
    public static RemoteMediaRuntimeManifest Effective(RemoteMediaRuntimeManifest? read, RemoteMediaRuntimeManifest pin) =>
        read is not null && read.CompareVersion(pin) > 0 ? read : pin;

    public static int CompareVersions(string left, string right)
    {
        var a = left.TrimStart('v').Split('.');
        var b = right.TrimStart('v').Split('.');
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length && long.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : 0;
            var y = i < b.Length && long.TryParse(b[i], NumberStyles.None, CultureInfo.InvariantCulture, out var q) ? q : 0;
            if (x != y)
            {
                return x.CompareTo(y);
            }
        }

        return 0;
    }

    private bool IsWellFormed() =>
        IsVersion(YtDlp.Version) && IsVersion(QuickJs.Version)
        && new[] { YtDlp.X64, YtDlp.Arm64, QuickJs.X64, QuickJs.Arm64 }.All(a => IsHttps(a.Url) && IsSha256(a.Sha256))
        && YtDlp.Licenses.Concat(QuickJs.Licenses).All(l => IsHttps(l.Url) && IsSha256(l.Sha256) && IsSafeName(l.Name));

    private static bool IsVersion(string value) => value.Length is > 0 and < 32 && value.TrimStart('v').All(c => char.IsAsciiDigit(c) || c == '.');

    private static bool IsHttps(string value) => Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps;

    private static bool IsSha256(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigitLower);

    private static bool IsSafeName(string value) =>
        value.Length is > 0 and < 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && !value.StartsWith('.');
}

[JsonSerializable(typeof(RemoteMediaRuntimeManifest))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal sealed partial class RuntimeManifestJsonContext : JsonSerializerContext;
