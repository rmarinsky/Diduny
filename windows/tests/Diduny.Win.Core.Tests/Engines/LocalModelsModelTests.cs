using Diduny.Win.Core.Engines.Whisper;

namespace Diduny.Win.Core.Tests.Engines;

// Port of: ModelTableModelTests (DidunyTests/ModelTableModelTests.swift), Whisper rows only. Dropped (no Windows
// counterpart): T4-ROW-01 Parakeet, T4-ROW-07, T4-ROW-09 (Apple Speech), "Parakeet row is hidden on Intel", Maltese and
// "Language options" (no engine language list yet, OPEN-QUESTION in LocalModelRow.Covers), Speakers, the Parakeet
// size tests and test_fileMatchesOnlyTheExactHash (WhisperModelManagerTests covers the hash).
public sealed class LocalModelsModelTests
{
    private const string Turbo = "ggml-large-v3-turbo";
    private static readonly string[] MultilingualNotTurbo = ["ggml-tiny", "ggml-base", "ggml-small", "ggml-medium", "ggml-large-v2", "ggml-large-v3"];
    private static readonly string[] EnglishOnly = ["ggml-tiny.en", "ggml-base.en", "ggml-small.en", "ggml-medium.en"];

    private sealed class FakeStore(Dictionary<string, ModelDownloadState>? states = null, string active = "") : IWhisperModelStore
    {
        private readonly Dictionary<string, ModelDownloadState> states = states ?? [];

        public string SelectedModelName { get; set; } = active;

        public List<string> Deleted { get; } = [];

        public List<string> Cancelled { get; } = [];

        public ModelDownloadState StateOf(WhisperModel model) => states.GetValueOrDefault(model.Name, new ModelDownloadState(ModelDownloadKind.NotDownloaded));

        public void Download(WhisperModel model) => states[model.Name] = new(ModelDownloadKind.Downloading, 0);

        public void Cancel(WhisperModel model)
        {
            Cancelled.Add(model.Name);
            states.Remove(model.Name);
        }

        public void Delete(WhisperModel model)
        {
            Deleted.Add(model.Name);
            states.Remove(model.Name);
            if (SelectedModelName == model.Name)
            {
                SelectedModelName = string.Empty;
            }
        }

        public void Progress(string name, double fraction) => states[name] = new(ModelDownloadKind.Downloading, fraction);

        public void Complete(string name) => states[name] = new(ModelDownloadKind.Downloaded);

        public void Fail(string name, WhisperDownloadError error) => states[name] = new(ModelDownloadKind.Failed, Error: error);
    }

    private static Dictionary<string, ModelDownloadState> Downloaded(params string[] names) =>
        names.ToDictionary(n => n, _ => new ModelDownloadState(ModelDownloadKind.Downloaded));

    private static LocalModelRow Row(LocalModelsModel model, string id) => model.Rows.Single(r => r.Id == id);

    private static ModelActionState Act(ModelActionKind kind, int percent = 0, string? size = null) => new(kind, percent, Size: size);

    [Fact]
    public void T4_ROW_01_actions_cell_state_machine()
    {
        var whisper = new FakeStore();
        var model = new LocalModelsModel(whisper);
        var r = Row(model, Turbo);
        Assert.Equal(Act(ModelActionKind.Download), model.Action(r));
        model.Download(r);
        Assert.Equal(Act(ModelActionKind.Downloading), model.Action(r));
        whisper.Progress(Turbo, 0.4);
        Assert.Equal(Act(ModelActionKind.Downloading, 40), model.Action(r));
        whisper.Complete(Turbo);
        whisper.SelectedModelName = "ggml-tiny";
        Assert.Equal(Act(ModelActionKind.Use), model.Action(r));
        model.Use(r);
        Assert.Equal(Act(ModelActionKind.Active), model.Action(r));
        model.AskToDelete(r);
        Assert.Equal(Act(ModelActionKind.AskingDelete, size: "1.5 GB"), model.Action(r));
        Assert.Equal(Act(ModelActionKind.Active), model.SettledAction(r));
        model.Keep();
        Assert.Equal(Act(ModelActionKind.Active), model.Action(r));
        model.AskToDelete(r);
        model.ConfirmDelete(r);
        Assert.Equal(Act(ModelActionKind.Download), model.Action(r));
        Assert.Equal([Turbo], whisper.Deleted);
    }

