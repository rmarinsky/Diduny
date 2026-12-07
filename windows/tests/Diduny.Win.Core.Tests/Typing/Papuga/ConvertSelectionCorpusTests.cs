using System.Text.Json.Nodes;
using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Core.Typing;
using Diduny.Win.Core.Typing.Papuga.Data;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

/// <summary>
/// Spec 13 section 1.4: <c>shared/papuga/convert-selection.json</c> (266 cases) through the P2 Convert
/// (<see cref="LayoutConversion"/>) with the installed layouts [00000409, 00020422] and the current layout = the case's
/// source. Maps: S1's layout snapshots <c>shared/papuga/layouts/*.json</c> (the real Windows layouts).
/// </summary>
public sealed class ConvertSelectionCorpusTests
{
    private static readonly string[] Installed = [PapugaTestLayouts.EnId, PapugaTestLayouts.UkId];

    private static readonly Lazy<IReadOnlyList<(string Id, string Selection, string Source, string Expected, string ExpectedLayout)>> Cases = new(() =>
    {
        var root = JsonNode.Parse(File.ReadAllText(SharedFiles.Path("papuga", "convert-selection.json")))!;
        return [.. root["cases"]!.AsArray().Select(n => (
            (string)n!["id"]!, (string)n["selection"]!, (string)n["sourceLayout"]!, (string)n["expectedText"]!, (string)n["expectedLayout"]!))];
    });

    public static TheoryData<string> CaseIds => [.. Cases.Value.Select(c => c.Id)];

    private static readonly Lazy<IReadOnlyDictionary<string, KeyboardLayoutMap>> Maps = new(() => Installed.ToDictionary(
        id => id,
        id => LayoutSnapshot.Load(File.ReadAllText(SharedFiles.Path("papuga", "layouts", id + ".json"))).Map,
        StringComparer.Ordinal));

    private static LayoutConversionResult? Convert(string text, string current) =>
        LayoutConversion.Convert(text, Installed, current, id => Maps.Value.GetValueOrDefault(id));

    [Fact]
    public void Fixture_has_266_cases() => Assert.Equal(266, Cases.Value.Count);

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void Convert_matches_the_fixture_and_twice_returns_the_selection(string id)
    {
        var tc = Cases.Value.First(c => c.Id == id);
        var result = Convert(tc.Selection, tc.Source);
        Assert.NotNull(result);
        Assert.Equal(tc.Source, result.SourceLayoutId);
        Assert.Equal(tc.ExpectedLayout, result.TargetLayoutId);
        Assert.Equal(tc.Expected, result.Converted);

        var back = Convert(result.Converted, result.TargetLayoutId);
        Assert.NotNull(back);
        Assert.Equal(tc.Selection, back.Converted);
    }
}
