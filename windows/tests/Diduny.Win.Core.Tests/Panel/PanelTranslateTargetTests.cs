using Diduny.Win.Core.Net;
using Diduny.Win.Core.Panel;

namespace Diduny.Win.Core.Tests.Panel;

// Port of: EdgeCommandHomeTests "T2-TI-01 Translate into list" (DidunyTests/EdgeCommandHomeTests.swift). The A-Z
// order by localized name and the search field are the app layer's (no search on Windows, see the controller).
public sealed class PanelTranslateTargetTests
{
    [Fact]
    public void Translate_into_list_has_your_languages_then_the_rest()
    {
        var all = SupportedLanguage.CloudLanguageCodes;

        var groups = PanelTranslateTarget.MenuGroups(all, ["en", "uk", "pl"]);

        Assert.Equal(60, groups.Sum(g => g.Codes.Count));
        Assert.Equal(PanelTranslateTarget.YourLanguagesGroup, groups[0].Header);
        Assert.Equal(["en", "uk", "pl"], groups[0].Codes);
        Assert.Equal(PanelTranslateTarget.AllLanguagesGroup, groups[1].Header);
        Assert.Equal(all.Where(c => c is not ("en" or "uk" or "pl")), groups[1].Codes);
    }

    [Fact]
    public void Your_languages_outside_the_list_are_left_out()
    {
        var groups = PanelTranslateTarget.MenuGroups(SupportedLanguage.CloudLanguageCodes, ["mt", "uk"]);

        Assert.Equal(["uk"], groups[0].Codes);
    }

    [Fact]
    public void Short_lists_have_one_group_without_a_header()
    {
        var group = Assert.Single(PanelTranslateTarget.MenuGroups(["en", "uk"], ["uk"]));

        Assert.Null(group.Header);
        Assert.Equal(["en", "uk"], group.Codes);
    }

    [Theory]
    [InlineData("pl", "pl")]
    [InlineData("xx", "en")]
    [InlineData(null, "en")]
    public void Unknown_target_falls_back_to_english(string? code, string expected) =>
        Assert.Equal(expected, PanelTranslateTarget.Valid(code));
}