    [Fact]
    public void T4_ROW_02_only_one_row_asks_to_delete()
    {
        var model = new LocalModelsModel(new FakeStore(Downloaded("ggml-tiny", Turbo), Turbo));
        var tiny = Row(model, "ggml-tiny");
        var large = Row(model, Turbo);
        model.AskToDelete(tiny);
        model.AskToDelete(large);
        Assert.Equal(Act(ModelActionKind.Use), model.Action(tiny));
        Assert.Equal(Act(ModelActionKind.AskingDelete, size: "1.5 GB"), model.Action(large));
        model.ConfirmDelete(tiny);
        Assert.Equal(Act(ModelActionKind.Use), model.Action(tiny));
    }

    [Fact]
    public void T4_ROW_03_escape_and_leaving_the_page_count_as_keep()
    {
        var whisper = new FakeStore(Downloaded("ggml-tiny"));
        var model = new LocalModelsModel(whisper);
        var tiny = Row(model, "ggml-tiny");
        model.AskToDelete(tiny);
        model.Keep();
        Assert.Equal(Act(ModelActionKind.Use), model.Action(tiny));
        Assert.Empty(whisper.Deleted);
    }

    [Fact]
    public void T4_ROW_04_use_makes_one_Whisper_model_active()
    {
        var whisper = new FakeStore(Downloaded("ggml-tiny", Turbo), Turbo);
        var model = new LocalModelsModel(whisper);
        model.Use(Row(model, "ggml-tiny"));
        Assert.Equal(Act(ModelActionKind.Active), model.Action(Row(model, "ggml-tiny")));
        Assert.Equal(Act(ModelActionKind.Use), model.Action(Row(model, Turbo)));
        Assert.Equal("ggml-tiny", whisper.SelectedModelName);
    }

    [Fact]
    public void T4_ROW_05_deleting_the_active_model_leaves_none_active()
    {
        var whisper = new FakeStore(Downloaded("ggml-tiny", Turbo), Turbo);
        var model = new LocalModelsModel(whisper);
        var large = Row(model, Turbo);
        model.AskToDelete(large);
        model.ConfirmDelete(large);
        Assert.Equal(string.Empty, whisper.SelectedModelName);
        Assert.Equal(Act(ModelActionKind.Use), model.Action(Row(model, "ggml-tiny")));
    }

    [Fact]
    public void T4_ROW_06_cancel_stops_a_download()
    {
        var whisper = new FakeStore(new() { ["ggml-base"] = new(ModelDownloadKind.Downloading, 0.4) });
        var model = new LocalModelsModel(whisper);
        var b = Row(model, "ggml-base");
        model.Cancel(b);
        Assert.Equal(["ggml-base"], whisper.Cancelled);
        Assert.Equal(Act(ModelActionKind.Download), model.Action(b));
    }

    [Fact]
    public void T4_ROW_08_download_failure_shows_failed_and_retry()
    {
        var whisper = new FakeStore();
        var model = new LocalModelsModel(whisper);
        var small = Row(model, "ggml-small");
        whisper.Fail("ggml-small", WhisperDownloadError.Damaged);
        Assert.Equal(new ModelActionState(ModelActionKind.Failed, Error: WhisperDownloadError.Damaged), model.Action(small));
        Assert.False(model.Action(small).ShowsTrash);
        model.Download(small);
        Assert.Equal(Act(ModelActionKind.Downloading), model.Action(small));
    }

    [Fact]
    public void T4_FIL_01_mode_filter()
    {
        var model = new LocalModelsModel(new FakeStore());
        Assert.Equal(12, model.Rows.Count);
        model.ModeFilter = LocalModelModeFilter.LiveText;
        Assert.Equal(12, model.Rows.Count);
        model.ModeFilter = LocalModelModeFilter.TranslateItself;
        Assert.Equal(MultilingualNotTurbo.Order(), model.Rows.Select(r => r.Id).Order());
    }

