namespace Diduny.Win.Core.Typing.Pages;

/// <summary>The two test texts (spec 13 section 13). The Ukrainian one is hard-coded on the Mac too.</summary>
public enum TypingTestLanguage
{
    English,
    Ukrainian,
}

/// <summary>How one reference character shows: typed right (green), typed wrong (red), the next one, or not reached.</summary>
public enum TypingTestCharacterState
{
    Correct,
    Wrong,
    Next,
    Pending,
}

/// <summary>The footer line under the input.</summary>
public enum TypingTestFooter
{
    /// <summary>"Exact match. Saving uses net WPM, including corrections."</summary>
    ExactMatch,

    /// <summary>"Fix highlighted characters before saving."</summary>
    FixHighlighted,

    /// <summary>"Accuracy includes mistyped characters even after they are corrected."</summary>
    AccuracyNote,
}

// Port of: TypingTestView state and handlers (Diduny/Features/TypingTest/TypingTestView.swift): handleInputChange,
// recordEdit, replacementDiff, updateCorrectionClock, saveResult, resetTest. No UI.
/// <summary>
/// One run of the Typing test. The page feeds every text change (<see cref="Update"/>) with the time it happened; the
/// timer starts on the first character and stops on an exact match; clearing the input resets the clock.
/// </summary>
public sealed class TypingTestSession
{
    public const string EnglishText =
        "Diduny turns spoken ideas into polished text, so notes, messages, and drafts can move faster without breaking the flow of work.";

    public const string UkrainianText =
        "Дідуня перетворює голос на охайний текст, щоб нотатки, повідомлення та чернетки з'являлися швидше і не ламали робочий ритм.";

    private DateTimeOffset? startedAt;
    private DateTimeOffset? completedAt;
    private DateTimeOffset? activeMistakeStartedAt;
    private double correctionTimeSeconds;

    public TypingTestSession(TypingTestLanguage language = TypingTestLanguage.English) => Reset(language);

    /// <summary>The English text comes from the strings (it is localizable on the Mac); null uses <see cref="EnglishText"/>.</summary>
    public string? EnglishTextOverride { get; init; }

    public TypingTestLanguage Language { get; private set; }

    public string SampleText => Language == TypingTestLanguage.English ? EnglishTextOverride ?? EnglishText : UkrainianText;

    public string TypedText { get; private set; } = string.Empty;

    public int TotalInsertionCount { get; private set; }

    public int IncorrectInsertionCount { get; private set; }

    public int CorrectionCount { get; private set; }

    public bool DidSaveResult { get; private set; }

    public bool IsExactComplete => string.Equals(TypedText, SampleText, StringComparison.Ordinal);

    public double ElapsedSeconds(DateTimeOffset now) => startedAt is { } start ? ((completedAt ?? now) - start).TotalSeconds : 0;

    public double DisplayedCorrectionTimeSeconds(DateTimeOffset now) =>
        activeMistakeStartedAt is { } mistake ? correctionTimeSeconds + (now - mistake).TotalSeconds : correctionTimeSeconds;

    public TypingSpeedMeasurement Measurement(DateTimeOffset now) => TypingSpeedMeasurement.Evaluate(
        TypedText,
        SampleText,
        Math.Max(ElapsedSeconds(now), 1),
        TotalInsertionCount,
        IncorrectInsertionCount,
        CorrectionCount,
        DisplayedCorrectionTimeSeconds(now));

    /// <summary>"Save Baseline": only on an exact match with net WPM of 5 or more.</summary>
    public bool CanSave(DateTimeOffset now) => IsExactComplete && Measurement(now).NetWordsPerMinute >= 5;

    public TypingTestFooter Footer(DateTimeOffset now) =>
        IsExactComplete ? TypingTestFooter.ExactMatch
        : Measurement(now).ActiveMistakeCount > 0 ? TypingTestFooter.FixHighlighted
        : TypingTestFooter.AccuracyNote;

    /// <summary>What was typed past the end of the reference ("Extra input: %@"); empty when nothing.</summary>
    public string ExtraTypedText
    {
        get
        {
            var typed = TextElements.Of(TypedText);
            var targetCount = TextElements.Of(SampleText).Count;
            return typed.Count > targetCount ? string.Concat(typed.Skip(targetCount)) : string.Empty;
        }
    }

