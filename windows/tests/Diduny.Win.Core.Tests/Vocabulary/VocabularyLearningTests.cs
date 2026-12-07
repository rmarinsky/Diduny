using System.Globalization;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Time;
using Diduny.Win.Core.Typing.Papuga;
using Diduny.Win.Core.Vocabulary;

namespace Diduny.Win.Core.Tests.Vocabulary;

// Port of: VocabularyLearningTests (DidunyTests/VocabularyLearningTests.swift). Not ported: whisperPrompt (tests
// ProtectedLexiconPromptBuilder, covered by Net/ProtectedLexiconServiceTests). The Windows-only tests are marked.
public sealed class VocabularyLearningTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "diduny-vocab-" + Guid.NewGuid().ToString("N"));
    private readonly FakeLearningSettings settings = new();
    private readonly LearningClock clock = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
    private readonly HashSet<string> known = [];
    private bool secure;

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private string EvidenceFile => Path.Combine(directory, VocabularyStore.EvidenceFileName);

    private VocabularyStore MakeStore(Func<bool>? isPrivate = null) => new(
        settings,
        directory,
        clock,
        (word, _) => known.Contains(word.ToLowerInvariant()),
        isPrivate ?? (() => secure),
        TimeZoneInfo.Utc);

    private static void Typed(VocabularyStore store, string word, int times)
    {
        for (var i = 0; i < times; i++)
        {
            store.Observe(new TypingWordObservation.Typed(word, "en"));
        }
    }

    [Fact]
    public void Three_times_on_two_days_adds_the_word_automatically()
    {
        var store = MakeStore();
        Typed(store, "Supabase", 2);
        clock.Advance(86400);
        Typed(store, "Supabase", 1);
        Assert.Equal(["Supabase"], settings.SpeechVocabularyTerms);
        var meta = store.Meta("supabase");
        Assert.Equal(VocabularyWordSource.AddedAutomatically, meta?.Source);
        Assert.Equal(new VocabularyEvidence(VocabularySignal.Typed, 3, 2), meta?.Evidence);
        Assert.Empty(store.Pending);
    }

    [Fact]
    public void Three_times_on_one_day_waits_for_a_click()
    {
        var store = MakeStore();
        Typed(store, "Supabase", 3);
        Assert.Empty(settings.SpeechVocabularyTerms);
        Assert.Equal([new VocabularyPendingKind.Word("Supabase")], store.Pending.Select(p => p.Kind));
    }

    [Fact]
    public void A_known_word_a_non_word_and_a_secure_field_are_never_counted()
    {
        known.Add("hello");
        var store = MakeStore();
        Typed(store, "hello", 3);
        Typed(store, "abc123", 3);
        secure = true;
        Typed(store, "Supabase", 3);
        Assert.Empty(store.Pending);
        Assert.Empty(settings.SpeechVocabularyTerms);
    }

    [Fact]
    public void With_the_switch_off_nothing_typed_is_counted()
    {
        settings.LearnVocabulary = false;
        var store = MakeStore();
        Typed(store, "Supabase", 3);
        Assert.Empty(store.Pending);
    }

    [Fact]
    public void Undo_and_Convert_learn_nothing_while_the_switch_is_off_or_the_field_is_private()
    {
        var store = MakeStore();
        secure = true;
        for (var i = 0; i < 3; i++)
        {
            store.Observe(new TypingWordObservation.Undone("yoyo", "нщнщ"));
            store.ObserveManualSwitch("ыгзф", "supa");
        }

        secure = false;
        settings.LearnVocabulary = false;
        for (var i = 0; i < 3; i++)
        {
            store.Observe(new TypingWordObservation.Undone("yoyo", "нщнщ"));
            store.ObserveManualSwitch("ыгзф", "supa");
        }

        Assert.Empty(store.Pending);
        Assert.False(File.Exists(EvidenceFile));
    }

    [Fact]
    public void Turning_learning_off_deletes_every_counter_and_the_evidence_file()
    {
        var store = MakeStore();
        Typed(store, "Supabase", 2);
        store.Observe(new TypingWordObservation.Undone("yoyo", "нщнщ"));
        store.ObserveManualSwitch("ыгзф", "supa");
        Assert.True(File.Exists(EvidenceFile));
        store.ClearTypedEvidence();
        Assert.False(File.Exists(EvidenceFile));

        // One more sighting each must start from zero, so nothing reaches 3.
        Typed(store, "Supabase", 1);
        store.Observe(new TypingWordObservation.Undone("yoyo", "нщнщ"));
        Assert.Empty(store.Pending);
    }

    [Fact]
    public void Undo_is_proposed_at_three_but_not_when_the_fix_gave_a_real_word()
    {
        known.Add("привіт");
        var store = MakeStore();
        for (var i = 0; i < 3; i++)
        {
            store.Observe(new TypingWordObservation.Undone("ghbdsn", "привіт"));
        }

        Assert.Empty(store.Pending);
        for (var i = 0; i < 3; i++)
        {
            store.Observe(new TypingWordObservation.Undone("yoyo", "нщнщ"));
        }

        Assert.Equal([new VocabularyPendingKind.Word("yoyo")], store.Pending.Select(p => p.Kind));
        Assert.Equal(VocabularySignal.Undo, store.Pending[0].Evidence.Signal);
    }

    [Fact]
    public void Add_puts_a_waiting_word_last_with_From_typing_and_Ignore_never_brings_it_back()
    {
        settings.SpeechVocabularyTerms = ["Diduny"];
        var store = MakeStore();
        Typed(store, "Supabase", 3);
        store.Accept(store.Pending[0]);
        Assert.Equal(["Diduny", "Supabase"], settings.SpeechVocabularyTerms);
        Assert.Equal(VocabularyWordSource.FromTyping, store.Meta("Supabase")?.Source);
        Assert.Null(store.Meta("Diduny"));

        Typed(store, "Hono", 3);
        store.Ignore(store.Pending[0]);
        Typed(store, "Hono", 5);
        Assert.Empty(store.Pending);
        Assert.DoesNotContain("Hono", settings.SpeechVocabularyTerms);
    }

    [Fact]
    public void A_deleted_automatic_word_is_not_added_again()
    {
        var store = MakeStore();
        Typed(store, "Supabase", 2);
        clock.Advance(86400);
        Typed(store, "Supabase", 1);
        settings.SpeechVocabularyTerms = [];
        store.WordDeleted("Supabase");
        clock.Advance(86400);
        Typed(store, "Supabase", 6);
        Assert.Empty(settings.SpeechVocabularyTerms);
        Assert.Empty(store.Pending);
    }

    [Fact]
    public void From_250_words_strong_evidence_waits_instead_and_nothing_is_pushed_out()
    {
        string[] full = [.. Enumerable.Range(0, 250).Select(i => $"word{i}")];
        settings.SpeechVocabularyTerms = full;
        var store = MakeStore();
        Typed(store, "Supabase", 2);
        clock.Advance(86400);
        Typed(store, "Supabase", 1);
        Assert.Equal(full, settings.SpeechVocabularyTerms);
        Assert.Equal([new VocabularyPendingKind.Word("Supabase")], store.Pending.Select(p => p.Kind));
    }

    [Fact]
    public void Convert_three_times_proposes_a_typing_replacement_and_Add_makes_it_a_rule()
    {
        var store = MakeStore();
        for (var i = 0; i < 3; i++)
        {
            store.ObserveManualSwitch("ыгзф", "supa");
        }

        var item = Assert.Single(store.Pending);
        Assert.Equal(new VocabularyPendingKind.Replacement("ыгзф", "supa"), item.Kind);
        store.Accept(item);
        Assert.Equal(["ыгзф"], settings.CustomReplaceRules.Select(r => r.Source));
        Assert.Equal(["supa"], settings.CustomReplaceRules.Select(r => r.Target));
        Assert.True(settings.CustomReplaceRules[0].CreatedFromRecommendation);
    }

    [Fact]
    public void The_side_files_survive_a_relaunch_and_a_meta_entry_with_no_word_is_dropped()
    {
        var store = MakeStore();
        Typed(store, "Supabase", 3);
        store.Accept(store.Pending[0]);
        Assert.Equal(VocabularyWordSource.FromTyping, MakeStore().Meta("Supabase")?.Source);
        settings.SpeechVocabularyTerms = [];
        Assert.Null(MakeStore().Meta("Supabase"));
    }

    [Fact]
    public void Counters_older_than_30_days_are_dropped()
    {
        var now = DateTimeOffset.UtcNow;
        var counters = new Dictionary<string, VocabularyCounter>
        {
            ["old"] = new() { Spelling = "old", Count = 2, LastSeen = now.AddSeconds(-31 * 86400) },
            ["new"] = new() { Spelling = "new", Count = 2, LastSeen = now },
        };
        Assert.Equal(["new"], VocabularyRules.Pruned(counters, now).Keys);
    }

    [Fact]
    public void Three_layout_fixes_on_two_days_become_a_rule_and_a_cut_off_row_and_a_project_word_do_not()
    {
        var day = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var next = day.AddSeconds(86_400);
        static TypingEvent Event(string kind, string from, string to, DateTimeOffset at, string origin = "layout", bool truncated = false) =>
            new(at, kind, from, to, origin, null, truncated);
        var pairs = TypingReview.Pairs(
            [
                Event("replaced", "ghbdtn", "привіт", day),
                Event("replaced", "ghbdtn", "привіт", day),
                Event("replaced", "ghbdtn", "привіт", next),
                Event("replaced", "long", "cut", day, truncated: true),
                Event("replaced", "long", "cut", next, truncated: true),
                Event("replaced", "long", "cut", next, truncated: true),
                Event("kept", "Diduny", string.Empty, day, origin: "spelling"),
                Event("kept", "Diduny", string.Empty, day, origin: "spelling"),
                Event("kept", "Diduny", string.Empty, next, origin: "spelling"),
            ],
            context: ["Diduny standup"],
            zone: TimeZoneInfo.Utc);
        Assert.Equal("rule", pairs.First(p => p.From == "ghbdtn").Suggestion);
        Assert.Equal(2, pairs.First(p => p.From == "ghbdtn").Days);
        Assert.Equal("leave", pairs.First(p => p.From == "long").Suggestion);
        var word = pairs.First(p => p.From == "Diduny");
        Assert.Equal("vocabulary", word.Suggestion);
        Assert.Equal("Diduny", word.Term);
    }

    [Fact]
    public void Undoing_a_spelling_fix_of_a_known_project_word_keeps_that_word()
    {
        var day = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var next = day.AddSeconds(86_400);
        TypingEvent[] events = [.. Enumerable.Range(0, 3).Select(index =>
            new TypingEvent(index == 2 ? next : day, "undone", "Saqara", "Sakara", "spelling", null, false))];
        var pairs = TypingReview.Pairs(events, context: ["Project Saqara"], savedTerms: [], zone: TimeZoneInfo.Utc);
        Assert.Equal("vocabulary", pairs[0].Suggestion);
        Assert.Equal("Saqara", pairs[0].Term);
        var saved = TypingReview.Pairs(events, context: ["Project Saqara"], savedTerms: ["Saqara"], zone: TimeZoneInfo.Utc);
        Assert.Equal("saved", saved[0].Suggestion);
    }

    [Fact]
    public void Accepting_a_word_writes_it_once()
    {
        var store = MakeStore();
        Assert.Equal(VocabularyAcceptResult.Added, store.AcceptWord("Diduny"));
        Assert.Equal(["Diduny"], settings.SpeechVocabularyTerms);
        Assert.Equal(VocabularyAcceptResult.AlreadyThere, store.AcceptWord("Diduny"));
        Assert.Equal(["Diduny"], settings.SpeechVocabularyTerms);
    }

    [Fact]
    public void The_date_on_an_automatic_line_has_no_year_in_the_current_year()
    {
        var now = DateTimeOffset.UtcNow;
        var lastYear = now.AddYears(-1);
        var culture = CultureInfo.GetCultureInfo("en-US");
        Assert.DoesNotContain(now.Year.ToString(CultureInfo.InvariantCulture), LearningText.ShortDate(now, now, culture, TimeZoneInfo.Utc), StringComparison.Ordinal);
        Assert.Contains(lastYear.Year.ToString(CultureInfo.InvariantCulture), LearningText.ShortDate(lastYear, now, culture, TimeZoneInfo.Utc), StringComparison.Ordinal);
    }

    // Windows: spec 13 section 18.6 step 1, the thresholds as a table.
    [Fact]
    public void Thresholds_match_the_spec()
    {
        Assert.Equal(
            (3, 2, 250, 30, 2000),
            (VocabularyRules.StrongCount, VocabularyRules.StrongDays, VocabularyRules.AutoAddCeiling, VocabularyRules.EvidenceMaxAgeDays, VocabularyRules.EvidenceMaxTokens));
    }

    // Windows: the 2000-token cap drops the oldest counters first.
    [Fact]
    public void Above_2000_counters_the_oldest_are_dropped()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var counters = Enumerable.Range(0, 2005).ToDictionary(
            i => $"k{i}",
            i => new VocabularyCounter { Spelling = $"w{i}", Count = 1, LastSeen = now.AddSeconds(-i) });
        var kept = VocabularyRules.Pruned(counters, now);
        Assert.Equal(2000, kept.Count);
        Assert.Contains("k0", kept.Keys);
        Assert.DoesNotContain("k2004", kept.Keys);
    }

    // Windows: spec 13 section 18.6 step 2. The private-field check goes through the S3 focused-field reader.
    [Fact]
    public void Typing_in_a_password_field_adds_no_evidence()
    {
        var field = new FakeFocusedField { Current = Field(isPassword: true, isReadable: true) };
        var store = MakeStore(VocabularyStore.PrivateField(field));
        Typed(store, "Supabase", 3);
        store.ObserveManualSwitch("ыгзф", "supa");
        Assert.Empty(store.Pending);
        Assert.False(File.Exists(EvidenceFile));

        field.Current = Field(isPassword: false, isReadable: false);
        Typed(store, "Supabase", 3);
        field.Current = null;
        Typed(store, "Supabase", 3);
        Assert.False(File.Exists(EvidenceFile));

        field.Current = Field(isPassword: false, isReadable: true);
        Typed(store, "Supabase", 1);
        Assert.True(File.Exists(EvidenceFile));
    }

    // Windows: the waiting items and the Overview count follow the store, and Changed fires for the page.
    [Fact]
    public void Changed_fires_when_an_item_starts_waiting_and_when_it_is_answered()
    {
        var store = MakeStore();
        var changes = 0;
        store.Changed += () => changes++;
        for (var i = 0; i < 3; i++)
        {
            store.ObserveManualSwitch("ыгзф", "supa");
        }

        Assert.Equal(1, changes);
        Assert.Equal(1, store.PendingCount);
        store.Ignore(store.Pending[0]);
        Assert.Equal(2, changes);
        Assert.Equal(0, store.PendingCount);
        for (var i = 0; i < 3; i++)
        {
            store.ObserveManualSwitch("ыгзф", "supa");
        }

        Assert.Equal(0, store.PendingCount);
    }

    // Windows: the settings the store reads round-trip through the settings file.
    [Fact]
    public void Learning_settings_round_trip_through_the_settings_file()
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "settings.json");
        var store = SettingsStore.Load(path);
        Assert.True(store.TypingLearnVocabulary);
        Assert.Empty(store.TypingCustomReplaceRules);
        store.TypingLearnVocabulary = false;
        store.TypingCustomReplaceRules = [new CustomAutoReplaceRule { Source = "ыгзф", Target = "supa", CreatedFromRecommendation = true }];
        var reloaded = SettingsStore.Load(path);
        Assert.False(reloaded.TypingLearnVocabulary);
        var rule = Assert.Single(reloaded.TypingCustomReplaceRules);
        Assert.Equal(("ыгзф", "supa", true), (rule.Source, rule.Target, rule.CreatedFromRecommendation));
    }

    private static FieldSnapshot Field(bool isPassword, bool isReadable) =>
        new(new FieldSignature(1, "notepad.exe", 1, 50004, string.Empty), isPassword, isReadable);

    private sealed class FakeLearningSettings : IVocabularyLearningSettings
    {
        public bool LearnVocabulary { get; set; } = true;

        public IReadOnlyList<string> SpeechVocabularyTerms { get; set; } = [];

        public IReadOnlyList<CustomAutoReplaceRule> CustomReplaceRules { get; set; } = [];
    }

    private sealed class LearningClock(DateTimeOffset now) : IWallClock
    {
        public DateTimeOffset UtcNow { get; private set; } = now;

        public void Advance(double seconds) => UtcNow = UtcNow.AddSeconds(seconds);
    }

    private sealed class FakeFocusedField : IFocusedField
    {
        public FieldSnapshot? Current { get; set; }

        public FieldSnapshot? Snapshot() => Current;

        public bool IsPassword() => Current?.IsPassword ?? false;

        public string? TextBeforeCaret(int maxLength) => null;

        public global::Diduny.Win.Core.PasteMark.CaretRect? Caret() => null;
    }
}
