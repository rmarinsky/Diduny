namespace Diduny.Win.Core.Presentation;

/// <summary>One open-source component in About › licences: what it does (a resource key), its name and licence, with links.</summary>
/// <param name="ExtraLicenceUrl">A second licence text (yt-dlp's third-party licences); null for none.</param>
public sealed record ThirdPartyNotice(string PurposeKey, string Name, string ProjectUrl, string Licence, string LicenceUrl, string? ExtraLicenceUrl = null);

/// <summary>
/// The licences About lists (spec 14 section 15.3), in the form of the Mac credit line
/// ("Word frequency lists: FrequencyWords by Hermit Dave, CC BY-SA 4.0", AboutSettingsView): purpose, name, licence.
/// P9: the Ogg readers ship in the app; yt-dlp and QuickJS-NG are downloaded on the first YouTube use with their licence
/// files (the manifest's <c>licenses</c>).
/// </summary>
public static class ThirdPartyNotices
{
    public static readonly IReadOnlyList<ThirdPartyNotice> All =
    [
        new("About_LicenceOggVorbis", "NVorbis", "https://github.com/NVorbis/NVorbis", "MIT", "https://opensource.org/license/mit"),
        new("About_LicenceOpus", "Concentus", "https://github.com/lostromb/concentus", "BSD-3-Clause", "https://opensource.org/license/bsd-3-clause"),
        new("About_LicenceOggOpus", "Concentus.Oggfile", "https://github.com/lostromb/concentus.oggfile", "MIT", "https://opensource.org/license/mit"),
        new(
            "About_LicenceYtDlp",
            "yt-dlp",
            "https://github.com/yt-dlp/yt-dlp",
            "Unlicense",
            "https://github.com/yt-dlp/yt-dlp/blob/master/LICENSE",
            "https://github.com/yt-dlp/yt-dlp/blob/master/THIRD_PARTY_LICENSES.txt"),
        new("About_LicenceQuickJs", "QuickJS-NG", "https://github.com/quickjs-ng/quickjs", "MIT", "https://github.com/quickjs-ng/quickjs/blob/master/LICENSE"),
    ];
}
