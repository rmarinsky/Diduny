using Diduny.Win.Core.Typing;

namespace Diduny.Win.Core.Tests.Typing;

// Port of: TextSwitchSourceLayoutTests (Packages/PapugaKit/Tests/PapugaKitTests/TextSwitchSourceLayoutTests.swift)
public sealed class TextSwitchSourceLayoutTests
{
    private static string Source(string text, string system) =>
        TextSwitchSourceLayout.SourceLayout(text, ["en", "uk"], system, (character, id) =>
        {
            var isCyrillic = character.EnumerateRunes().Any(r => r.Value is >= 0x0400 and <= 0x04FF);
            return id == "uk" ? isCyrillic : character.All(char.IsAscii);
        });

    [Fact]
    public void Text_decides_the_source_layout_not_the_system()
    {
        // Latin gibberish selected while the keyboard already sits on Ukrainian.
        Assert.Equal("en", Source("htfkspedfnb", system: "uk"));
        Assert.Equal("uk", Source("руддщ", system: "en"));
        // Mostly-Latin selection with one already-correct Cyrillic word.
        Assert.Equal("en", Source("kjrfkmyj pfgecnb z d;t дома", system: "uk"));
    }

    [Fact]
    public void System_layout_wins_when_text_agrees_or_says_nothing()
    {
        Assert.Equal("en", Source("ghbdsn", system: "en"));
        Assert.Equal("uk", Source("123 ?!", system: "uk"));
        Assert.Equal("uk", Source("ab вг", system: "uk"));
    }
}

// Port of: CharacterMapperTests (Packages/PapugaKit/Tests/PapugaKitTests/CharacterMapperTests.swift), on fake en-US and
// uk-UA maps instead of the Mac layouts. Not ported: the BufferedToken.core half of
// test_fullAndCoreMappingsSupportPunctuationInterpretation (the token buffer is the P8 Papuga engine).
public sealed class CharacterMapperTests
{
    private static string EnToUk(string text) => CharacterMapper.Convert(text, FakeLayouts.EnUs, FakeLayouts.UkUa);

    [Fact]
    public void Dead_key_sequence_converts_to_a_complete_accented_character()
    {
        Assert.Equal("é", CharacterMapper.Convert("'e", FakeLayouts.EnUs, FakeLayouts.UsInternational));
        Assert.Equal("'e", CharacterMapper.Convert("é", FakeLayouts.UsInternational, FakeLayouts.EnUs));
    }

    [Fact]
    public void A_pending_dead_key_before_an_unmapped_character_types_its_accent()
    {
        Assert.Equal("'€", CharacterMapper.Convert("'€", FakeLayouts.EnUs, FakeLayouts.UsInternational));
        Assert.Equal("'", CharacterMapper.Convert("'", FakeLayouts.EnUs, FakeLayouts.UsInternational));
    }

    [Theory]
    [InlineData(".hsq", "юрій")]
    [InlineData(",ed", "був")]
    [InlineData("nb", "ти")]
    [InlineData("nen", "тут")]
    [InlineData(",ed nb nen", "був ти тут")]
    [InlineData("df;kbdj", "важливо")] // ';' is the key of 'ж': the word must not split at it.
    [InlineData("nfrj;", "також")]
    [InlineData("ghbdsn,", "привітб")]
    [InlineData("ghbdsn", "привіт")]
    [InlineData("Ghbdsn", "Привіт")]
    public void En_text_maps_to_Ukrainian(string text, string expected) => Assert.Equal(expected, EnToUk(text));

    [Fact]
    public void Ukrainian_text_maps_back_to_English()
    {
        Assert.Equal("hello", CharacterMapper.Convert("руддщ", FakeLayouts.UkUa, FakeLayouts.EnUs));
        Assert.Equal("ghbdsn", CharacterMapper.Convert("привіт", FakeLayouts.UkUa, FakeLayouts.EnUs));
    }

    [Fact]
    public void Round_trip_preserves_text()
    {
        var toUk = EnToUk("hello");
        Assert.Equal("hello", CharacterMapper.Convert(toUk, FakeLayouts.UkUa, FakeLayouts.EnUs));
    }

    [Fact]
    public void Same_layout_leaves_text_unchanged() =>
        Assert.Equal("hello", CharacterMapper.Convert("hello", FakeLayouts.EnUs, FakeLayouts.EnUs));

    [Fact]
    public void Unmappable_characters_pass_through() => Assert.Contains("€5", EnToUk("abc €5"), StringComparison.Ordinal);
}

public sealed class LayoutOrderTests
{
    [Fact]
    public void Next_layout_wraps_forward_and_backward()
    {
        string[] order = ["en", "uk", "pl"];
        Assert.Equal("uk", LayoutOrder.NextLayout(order, "en", SwitchDirection.Forward));
        Assert.Equal("en", LayoutOrder.NextLayout(order, "pl", SwitchDirection.Forward));
        Assert.Equal("pl", LayoutOrder.NextLayout(order, "en", SwitchDirection.Backward));
    }

    [Fact]
    public void No_next_layout_with_one_layout_or_an_unknown_current()
    {
        Assert.Null(LayoutOrder.NextLayout(["en"], "en", SwitchDirection.Forward));
        Assert.Null(LayoutOrder.NextLayout(["en", "uk"], "de", SwitchDirection.Forward));
    }
}

public sealed class LayoutConversionTests
{
    private static LayoutConversionResult? Convert(string text, string current) =>
        LayoutConversion.Convert(text, ["en", "uk"], current, id => FakeLayouts.ById.GetValueOrDefault(id));

    [Fact]
    public void Latin_gibberish_becomes_Ukrainian_even_when_the_keyboard_is_already_on_Ukrainian()
    {
        // The first Ctrl+Shift tap may already have switched the layout (DECISIONS v4).
        foreach (var current in new[] { "en", "uk" })
        {
            var result = Convert("ghbdsn", current);
            Assert.Equal(new LayoutConversionResult("ghbdsn", "привіт", "en", "uk"), result);
        }
    }

    [Fact]
    public void Cyrillic_gibberish_becomes_English() =>
        Assert.Equal(new LayoutConversionResult("руддщ", "hello", "uk", "en"), Convert("руддщ", "uk"));

    [Fact]
    public void No_conversion_with_one_layout() =>
        Assert.Null(LayoutConversion.Convert("ghbdsn", ["en"], "en", id => FakeLayouts.ById.GetValueOrDefault(id)));
}
