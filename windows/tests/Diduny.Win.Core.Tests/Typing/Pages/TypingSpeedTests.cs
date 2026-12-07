using Diduny.Win.Core.Typing.Pages;

namespace Diduny.Win.Core.Tests.Typing.Pages;

// Port of: TypingSpeedTestEngineTests (Packages/PapugaKit/Tests/PapugaKitTests/TypingSpeedTestEngineTests.swift)
public sealed class TypingSpeedTestEngineTests
{
    [Fact]
    public void Empty_input_has_full_accuracy_and_zero_speed()
    {
        var metrics = TypingSpeedTestEngine.Metrics("привіт", string.Empty, 0);
        Assert.Equal(0, metrics.TypedCharacters);
        Assert.Equal(0, metrics.CorrectCharacters);
        Assert.Equal(0, metrics.ErrorCharacters);
        Assert.Equal(1, metrics.Accuracy);
        Assert.Equal(0, metrics.WordsPerMinute);
        Assert.False(metrics.IsComplete);
    }

    [Fact]
    public void Perfect_input_calculates_wpm_and_cpm_from_correct_characters()
    {
        var metrics = TypingSpeedTestEngine.Metrics("hello world", "hello world", 30);
        Assert.Equal(11, metrics.TypedCharacters);
        Assert.Equal(11, metrics.CorrectCharacters);
        Assert.Equal(0, metrics.ErrorCharacters);
        Assert.Equal(1, metrics.Accuracy);
        Assert.Equal(22, metrics.CharactersPerMinute, 10);
        Assert.Equal(4.4, metrics.WordsPerMinute, 10);
        Assert.True(metrics.IsComplete);
    }

    [Fact]
    public void Wrong_and_extra_characters_count_as_errors()
    {
        var metrics = TypingSpeedTestEngine.Metrics("test", "tent!", 60);
        Assert.Equal(5, metrics.TypedCharacters);
        Assert.Equal(3, metrics.CorrectCharacters);
        Assert.Equal(2, metrics.ErrorCharacters);
        Assert.Equal(0.6, metrics.Accuracy, 10);
        Assert.Equal(1, metrics.Progress);
        Assert.False(metrics.IsComplete);
    }

    [Fact]
    public void Partial_input_tracks_progress_but_is_not_complete()
    {
        var metrics = TypingSpeedTestEngine.Metrics("abcdef", "abc", 12);
        Assert.Equal(3, metrics.CorrectCharacters);
        Assert.Equal(0.5, metrics.Progress);
        Assert.False(metrics.IsComplete);
    }
}

// Port of: TypingSpeedMeasurementTests (DidunyTests/TypingSpeedMeasurementTests.swift)
public sealed class TypingSpeedMeasurementTests
{
    [Fact]
    public void Perfect_typing_uses_five_character_words()
    {
        var result = TypingSpeedMeasurement.Evaluate("abcdefghij", "abcdefghij", 30);
        Assert.Equal(4, result.GrossWordsPerMinute, 10);
        Assert.Equal(4, result.NetWordsPerMinute, 10);
        Assert.Equal(1, result.Accuracy);
        Assert.Equal(1, result.CurrentAccuracy);
        Assert.Equal(1, result.ProcessAccuracy);
        Assert.Equal(1, result.Completion);
    }

    [Fact]
    public void Incorrect_characters_reduce_net_words_per_minute()
    {
        var result = TypingSpeedMeasurement.Evaluate("abcxxxxxij", "abcdefghij", 30);
        Assert.Equal(4, result.GrossWordsPerMinute, 10);
        Assert.Equal(2, result.NetWordsPerMinute, 10);
        Assert.Equal(0.5, result.Accuracy);
        Assert.Equal(0.5, result.CurrentAccuracy);
        Assert.Equal(0.5, result.ProcessAccuracy);
        Assert.Equal(5, result.ActiveMistakeCount);
    }

    [Fact]
    public void Corrected_mistakes_still_reduce_process_accuracy()
    {
        var result = TypingSpeedMeasurement.Evaluate("abcdefghij", "abcdefghij", 30, 12, 2, 2, 5);
        Assert.Equal(4, result.GrossWordsPerMinute, 10);
        Assert.Equal(0.8333, result.ProcessAccuracy, 3);
        Assert.Equal(0.8333, result.Accuracy, 3);
        Assert.Equal(3.3333, result.NetWordsPerMinute, 3);
        Assert.Equal(1, result.CurrentAccuracy);
        Assert.Equal(2, result.CorrectionCount);
        Assert.Equal(5, result.CorrectionTimeSeconds);
    }

