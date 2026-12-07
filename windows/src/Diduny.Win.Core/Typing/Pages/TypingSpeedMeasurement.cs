namespace Diduny.Win.Core.Typing.Pages;

// Port of: TypingSpeedMeasurement (Diduny/Core/Models/TypingSpeedMeasurement.swift)
/// <summary>The Typing test numbers: gross and net WPM, accuracy (current and process), completion (spec 13 section 13).</summary>
public sealed record TypingSpeedMeasurement(
    double GrossWordsPerMinute,
    double NetWordsPerMinute,
    double Accuracy,
    double CurrentAccuracy,
    double ProcessAccuracy,
    double Completion,
    double ElapsedSeconds,
    double CorrectionTimeSeconds,
    int TypedCharacterCount,
    int CorrectCharacterCount,
    int TargetCharacterCount,
    int TotalInsertionCount,
    int IncorrectInsertionCount,
    int CorrectionCount,
    int ActiveMistakeCount)
{
    public static TypingSpeedMeasurement Evaluate(
        string typedText,
        string targetText,
        double elapsedSeconds,
        int? totalInsertionCount = null,
        int? incorrectInsertionCount = null,
        int correctionCount = 0,
        double correctionTimeSeconds = 0)
    {
        var typed = TextElements.Of(typedText);
        var target = TextElements.Of(targetText);
        var safeElapsedSeconds = Math.Max(elapsedSeconds, 1);
        var minutes = safeElapsedSeconds / 60;

        var correctCharacterCount = 0;
        var activeMistakeCount = 0;
        for (var index = 0; index < typed.Count; index++)
        {
            if (index < target.Count && target[index] == typed[index])
            {
                correctCharacterCount++;
            }
            else
            {
                activeMistakeCount++;
            }
        }

        var safeTotalInsertionCount = Math.Max(totalInsertionCount ?? typed.Count, typed.Count);
        var safeIncorrectInsertionCount = Math.Min(Math.Max(incorrectInsertionCount ?? activeMistakeCount, 0), safeTotalInsertionCount);

        var currentAccuracy = typed.Count == 0 ? 0 : (double)correctCharacterCount / typed.Count;
        var processAccuracy = safeTotalInsertionCount == 0
            ? 0
            : (double)(safeTotalInsertionCount - safeIncorrectInsertionCount) / safeTotalInsertionCount;
        var accuracy = typed.Count == 0 ? 0 : Math.Min(currentAccuracy, processAccuracy);
        var completion = target.Count == 0 ? 0 : Math.Min((double)typed.Count / target.Count, 1);
        var grossWpm = typed.Count / 5.0 / minutes;
        var netWpm = grossWpm * accuracy;

        return new TypingSpeedMeasurement(
            grossWpm,
            netWpm,
            accuracy,
            currentAccuracy,
            processAccuracy,
            completion,
            safeElapsedSeconds,
            Math.Max(correctionTimeSeconds, 0),
            typed.Count,
            correctCharacterCount,
            target.Count,
            safeTotalInsertionCount,
            safeIncorrectInsertionCount,
            Math.Max(correctionCount, 0),
            activeMistakeCount);
    }
}

// Port of: SettingsStorage.sanitizedTypingSpeedWordsPerMinute (Diduny/Core/Storage/SettingsStorage.swift)
/// <summary><c>typingSpeedWordsPerMinute</c>: default 40, clamped 10-160, rounded (spec 13 section 12.1).</summary>
public static class TypingSpeed
{
    public const double DefaultWordsPerMinute = 40;

    public static double Sanitized(double value) =>
        double.IsFinite(value) ? Math.Round(Math.Clamp(value, 10, 160), MidpointRounding.AwayFromZero) : DefaultWordsPerMinute;
}