    /// <summary>The colour of each reference character.</summary>
    public IReadOnlyList<(string Character, TypingTestCharacterState State)> Annotated()
    {
        var target = TextElements.Of(SampleText);
        var typed = TextElements.Of(TypedText);
        var result = new List<(string, TypingTestCharacterState)>(target.Count);
        for (var index = 0; index < target.Count; index++)
        {
            var state = index < typed.Count
                ? typed[index] == target[index] ? TypingTestCharacterState.Correct : TypingTestCharacterState.Wrong
                : index == typed.Count ? TypingTestCharacterState.Next : TypingTestCharacterState.Pending;
            result.Add((target[index], state));
        }

        return result;
    }

    /// <summary>Port of: handleInputChange(oldValue:newValue:).</summary>
    public void Update(string newValue, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(newValue);
        var oldValue = TypedText;
        TypedText = newValue;
        DidSaveResult = false;
        RecordEdit(oldValue, newValue);

        if (startedAt is null && newValue.Length > 0)
        {
            startedAt = at;
            completedAt = null;
        }

        if (newValue.Length == 0)
        {
            startedAt = null;
            completedAt = null;
            correctionTimeSeconds = 0;
            activeMistakeStartedAt = null;
            return;
        }

        UpdateCorrectionClock(newValue, at);
        if (completedAt is null && IsExactComplete)
        {
            completedAt = at;
        }
        else if (!IsExactComplete)
        {
            completedAt = null;
        }
    }

    /// <summary>Port of: saveResult. Returns the sanitized net WPM to store in <c>typingSpeedWordsPerMinute</c>.</summary>
    public double Save(DateTimeOffset now)
    {
        DidSaveResult = true;
        return TypingSpeed.Sanitized(Measurement(now).NetWordsPerMinute);
    }

    /// <summary>Port of: resetTest; a language switch resets too.</summary>
    public void Reset(TypingTestLanguage? language = null)
    {
        Language = language ?? Language;
        TypedText = string.Empty;
        startedAt = null;
        completedAt = null;
        DidSaveResult = false;
        TotalInsertionCount = 0;
        IncorrectInsertionCount = 0;
        CorrectionCount = 0;
        correctionTimeSeconds = 0;
        activeMistakeStartedAt = null;
    }

    private void RecordEdit(string oldValue, string newValue)
    {
        var target = TextElements.Of(SampleText);
        var (removedCount, inserted) = ReplacementDiff(TextElements.Of(oldValue), TextElements.Of(newValue));
        CorrectionCount += removedCount;
        TotalInsertionCount += inserted.Count;
        foreach (var (index, character) in inserted)
        {
            if (index >= target.Count || target[index] != character)
            {
                IncorrectInsertionCount++;
            }
        }
    }

    /// <summary>Port of: replacementDiff: common prefix and suffix, the rest removed and inserted.</summary>
    public static (int RemovedCount, IReadOnlyList<(int Index, string Character)> Inserted) ReplacementDiff(
        IReadOnlyList<string> oldCharacters, IReadOnlyList<string> newCharacters)
    {
        ArgumentNullException.ThrowIfNull(oldCharacters);
        ArgumentNullException.ThrowIfNull(newCharacters);
        var prefixCount = 0;
        while (prefixCount < oldCharacters.Count && prefixCount < newCharacters.Count
            && oldCharacters[prefixCount] == newCharacters[prefixCount])
        {
            prefixCount++;
        }

        var suffixCount = 0;
        while (oldCharacters.Count - suffixCount > prefixCount && newCharacters.Count - suffixCount > prefixCount
            && oldCharacters[oldCharacters.Count - suffixCount - 1] == newCharacters[newCharacters.Count - suffixCount - 1])
        {
            suffixCount++;
        }

        var removedCount = Math.Max(oldCharacters.Count - prefixCount - suffixCount, 0);
        var insertedEnd = Math.Max(newCharacters.Count - suffixCount, prefixCount);
        var inserted = new List<(int, string)>();
        for (var index = prefixCount; index < insertedEnd; index++)
        {
            inserted.Add((index, newCharacters[index]));
        }

        return (removedCount, inserted);
    }

    private void UpdateCorrectionClock(string text, DateTimeOffset at)
    {
        var hasMistake = TypingSpeedMeasurement.Evaluate(text, SampleText, 1).ActiveMistakeCount > 0;
        if (hasMistake && activeMistakeStartedAt is null)
        {
            activeMistakeStartedAt = at;
        }
        else if (!hasMistake && activeMistakeStartedAt is { } started)
        {
            correctionTimeSeconds += Math.Max((at - started).TotalSeconds, 0);
            activeMistakeStartedAt = null;
        }
    }
}
