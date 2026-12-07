using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: TypingSettingsTests (Packages/PapugaKit/Tests/PapugaKitTests/TypingSettingsTests.swift), 3 tests.
public sealed class TypingSettingsTests
{
    [Fact]
    public void Defaults_equal_papuga_defaults()
    {
        var settings = new TypingSettings();
        Assert.Equal("appleNL", settings.AutoFixAlgorithm);
        Assert.Equal(0.35, settings.AutoFixThreshold);
        Assert.Equal(0.15, settings.AutoFixCandidateSeparation);
        Assert.Equal(2, settings.AutoFixMinWordLength);
        Assert.Empty(settings.AutoFixBlocklist);
        Assert.Empty(settings.AutoFixAllowlist);
        Assert.True(settings.AutoFixToastEnabled);
        Assert.True(settings.AutoFixConservativeEditingGuard);
        Assert.True(settings.AutoFixSpellingTypoGuardEnabled);
        Assert.Equal(4, settings.AutoFixSpellingTypoGuardMinWordLength);
        Assert.Equal(1, settings.AutoFixSpellingTypoGuardMaxEditDistance);
        Assert.True(settings.AutoFixProposalEnabled);
        Assert.Equal(0.22, settings.AutoFixProposalWindow);
        Assert.Empty(settings.AutoFixAppPolicyOverrides);
        Assert.Equal("alwaysSwitchToReplacementLayout", settings.AutoFixLayoutSwitchPolicy);
        Assert.Equal(AutoFixLayoutSwitchPolicy.AlwaysSwitchToReplacementLayout, settings.LayoutSwitchPolicy);
        Assert.Empty(settings.CustomAutoReplaceRules);
        Assert.Equal(0, settings.MeasuredTypingWpm);
        Assert.Equal(0, settings.TypingCadenceAverageGap);
        Assert.Empty(settings.LayoutOrder);
        Assert.Empty(settings.DisabledLayouts);
        Assert.True(settings.ReplacementHistoryEnabled);
        Assert.Equal("oneMonth", settings.ReplacementHistoryRetention);
        Assert.Equal(ReplacementHistoryRetention.OneMonth.RawValue(), settings.ReplacementHistoryRetention);
    }

    [Fact]
    public void Each_preset_writes_papugas_values()
    {
        (TypingSettings Settings, int Min, double Threshold, double Window, int TypoMin, int TypoDistance)[] expected =
        [
            (TypingSettings.Careful, 4, 0.45, 0.14, 3, 1),
            (TypingSettings.Balanced, 2, 0.35, 0.22, 4, 1),
            (TypingSettings.MoreHints, 2, 0.50, 0.35, 4, 1),
        ];
        foreach (var row in expected)
        {
            Assert.Equal(row.Min, row.Settings.AutoFixMinWordLength);
            Assert.Equal(row.Threshold, row.Settings.AutoFixThreshold);
            Assert.Equal(row.Window, row.Settings.AutoFixProposalWindow);
            Assert.Equal(row.TypoMin, row.Settings.AutoFixSpellingTypoGuardMinWordLength);
            Assert.Equal(row.TypoDistance, row.Settings.AutoFixSpellingTypoGuardMaxEditDistance);
        }

        Assert.Equal(TypingSettings.Balanced, new TypingSettings());
    }

    [Fact]
    public void Applying_a_preset_keeps_every_other_value()
    {
        var settings = new TypingSettings
        {
            AutoFixBlocklist = ["com.example.app"],
            AutoFixToastEnabled = false,
            AutoFixCandidateSeparation = 0.3,
        };
        var expected = settings with
        {
            AutoFixMinWordLength = 4,
            AutoFixThreshold = 0.45,
            AutoFixProposalWindow = 0.14,
            AutoFixSpellingTypoGuardMinWordLength = 3,
            AutoFixSpellingTypoGuardMaxEditDistance = 1,
        };
        Assert.Equal(expected, settings.Applying(AutoFixSensitivityPreset.Careful));
    }
}

// Port of: AutoFixSensitivityPresetTests (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixSensitivityPresetTests.swift), 4 tests.
public sealed class AutoFixSensitivityPresetTests
{
    [Fact]
    public void Shipped_defaults_are_exactly_the_balanced_preset()
    {
        var balanced = AutoFixSensitivityPreset.Balanced;
        var settings = new TypingSettings();
        Assert.Equal(balanced.Threshold(), settings.AutoFixThreshold, 4);
        Assert.Equal(balanced.ProposalWindow(), settings.AutoFixProposalWindow, 4);
        Assert.Equal(balanced.MinWordLength(), settings.AutoFixMinWordLength);
        Assert.Equal(balanced.TypoGuardMinWordLength(), settings.AutoFixSpellingTypoGuardMinWordLength);
        Assert.Equal(balanced.TypoGuardMaxEditDistance(), settings.AutoFixSpellingTypoGuardMaxEditDistance);
    }

    [Fact]
    public void Nearest_resolves_shipped_defaults_to_balanced()
    {
        var settings = new TypingSettings();
        Assert.Equal(
            AutoFixSensitivityPreset.Balanced,
            AutoFixSensitivityPresets.Nearest(settings.AutoFixMinWordLength, settings.AutoFixThreshold, settings.AutoFixProposalWindow));
    }

