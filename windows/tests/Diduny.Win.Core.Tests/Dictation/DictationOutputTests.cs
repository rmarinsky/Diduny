using Diduny.Win.Core.Dictation.Output;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Tests.Dictation;

// Port of: the output switching part of VoiceTranslationTests (DidunyTests/VoiceTranslationTests.swift), LivePanelStateTests
// outputMenuGroups and rowIDs, CopyNewTests (DidunyTests/LivePanelStateTests.swift) and LiveOutputPreviewTests.
// Not ported: test_voiceFeedbackShowsOneOutputDirection and test_overlayOutputSwitchingScreenshots (SwiftUI views);
// outputSearch (the WinUI Output menu has no search, OPEN-QUESTION in DictationLiveSession); titleAndIcon,
// bodyFollowsEngine, statusWithoutLiveText, elevenLabsAfterStop, captions, progressLine, shortcutHints and
// dictationPanelSize (SwiftUI LivePanelState and view sizes; the WinUI panel renders these in EdgePanelController).
public sealed class DictationOutputTests
{
    private static readonly DictationOutput English = DictationOutput.Translation("en");

    // MARK: - Plan

    [Fact]
    public void Output_plan_keeps_native_result_when_selection_is_unchanged() =>
        Assert.Equal(new DictationOutputPlan("I choose"), English.Plan(English, "I choose", "Я обираю"));

    [Fact]
    public void Output_plan_switching_translation_to_original_uses_spoken_words() =>
        Assert.Equal(new DictationOutputPlan("Я обираю"), DictationOutput.Original.Plan(English, "I choose", "Я обираю"));

    [Fact]
    public void Output_plan_switching_to_another_target_translates_spoken_words()
    {
        var german = DictationOutput.Translation("de");
        Assert.Equal(new DictationOutputPlan("Я обираю", "de"), german.Plan(DictationOutput.Original, "Я обираю", "Я обираю"));
        Assert.Equal(new DictationOutputPlan("Я обираю", "de"), german.Plan(English, "I choose", "Я обираю"));
    }

    [Fact]
    public void Output_plan_without_spoken_words_needs_the_audio() =>
        Assert.Null(DictationOutput.Original.Plan(English, "I choose", "  "));

    [Fact]
    public void Output_options_list_original_then_pair_languages_once()
    {
        var options = DictationOutput.Options([new TranslationLanguagePair("uk", "en"), new TranslationLanguagePair("en", "de")], DictationOutput.Translation("pl"));
        Assert.Equal(
            [DictationOutput.Original, DictationOutput.Translation("uk"), English, DictationOutput.Translation("de"), DictationOutput.Translation("pl")],
            options);

        // T1-DI-01: Original, then Your languages in order, then the other Diduny languages A-Z, each once.
        string[] yours = ["en", "uk", "pl", "de"];
        var outputs = DictationOutputMenu.Outputs(yours, code => code, StringComparer.Ordinal);
        var others = SupportedLanguage.CloudLanguageCodes.Where(code => !yours.Contains(code)).Order(StringComparer.Ordinal);
        Assert.Equal([DictationOutput.Original, .. yours.Concat(others).Select(DictationOutput.Translation)], outputs);
        Assert.Equal(outputs.Count, outputs.Distinct().Count());
    }

    // MARK: - Menu

    [Fact]
    public void T1DI01_output_menu_groups()
    {
        var groups = DictationOutputMenu.Groups(["en", "uk", "pl", "de"], code => code, StringComparer.Ordinal);
        Assert.Equal(["original", "yourLanguages", "allLanguages"], groups.Select(group => group.Group));
        Assert.Equal(["original"], groups[0].Rows);
        Assert.Equal(["lang.en", "lang.uk", "lang.pl", "lang.de"], groups[1].Rows);
        Assert.Equal(SupportedLanguage.CloudLanguageCodes.Count - 4, groups[2].Rows.Count);
    }

    [Fact]
    public void Output_row_ids_round_trip()
    {
        Assert.Equal(DictationOutput.Original, DictationOutputMenu.Output("original"));
        Assert.Equal(DictationOutput.Translation("uk"), DictationOutputMenu.Output("lang.uk"));
        Assert.Equal("lang.uk", DictationOutputMenu.RowId(DictationOutput.Translation("uk")));
    }