    [Theory]
    [InlineData(3, 10)]
    [InlineData(240, 160)]
    [InlineData(42.4, 42)]
    [InlineData(double.NaN, 40)]
    public void Typing_speed_setting_clamps_unreasonable_values(double stored, double expected) =>
        Assert.Equal(expected, TypingSpeed.Sanitized(stored));
}

/// <summary>The Typing test page logic (TypingTestView handlers).</summary>
public sealed class TypingTestSessionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Timer_starts_on_first_character_and_stops_on_exact_match()
    {
        var session = new TypingTestSession { EnglishTextOverride = "abc" };
        Assert.Equal(0, session.ElapsedSeconds(T0.AddSeconds(5)));
        session.Update("a", T0);
        session.Update("ab", T0.AddSeconds(1));
        session.Update("abc", T0.AddSeconds(6));
        Assert.True(session.IsExactComplete);
        Assert.Equal(6, session.ElapsedSeconds(T0.AddSeconds(60)));
        Assert.Equal(TypingTestFooter.ExactMatch, session.Footer(T0.AddSeconds(60)));
    }

    [Fact]
    public void Clearing_resets_the_clock_but_keeps_the_counters()
    {
        var session = new TypingTestSession { EnglishTextOverride = "abc" };
        session.Update("x", T0);
        session.Update(string.Empty, T0.AddSeconds(1));
        Assert.Equal(0, session.ElapsedSeconds(T0.AddSeconds(9)));
        Assert.Equal(1, session.IncorrectInsertionCount);
        Assert.Equal(1, session.CorrectionCount);
    }

    [Fact]
    public void Wrong_insertions_and_fix_time_are_counted()
    {
        var session = new TypingTestSession { EnglishTextOverride = "abcd" };
        session.Update("ax", T0);
        Assert.Equal(TypingTestFooter.FixHighlighted, session.Footer(T0));
        session.Update("a", T0.AddSeconds(2));
        session.Update("abcd", T0.AddSeconds(3));
        Assert.Equal(1, session.IncorrectInsertionCount);
        Assert.Equal(5, session.TotalInsertionCount);
        Assert.Equal(1, session.CorrectionCount);
        Assert.Equal(2, session.DisplayedCorrectionTimeSeconds(T0.AddSeconds(10)));
        Assert.Equal(
            [TypingTestCharacterState.Correct, TypingTestCharacterState.Correct, TypingTestCharacterState.Correct, TypingTestCharacterState.Correct],
            session.Annotated().Select(c => c.State));
    }

    [Fact]
    public void Save_needs_an_exact_match_and_five_wpm_and_stores_the_sanitized_value()
    {
        var session = new TypingTestSession { EnglishTextOverride = "abcdefghij" };
        session.Update("abcdefghi", T0);
        Assert.False(session.CanSave(T0.AddSeconds(1)));
        session.Update("abcdefghij", T0.AddSeconds(6));
        Assert.True(session.CanSave(T0.AddSeconds(30)));
        Assert.Equal(20, session.Save(T0.AddSeconds(30)));
        Assert.True(session.DidSaveResult);
    }

    [Fact]
    public void Extra_input_and_the_next_character()
    {
        var session = new TypingTestSession { EnglishTextOverride = "ab" };
        session.Update("abzz", T0);
        Assert.Equal("zz", session.ExtraTypedText);
        session.Update("a", T0);
        Assert.Equal(TypingTestCharacterState.Next, session.Annotated()[1].State);
    }

    [Fact]
    public void Switching_language_resets_and_the_ukrainian_text_is_fixed()
    {
        var session = new TypingTestSession();
        session.Update("D", T0);
        session.Reset(TypingTestLanguage.Ukrainian);
        Assert.Equal(string.Empty, session.TypedText);
        Assert.Equal(TypingTestSession.UkrainianText, session.SampleText);
        Assert.Contains('\'', session.SampleText);
    }
}