    [Fact]
    public void Every_preset_round_trips_through_nearest()
    {
        foreach (var preset in Enum.GetValues<AutoFixSensitivityPreset>())
        {
            Assert.Equal(preset, AutoFixSensitivityPresets.Nearest(preset.MinWordLength(), preset.Threshold(), preset.ProposalWindow()));
        }
    }

    [Fact]
    public void MoreHints_replaces_less_silently_but_proposes_more()
    {
        var careful = AutoFixSensitivityPreset.Careful;
        var balanced = AutoFixSensitivityPreset.Balanced;
        var moreHints = AutoFixSensitivityPreset.MoreHints;

        Assert.True(careful.ProposalWindow() < balanced.ProposalWindow());
        Assert.True(balanced.ProposalWindow() < moreHints.ProposalWindow());
        Assert.True(balanced.Threshold() < careful.Threshold());
        Assert.True(careful.Threshold() < moreHints.Threshold());
    }
}

/// <summary>Windows: the typing.* keys of spec 13 section 14 round-trip and build the engine's settings as the Mac does.</summary>
public sealed class SettingsStoreTypingTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "diduny-typing-settings-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private SettingsStore NewStore() => SettingsStore.Load(Path.Combine(directory, "settings.json"));

    [Fact]
    public void Defaults_match_spec()
    {
        var store = NewStore();
        Assert.True(store.TypingEnabled);
        Assert.Equal(AutoFixSensitivityPreset.Balanced, store.TypingSensitivity);
        Assert.True(store.TypingSwitchLayoutAfterFix);
        Assert.True(store.TypingUndoHintEnabled);
        Assert.Empty(store.TypingDisabledApps);
        Assert.True(store.TypingConvertEnabled);
        Assert.Equal(2, store.TypingConvertPressCount);
        Assert.True(store.TypingLearnVocabulary);
        Assert.Equal(ReplacementHistoryRetention.OneMonth, store.TypingHistoryRetention);
        Assert.Equal(0, store.TypingCadenceAverageGap);
        Assert.Empty(store.TypingNeverFixWords);
        Assert.Empty(store.TypingCustomReplaceRules);
        Assert.Equal(new TypingSettings(), store.TypingSettings);
    }

    [Fact]
    public void Values_round_trip_and_feed_the_engine_settings()
    {
        var store = NewStore();
        store.TypingSensitivity = AutoFixSensitivityPreset.Careful;
        store.TypingSwitchLayoutAfterFix = false;
        store.TypingUndoHintEnabled = false;
        store.TypingDisabledApps = ["code.exe"];
        store.TypingCadenceAverageGap = 0.2;
        store.TypingHistoryRetention = ReplacementHistoryRetention.OneWeek;
        store.AddTypingNeverFixWord(" API ");
        store.AddTypingNeverFixWord("api");
        store.SpeechVocabularyTerms = ["Api", "Diduny"];
        var rule = new CustomAutoReplaceRule
        {
            Source = "nfrj;",
            Target = "також",
            CreatedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            MatchesFullToken = true,
        };
        store.TypingCustomReplaceRules = [rule];

        var reloaded = NewStore();
        Assert.Equal(AutoFixSensitivityPreset.Careful, reloaded.TypingSensitivity);
        Assert.Equal(["API"], reloaded.TypingNeverFixWords);
        Assert.Equal([rule], reloaded.TypingCustomReplaceRules);

        var settings = reloaded.TypingSettings;
        Assert.Equal(TypingSettings.Careful.AutoFixThreshold, settings.AutoFixThreshold);
        Assert.Equal(AutoFixLayoutSwitchPolicy.KeepCurrentLayout, settings.LayoutSwitchPolicy);
        Assert.False(settings.AutoFixToastEnabled);
        Assert.Equal(["code.exe"], settings.AutoFixBlocklist);
        Assert.Equal(0.2, settings.TypingCadenceAverageGap);
        Assert.Equal(["API", "Diduny"], settings.AutoFixAllowlist);
        Assert.Equal("oneWeek", settings.ReplacementHistoryRetention);

        reloaded.RemoveTypingNeverFixWord("api");
        Assert.Empty(reloaded.TypingNeverFixWords);
    }

    [Fact]
    public void Engine_writes_are_not_engine_keys()
    {
        Assert.True(SettingsStore.IsTypingEngineKey(SettingsStore.Keys.TypingEnabled));
        Assert.True(SettingsStore.IsTypingEngineKey(SettingsStore.Keys.SpeechVocabularyTerms));
        Assert.False(SettingsStore.IsTypingEngineKey(SettingsStore.Keys.TypingCadenceAverageGap));
        Assert.False(SettingsStore.IsTypingEngineKey(SettingsStore.Keys.TypingNeverFixWords));
        Assert.False(SettingsStore.IsTypingEngineKey(SettingsStore.Keys.TypingCustomReplaceRules));
        Assert.False(SettingsStore.IsTypingEngineKey("autoPaste"));
    }
}