    // MARK: - Store

    [Fact]
    public void Overlay_shows_chosen_output_without_restarting_the_stream()
    {
        var store = new DictationOutputStore();
        store.Reset(translationMode: false);
        store.ConfigureOutput(DictationOutput.Original, [DictationOutput.Original, English], listensForVoiceCommands: false);
        store.ProcessTokens([new RealtimeToken("Привіт", true)]);

        store.PickOutput(English);
        Assert.True(store.IsTranslating);
        Assert.Equal("Привіт", store.VisibleText);
        Assert.Equal("Привіт", store.OutputSourceText);

        store.ConvertedPreview = new ConvertedPreview(English, "Привіт", "Hello");
        Assert.Equal("Hello", store.VisibleText);

        store.PickOutput(DictationOutput.Translation("de"));
        Assert.Equal("Привіт", store.VisibleText);

        store.PickOutput(DictationOutput.Original);
        Assert.False(store.IsTranslating);
        Assert.Equal("Привіт", store.VisibleText);
    }

    [Fact]
    public void Overlay_switching_translation_to_original_shows_spoken_words()
    {
        var store = new DictationOutputStore();
        store.Reset(translationMode: true);
        store.ConfigureOutput(English, [DictationOutput.Original, English], listensForVoiceCommands: false);
        store.ProcessTokens([
            new RealtimeToken("Привіт", true, language: "uk", translationStatus: "original"),
            new RealtimeToken("Hello", true, language: "en", translationStatus: "translation"),
        ]);
        Assert.Equal("Hello", store.VisibleText);

        store.PickOutput(DictationOutput.Original);
        Assert.Equal("Привіт", store.VisibleText);
        Assert.Null(store.OutputSourceText);
        store.FinalText = "Привіт!";
        store.IsPasted = true;
        Assert.Equal("Привіт!", store.VisibleText);
    }

    private const string SpokenWithCommand = "Привіт, Марто. Зустріч у вівторок. Translate into Spanish.";

    private static readonly HashSet<string> AllLanguages = [.. SupportedLanguage.CloudLanguageCodes];

    private static void Update(DictationOutputStore store) =>
        store.UpdateVoiceCommand(VoiceTranslationCommandPosition.StartAndEnd, AllLanguages);

    private static DictationOutputStore DictateVoiceCommand()
    {
        var store = new DictationOutputStore();
        store.Reset(translationMode: false);
        store.ConfigureOutput(DictationOutput.Original, [DictationOutput.Original, English], listensForVoiceCommands: true);
        store.IsRecording = true;
        store.ProcessTokens([new RealtimeToken(SpokenWithCommand, true)]);
        Update(store);
        return store;
    }

    [Fact]
    public void Spoken_command_switches_output_and_leaves_its_words_out()
    {
        var store = DictateVoiceCommand();
        Assert.Equal(DictationOutput.Translation("es"), store.SelectedOutput);
        Assert.True(store.IsTranslating);
        Assert.Equal("Привіт, Марто. Зустріч у вівторок.", store.OutputSourceText);
        Assert.Equal("Translate into Spanish", store.VoiceCommand?.CommandText);
    }

    [Fact]
    public void Spoken_command_stops_counting_once_dictation_continues()
    {
        var store = DictateVoiceCommand();
        store.ProcessTokens([new RealtimeToken(" Ні, лишаємо так.", true)]);
        Update(store);
        Assert.Null(store.VoiceCommand);
        Assert.Equal(DictationOutput.Original, store.SelectedOutput);
    }

    [Fact]
    public void Manual_pick_ends_spoken_commands_for_the_recording()
    {
        var store = DictateVoiceCommand();
        store.PickOutput(DictationOutput.Original);
        Update(store);
        Assert.Null(store.VoiceCommand);
        Assert.Equal(DictationOutput.Original, store.SelectedOutput);
    }

    [Fact]
    public void Spoken_command_ignored_when_not_listening()
    {
        var store = new DictationOutputStore();
        store.Reset(translationMode: false);
        store.ConfigureOutput(DictationOutput.Original, [], listensForVoiceCommands: false);
        store.ProcessTokens([new RealtimeToken(SpokenWithCommand, true)]);
        Update(store);
        Assert.Null(store.VoiceCommand);
        Assert.Equal(DictationOutput.Original, store.SelectedOutput);
    }