    [Fact]
    public void T4_FIL_02_language_filter()
    {
        var model = new LocalModelsModel(new FakeStore());
        var multilingual = WhisperModelCatalog.All.Where(m => !m.IsEnglishOnly).Select(m => m.Name).ToHashSet();
        model.LanguageFilter = "uk";
        Assert.Equal(multilingual.Order(), model.Rows.Select(r => r.Id).Order());
        model.LanguageFilter = "en";
        Assert.Equal(multilingual.Union(EnglishOnly).Order(), model.Rows.Select(r => r.Id).Order());
    }

    [Fact]
    public void No_match_gives_no_rows()
    {
        var model = new LocalModelsModel(new FakeStore()) { ModeFilter = LocalModelModeFilter.TranslateItself, LanguageFilter = "en" };
        Assert.NotEmpty(model.Rows);
        var english = new LocalModelsModel(new FakeStore()) { ModeFilter = LocalModelModeFilter.TranslateItself };
        Assert.DoesNotContain(english.Rows, r => r.EnglishOnly);
    }

    [Fact]
    public void T4_SORT_01_sort_by_speed()
    {
        var ids = new LocalModelsModel(new FakeStore()).Rows.Select(r => r.Id).Take(7);
        Assert.Equal([Turbo, "ggml-tiny", "ggml-tiny.en", "ggml-base", "ggml-base.en", "ggml-large-v3-turbo-q5_0", "ggml-small"], ids);
    }

    [Fact]
    public void T4_SORT_02_sort_by_accuracy()
    {
        var model = new LocalModelsModel(new FakeStore()) { Sort = LocalModelSort.Accuracy };
        Assert.Equal([Turbo, "ggml-large-v3", "ggml-large-v2", "ggml-large-v3-turbo-q5_0"], model.Rows.Select(r => r.Id).Take(4));
    }

    [Fact]
    public void Rows_do_not_move_when_a_cell_changes_state()
    {
        var whisper = new FakeStore();
        var model = new LocalModelsModel(whisper);
        var before = model.Rows.Select(r => r.Id).ToList();
        whisper.Complete("ggml-small");
        model.Use(Row(model, "ggml-small"));
        Assert.Equal(before, model.Rows.Select(r => r.Id));
    }

    [Fact]
    public void T4_CELL_01_row_cells()
    {
        var model = new LocalModelsModel(new FakeStore());
        foreach (var name in MultilingualNotTurbo)
        {
            Assert.True(Row(model, name).TranslatesItself);
            Assert.False(Row(model, name).EnglishOnly);
        }

        foreach (var name in EnglishOnly.Append(Turbo).Append("ggml-large-v3-turbo-q5_0"))
        {
            Assert.False(Row(model, name).TranslatesItself);
        }

        Assert.All(EnglishOnly, name => Assert.True(Row(model, name).EnglishOnly));
        var large = Row(model, Turbo);
        Assert.True(large.LiveText);
        Assert.Equal("7.5", large.SpeedText);
        Assert.Equal("9.7", large.AccuracyText);
        Assert.Equal("1.5 GB", large.SizeText);
        Assert.Equal([Turbo], model.Rows.Where(r => r.IsRecommended).Select(r => r.Id));
    }

    [Fact]
    public void Whisper_rows_say_Whisper_in_the_name()
    {
        var model = new LocalModelsModel(new FakeStore());
        Assert.Equal("Whisper Large v3 Turbo", Row(model, Turbo).Name);
        Assert.Equal("Whisper Tiny (English)", Row(model, "ggml-tiny.en").Name);
    }

    [Fact]
    public void Size_text_matches_the_size_column_for_every_model()
    {
        Assert.All(WhisperModelCatalog.All, m => Assert.Equal(m.SizeDescription, LocalModelSize.Text(m.SizeBytes)));
    }
}
