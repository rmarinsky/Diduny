using System.Reflection;
using System.Security.Cryptography;

namespace Diduny.Win.Core.Typing.Papuga.Data;

/// <summary>
/// The PapugaKit data files embedded in Core (spec 13 section 4.2): the Mac files themselves, linked from
/// <c>Packages/PapugaKit/Sources/PapugaKit/Resources/</c>, so the bytes in the repo are the Mac bytes. A git checkout
/// with <c>core.autocrlf=true</c> gives CRLF in the working tree; readers split lines on LF and drop the CR, and
/// <see cref="Sha256Lf"/> hashes with LF endings so a check gives the same result on every checkout.
/// </summary>
public static class PapugaResources
{
    public const string FrequencyEnglish = "FrequencyWords.frequency_en.txt";
    public const string FrequencyUkrainian = "FrequencyWords.frequency_uk.txt";
    public const string FrequencyUkrainianSupplement = "FrequencyWords.frequency_uk_supplement.txt";
    public const string FrequencyNotice = "FrequencyWords.NOTICE.md";
    public const string ProtectedLexiconCore = "ProtectedLexicon.protected-lexicon-core.json";

    private const string Prefix = "Diduny.papuga.";

    private static readonly Assembly Assembly = typeof(PapugaResources).Assembly;

    /// <summary>Opens an embedded file by its name under <c>Diduny.papuga.</c>; null when it is not embedded.</summary>
    public static Stream? Open(string name) => Assembly.GetManifestResourceStream(Prefix + name);

    /// <summary>The UTF-8 text of an embedded file; null when it is not embedded.</summary>
    public static string? ReadText(string name)
    {
        using var stream = Open(name);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>SHA-256 (lowercase hex) of an embedded text file with CRLF turned into LF: the hash of the git blob
    /// content of a file committed with LF endings.</summary>
    public static string? Sha256Lf(string name)
    {
        if (ReadText(name) is not { } text)
        {
            return null;
        }

        var bytes = System.Text.Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n", StringComparison.Ordinal));
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