    // MARK: - Copy new (§12: the copied state survives new text; only a new recording resets it)

    private static void Say(DictationOutputStore store, string text, bool final) => store.ProcessTokens([new RealtimeToken(text, final)]);

    [Fact]
    public void Before_a_copy_everything_is_new_after_it_only_the_unfinished_line()
    {
        var store = new DictationOutputStore();
        store.Reset(translationMode: false);
        Say(store, "Hello there.", final: true);
        Say(store, " And then", final: false);
        Assert.Equal(store.VisibleText, store.TextSinceCopy);
        Assert.True(store.HasNewSinceCopy);
        store.MarkCopied();
        Assert.EndsWith("And then", store.TextSinceCopy, StringComparison.Ordinal);
        Assert.DoesNotContain("Hello", store.TextSinceCopy, StringComparison.Ordinal);
        Assert.False(store.HasNewSinceCopy);
        Assert.True(store.IsCopied);
    }

    [Fact]
    public void Copy_new_brings_the_unfinished_line_back_finished_plus_what_came_after()
    {
        var store = new DictationOutputStore();
        store.Reset(translationMode: false);
        Say(store, "Hello there.", final: true);
        Say(store, " And then", final: false);
        store.MarkCopied();
        Say(store, " And then we stop.", final: true);
        Assert.True(store.HasNewSinceCopy);
        Assert.True(store.IsCopied);
        Assert.Contains("And then we stop.", store.TextSinceCopy, StringComparison.Ordinal);
        Assert.DoesNotContain("Hello", store.TextSinceCopy, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_recording_forgets_the_mark()
    {
        var store = new DictationOutputStore();
        store.Reset(translationMode: false);
        Say(store, "Hello there.", final: true);
        store.MarkCopied();
        store.Reset(translationMode: false);
        Say(store, "Second.", final: true);
        Assert.Equal(store.VisibleText, store.TextSinceCopy);
        Assert.False(store.IsCopied);
    }

    // MARK: - LiveOutputPreviewTests

    private static DictationOutputStore PreviewStore(string spoken)
    {
        var store = new DictationOutputStore();
        store.Reset(translationMode: false);
        store.IsRecording = true;
        store.ConfigureOutput(DictationOutput.Original, [English], listensForVoiceCommands: false);
        store.PickOutput(English);
        store.FinalText = spoken;
        store.ConvertedPreview = new ConvertedPreview(English, "earlier", "PREVIEW");
        return store;
    }

    [Fact]
    public void Within_the_limit_the_preview_shows() => Assert.Equal("PREVIEW", PreviewStore("short").VisibleText);

    [Fact]
    public void Past_the_limit_the_spoken_words_keep_updating()
    {
        var spoken = new string('a', DictationOutputStore.MaxPreviewSourceBytes + 1);
        var store = PreviewStore(spoken);
        Assert.Equal(spoken, store.VisibleText);
        Assert.False(store.IsShowingConvertedPreview);
        Assert.True(store.PreviewPastLimit); // Caption "Translation after Stop".
    }

    [Fact]
    public async Task Preview_scheduler_translates_the_spoken_words_into_the_picked_output()
    {
        var store = new DictationOutputStore();
        store.Reset(translationMode: false);
        store.IsRecording = true;
        store.ConfigureOutput(DictationOutput.Original, [DictationOutput.Original, English], listensForVoiceCommands: false);
        Say(store, "Привіт", final: true);
        var asked = new List<(string Text, string Target)>();
        var changes = 0;
        var scheduler = new OutputPreviewScheduler(
            store,
            (text, target, _) =>
            {
                asked.Add((text, target));
                return Task.FromResult("Hello");
            },
            (_, _) => Task.CompletedTask,
            () => changes++);

        store.PickOutput(English);
        scheduler.Restart();
        await Task.Yield();

        Assert.Equal([("Привіт", "en")], asked);
        Assert.Equal("Hello", store.VisibleText);
        Assert.Equal(1, changes);
        Assert.False(store.NeedsOutputPreview);
    }
}
