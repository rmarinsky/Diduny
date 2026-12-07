using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: PersonalLayoutModelTests (Packages/PapugaKit/Tests/PapugaKitTests/PersonalLayoutModelTests.swift), 6 tests.
// The Mac layout ids (US, Ukrainian-PC) are the FakeLayouts ids "en" and "uk".
public sealed class PersonalLayoutModelTests
{
    private const string From = "en";
    private const string To = "uk";

    private static PersonalLayoutModel NewModel() => new(id => FakeLayouts.ById.GetValueOrDefault(id));

    private static DateTimeOffset At(double seconds) => DateTimeOffset.UnixEpoch.AddSeconds(seconds);

    private static ReplacementHistoryEntry Manual(double seconds, string original = "lfdfq dct ", string converted = "давай все ", bool? verified = true, string? app = null) =>
        new(ReplacementHistoryKind.ManualSwitch, original, converted, At(seconds), From, To, app, verified);

    [Fact]
    public void Retained_history_does_not_revalidate_unchanged_entries()
    {
        var model = NewModel();
        var history = Enumerable.Range(0, 2000).Select(i => Manual(i * 86400)).ToList();
        model.ReplaceHistory(history);
        Assert.Equal(2000, model.ValidatedEntryCount);
        history.Add(Manual(2000 * 86400));
        model.ReplaceHistory(history);
        Assert.Equal(2001, model.ValidatedEntryCount);
        model.ReplaceHistory([]);
        Assert.Equal(0, model.Boost("lfdfq", "давай", From, To));
    }

    [Fact]
    public void Legacy_unverified_history_does_not_teach()
    {
        var model = NewModel();
        model.ReplaceHistory([.. Enumerable.Range(0, 4).Select(d => Manual(d * 86400, verified: null))]);
        Assert.Equal(0, model.Boost("lfdfq", "давай", From, To));
    }

    [Fact]
    public void Failed_insertions_never_teach_layout_pairs()
    {
        var model = NewModel();
        model.ReplaceHistory([.. Enumerable.Range(0, 4).Select(d => Manual(d * 86400, verified: false))]);
        Assert.Equal(0, model.Boost("lfdfq", "давай", From, To));
    }

    [Fact]
    public void Undoing_phrase_removes_earlier_word_and_context_evidence()
    {
        var model = NewModel();
        var history = Enumerable.Range(0, 3).Select(d => Manual(d * 86400)).ToList();
        history.Add(new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixUndone, "lfdfq dct", "давай все", At(300000), From));
        model.ReplaceHistory(history);
        Assert.Equal(0, model.Boost("lfdfq", "давай", From, To));
        Assert.Equal(0, model.Boost("dct", "все", From, To, "lfdfq"));
    }

    [Fact]
    public void Retries_incomplete_tokens_and_cleared_history_do_not_teach()
    {
        var model = NewModel();
        model.ReplaceHistory([.. Enumerable.Range(0, 3).Select(s => Manual(s, "lfdfq dct", "давай все", app: "test.editor"))]);
        Assert.Equal(0, model.Boost("lfdfq", "давай", From, To));
        Assert.Equal(0, model.Boost("dct", "все", From, To));
        model.ReplaceHistory([.. Enumerable.Range(0, 3).Select(d => Manual(d * 86400, "lfdfq ", "давай "))]);
        Assert.True(model.Boost("lfdfq", "давай", From, To) > 0);
        model.ReplaceHistory([]);
        Assert.Equal(0, model.Boost("lfdfq", "давай", From, To));
    }

    [Fact]
    public void Repeated_manual_phrases_teach_completed_word_pairs()
    {
        var model = NewModel();
        model.ReplaceHistory([.. Enumerable.Range(0, 3).Select(d => Manual(d * 86400, app: "test.editor"))]);
        Assert.True(model.Boost("lfdfq", "давай", From, To) > 0);
        Assert.True(model.Boost("dct", "все", From, To, "lfdfq") > 0);
        Assert.Equal(0, model.Boost("dct", "всі", From, To));
    }
}
