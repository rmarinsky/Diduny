using Diduny.Win.Core.Typing;
using Diduny.Win.Core.Typing.Papuga.Data;

namespace Diduny.Win.Core.Tests.Typing.Papuga.Data;

/// <summary>The checked-in Windows layout snapshots (spec 13 sections 1.3 and 18.2, S1 step 1).</summary>
public sealed class LayoutSnapshotTests
{
    internal static LayoutSnapshot Load(string klid) =>
        LayoutSnapshot.Load(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "papuga", "layouts", klid + ".json")));

    [Theory]
    [InlineData("00000409", "US")]
    [InlineData("00020422", "Ukrainian (Enhanced)")]
    [InlineData("00000422", "Ukrainian")]
    public void Snapshots_load_with_their_ids(string klid, string name)
    {
        var snapshot = Load(klid);

        Assert.Equal(klid, snapshot.Klid);
        Assert.Equal(name, snapshot.Name);
        Assert.True(snapshot.Outputs.Count > 90);
    }

    [Theory]
    [InlineData("00000409")]
    [InlineData("00020422")]
    public void FakeLayouts_letters_agree_with_the_snapshot(string klid)
    {
        var real = Load(klid);
        var fake = klid == "00000409" ? FakeLayouts.EnUs : FakeLayouts.UkUa;
        var compared = 0;

        foreach (var (stroke, output) in real.Outputs)
        {
            if (stroke.AltGr || fake.Output(stroke) is not { } fakeOutput)
            {
                continue;
            }

            if (IsLetter(output.Text) || IsLetter(fakeOutput.Text))
            {
                Assert.Equal(output.Text, fakeOutput.Text);
                compared++;
            }
        }

        // At least 26 letters in both cases (US 26, Ukrainian 32 without ґ, which the fake table lacks).
        Assert.True(compared >= 52, $"compared {compared}");
    }

    [Fact]
    public void Enhanced_types_the_corpus_words()
    {
        var us = Load("00000409").Map;
        var uk = Load("00020422").Map;

        Assert.Equal("привіт", CharacterMapper.Convert("ghbdsn", us, uk));
        Assert.Equal("п'ять", CharacterMapper.Convert("g`znm", us, uk));
        Assert.Equal("ghbdsn", CharacterMapper.Convert("привіт", uk, us));
    }

    [Fact]
    public void Enhanced_has_ghe_with_upturn_on_altgr_and_the_iso_key()
    {
        var uk = Load("00020422");

        Assert.Equal("ґ", uk.Outputs[new KeyStroke(0x16, AltGr: true)].Text);
        Assert.Equal("ґ", uk.Outputs[new KeyStroke(0x56)].Text);
        Assert.Equal("'", uk.Outputs[new KeyStroke(0x29)].Text);
    }

    private static bool IsLetter(string text) => text.Length == 1 && char.IsLetter(text[0]);
}
