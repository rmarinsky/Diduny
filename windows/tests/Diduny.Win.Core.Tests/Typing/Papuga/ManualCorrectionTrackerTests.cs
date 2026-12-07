using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: ManualCorrectionTrackerTests (Packages/PapugaKit/Tests/PapugaKitTests/ManualCorrectionTrackerTests.swift), 5 tests.
public sealed class ManualCorrectionTrackerTests
{
    [Fact]
    public void Detects_delete_and_retype_correction()
    {
        var tracker = new ManualCorrectionTracker(correctionWindow: 10, minDeleteCount: 2, minWordLength: 3);
        Assert.Null(tracker.NoteCompletedWord("pomylkka", "uk", "com.example.editor", 1));
        tracker.NoteBackspace(bufferWasEmpty: true, timestamp: 2);
        tracker.NoteBackspace(bufferWasEmpty: true, timestamp: 2.2);

        var candidate = tracker.NoteCompletedWord("pomylka", "uk", "com.example.editor", 4);

        Assert.Equal("pomylkka", candidate?.Source);
        Assert.Equal("pomylka", candidate?.Target);
        Assert.Equal("uk", candidate?.Language);
        Assert.Equal("com.example.editor", candidate?.AppId);
        Assert.True((candidate?.Confidence ?? 0) > 0.6);
    }

    [Fact]
    public void Does_not_infer_when_backspace_was_inside_current_buffer()
    {
        var tracker = new ManualCorrectionTracker(correctionWindow: 10, minDeleteCount: 2, minWordLength: 3);
        tracker.NoteCompletedWord("pomylkka", "uk", null, 1);
        tracker.NoteBackspace(bufferWasEmpty: false, timestamp: 2);
        tracker.NoteBackspace(bufferWasEmpty: false, timestamp: 2.2);
        Assert.Null(tracker.NoteCompletedWord("pomylka", "uk", null, 4));
    }

    [Fact]
    public void Rejects_unrelated_replacement()
    {
        var tracker = new ManualCorrectionTracker(correctionWindow: 10, minDeleteCount: 2, minWordLength: 3);
        tracker.NoteCompletedWord("pomylkka", "uk", null, 1);
        tracker.NoteBackspace(bufferWasEmpty: true, timestamp: 2);
        tracker.NoteBackspace(bufferWasEmpty: true, timestamp: 2.2);
        Assert.Null(tracker.NoteCompletedWord("calendar", "uk", null, 4));
    }

    [Fact]
    public void Expires_correction_window()
    {
        var tracker = new ManualCorrectionTracker(correctionWindow: 3, minDeleteCount: 2, minWordLength: 3);
        tracker.NoteCompletedWord("pomylkka", "uk", null, 1);
        tracker.NoteBackspace(bufferWasEmpty: true, timestamp: 2);
        tracker.NoteBackspace(bufferWasEmpty: true, timestamp: 2.2);
        Assert.Null(tracker.NoteCompletedWord("pomylka", "uk", null, 8));
    }

    [Fact]
    public void Chip_matches_only_whole_tokens()
    {
        Assert.True(ManualCorrectionTracker.PhraseContainsToken("nj ljhtxs", "ljhtxs"));
        Assert.True(ManualCorrectionTracker.PhraseContainsToken("nj ljhtxs,", "LJHTXS"));
        Assert.False(ManualCorrectionTracker.PhraseContainsToken("other words", "the"));
    }
}
