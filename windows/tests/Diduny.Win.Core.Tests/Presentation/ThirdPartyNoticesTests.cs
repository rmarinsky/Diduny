using Diduny.Win.Core.Presentation;

namespace Diduny.Win.Core.Tests.Presentation;

/// <summary>About's licence lines (spec 14 section 15.3).</summary>
public sealed class ThirdPartyNoticesTests
{
    [Fact]
    public void P9_components_are_listed_with_their_licences()
    {
        var byName = ThirdPartyNotices.All.ToDictionary(n => n.Name, n => n.Licence);
        Assert.Equal("MIT", byName["NVorbis"]);
        Assert.Equal("BSD-3-Clause", byName["Concentus"]);
        Assert.Equal("MIT", byName["Concentus.Oggfile"]);
        Assert.Equal("Unlicense", byName["yt-dlp"]);
        Assert.Equal("MIT", byName["QuickJS-NG"]);
        Assert.NotNull(ThirdPartyNotices.All.Single(n => n.Name == "yt-dlp").ExtraLicenceUrl);
        Assert.All(ThirdPartyNotices.All, n =>
        {
            Assert.StartsWith("https://", n.ProjectUrl, StringComparison.Ordinal);
            Assert.StartsWith("https://", n.LicenceUrl, StringComparison.Ordinal);
            Assert.StartsWith("About_Licence", n.PurposeKey, StringComparison.Ordinal);
        });
    }
}
