using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Translation;

namespace Diduny.Win.Core.Tests.Meetings.Translation;

// Port of: TranslateMeetingPanelModelTests (DidunyTests/TranslateMeetingPanelModelTests.swift). The model gives resource
// keys and arguments (MeetingTrText); the names are UI text the panel resolves. Apple Speech is not on Windows.
public sealed class TranslateMeetingPanelModelTests
{
    private readonly TranslationLanguagePair pair = new("en", "uk");

    private TranslateMeetingPanelModel Model(string engine, IReadOnlyList<TranslationLanguagePair>? pairs = null, IReadOnlyList<TranslateMeetingEngineOption>? engines = null) =>
        new(pair, pairs ?? [pair], new TranslateMeetingEngineOption(engine), engines ?? []);

    [Fact]
    public void Diduny_Cloud_is_live_with_the_live_caption_the_original_link_no_calm_text_and_no_status()
    {
        var m = Model(MeetingEngineIds.DidunyCloud);
        Assert.True(m.IsLive);
        Assert.Equal(new MeetingTrText(MeetingTranslationKeys.CaptionLive), m.Caption);
        Assert.True(m.ShowsOriginalLink);
        Assert.Null(m.CalmDetail);
        Assert.Null(m.NotLiveStatus);
    }

    [Theory]
    [InlineData(MeetingEngineIds.Whisper)]
    [InlineData(MeetingEngineIds.ElevenLabs)]
    [InlineData(MeetingEngineIds.Parakeet)]
    public void Other_engines_translate_one_way_into_the_second_language_without_the_link(string engine)
    {
        var m = Model(engine);
        Assert.False(m.IsLive);
        Assert.Equal(new MeetingTrText(MeetingTranslationKeys.CaptionAfterStop, [new MeetingTrLanguage("uk")]), m.Caption);
        Assert.False(m.ShowsOriginalLink);
        Assert.Equal(new MeetingTrText(MeetingTranslationKeys.NotLiveStatus), m.NotLiveStatus);
    }

    [Fact]
    public void The_calm_sentence_names_the_engine_and_the_second_language_and_cloud_engines_drop_this_pc()
    {
        Assert.Equal(
            new MeetingTrText(MeetingTranslationKeys.CalmDetailThisPc, [new MeetingTrEngine(MeetingEngineIds.Whisper), new MeetingTrLanguage("uk")]),
            Model(MeetingEngineIds.Whisper).CalmDetail);
        Assert.Equal(
            new MeetingTrText(MeetingTranslationKeys.CalmDetailCloud, [new MeetingTrEngine(MeetingEngineIds.ElevenLabs), new MeetingTrLanguage("uk")]),
            Model(MeetingEngineIds.ElevenLabs).CalmDetail);
    }

    [Fact]
    public void The_tile_caption_is_the_live_pair_or_after_stop_into_the_second_language_code()
    {
        Assert.Equal(new MeetingTrText(MeetingTranslationKeys.TileLive, ["EN ↔ UK"]), TranslateMeetingCaptions.TileCaption(MeetingEngineIds.DidunyCloud, pair));
        Assert.Equal(new MeetingTrText(MeetingTranslationKeys.TileAfterStop, ["UK"]), TranslateMeetingCaptions.TileCaption(MeetingEngineIds.Whisper, pair));
    }

    [Fact]
    public void The_between_menu_lists_the_pairs_with_the_current_one_selected_then_other_languages_without_search()
    {
        var enPl = new TranslationLanguagePair("en", "pl");
        var m = Model(MeetingEngineIds.DidunyCloud, [pair, enPl]);
        var menu = m.BetweenMenu;
        Assert.Equal(MeetingTranslationKeys.BetweenHeader, menu.Groups[0].HeaderKey);
        Assert.Equal([pair, enPl], menu.Groups[0].Rows.Select(r => r.Pair));
        Assert.Equal("pair.en-uk", menu.SelectedId);
        Assert.Equal([TranslateMeetingPanelModel.OtherLanguagesRowId], menu.Groups[^1].Rows.Select(r => r.Id));
        Assert.Equal(new MeetingTrText(MeetingTranslationKeys.OtherLanguagesSubline), menu.Groups[^1].Rows[0].Subline);
        Assert.False(menu.ShowsSearch);
        Assert.Equal(enPl, m.PairForRowId("pair.en-pl"));
        Assert.Null(m.PairForRowId(TranslateMeetingPanelModel.OtherLanguagesRowId));
    }

    [Fact]
    public void Fewer_than_two_of_your_languages_leave_only_other_languages()
    {
        var menu = Model(MeetingEngineIds.DidunyCloud, []).BetweenMenu;
        Assert.Equal([TranslateMeetingPanelModel.OtherLanguagesRowId], menu.Groups.SelectMany(g => g.Rows).Select(r => r.Id));
    }

    [Fact]
    public void The_engine_menu_has_cloud_then_this_pc_hides_no_key_and_wrong_hardware_and_disables_no_quota()
    {
        TranslateMeetingEngineOption[] engines =
        [
            new(MeetingEngineIds.DidunyCloud, new EngineReadiness(EngineReadinessState.NoQuota)),
            new(MeetingEngineIds.ElevenLabs, new EngineReadiness(EngineReadinessState.NeedsKey)),
            new(MeetingEngineIds.Whisper),
            new(MeetingEngineIds.Parakeet, new EngineReadiness(EngineReadinessState.UnsupportedHardware)),
        ];
        var menu = Model(MeetingEngineIds.Whisper, engines: engines).EngineMenu;
        Assert.Equal([MeetingTranslationKeys.GroupCloud, MeetingTranslationKeys.GroupThisPc], menu.Groups.Select(g => g.HeaderKey));
        Assert.Equal([MeetingEngineIds.DidunyCloud, MeetingEngineIds.Whisper], menu.Groups.SelectMany(g => g.Rows).Select(r => r.Id));
        var cloud = menu.Groups[0].Rows[0];
        Assert.False(cloud.IsEnabled);
        Assert.Equal(new MeetingTrText(MeetingTranslationKeys.QuotaUsedUp), cloud.Subline);
        Assert.Equal(new MeetingTrText(MeetingTranslationKeys.SublineAfterStop), menu.Groups[^1].Rows[^1].Subline);
        Assert.Equal(MeetingEngineIds.Whisper, menu.SelectedId);
    }
}
