using Diduny.Win.Core.Typing;
using Diduny.Win.Native.Input;

namespace Diduny.Win.Native.Tests;

/// <summary>Real maps from ToUnicodeEx for the installed en-US and Ukrainian layouts (spec 02 section 6 "Convert").
/// Skipped when either layout is not installed.</summary>
public sealed class KeyboardLayoutsTests
{
    private static (string En, string Uk) InstalledPair()
    {
        var layouts = KeyboardLayouts.Ordered();
        Assert.NotEmpty(layouts);

        // The low word of an HKL is the language id: 0x0409 en-US, 0x0422 uk-UA.
        var en = layouts.FirstOrDefault(id => id.EndsWith("0409", StringComparison.Ordinal));
        var uk = layouts.FirstOrDefault(id => id.EndsWith("0422", StringComparison.Ordinal));
        if (en is null || uk is null)
        {
            Assert.Skip("en-US and uk-UA layouts are not both installed.");
        }

        return (en!, uk!);
    }

    [Fact]
    public void Real_maps_convert_ghbdsn_to_pryvit_and_back()
    {
        var (en, uk) = InstalledPair();
        var enMap = KeyboardLayouts.Map(en);
        var ukMap = KeyboardLayouts.Map(uk);

        Assert.Equal("привіт", CharacterMapper.Convert("ghbdsn", enMap, ukMap));
        Assert.Equal("ghbdsn", CharacterMapper.Convert("привіт", ukMap, enMap));
        Assert.Equal("hello", CharacterMapper.Convert("руддщ", ukMap, enMap));
        Assert.Equal("важливо", CharacterMapper.Convert("df;kbdj", enMap, ukMap));
        Assert.Equal("Привіт, світ", CharacterMapper.Convert("Ghbdsn? cdsn", enMap, ukMap));
    }

    [Fact]
    public void Source_layout_and_target_come_from_the_real_order()
    {
        var (en, uk) = InstalledPair();
        var order = KeyboardLayouts.Ordered();
        var result = LayoutConversion.Convert("ghbdsn", order, uk, KeyboardLayouts.Map);

        Assert.NotNull(result);
        Assert.Equal(en, result.SourceLayoutId);
        Assert.Equal(LayoutOrder.NextLayout(order, en, SwitchDirection.Forward), result.TargetLayoutId);
    }

    [Fact]
    public void Ids_round_trip_through_the_handle()
    {
        foreach (var id in KeyboardLayouts.Ordered())
        {
            Assert.Equal(id, KeyboardLayouts.Id(KeyboardLayouts.Handle(id)));
        }
    }
}
