namespace Diduny.Win.Core.Typing.Papuga;

// Port of: TypingCadenceTracker (Packages/PapugaKit/Sources/PapugaKit/Core/TypingCadenceTracker.swift). A Swift value
// type; here a class the controller owns. Times are seconds on the IMonotonicClock base.
/// <summary>
/// Live estimate of the user's typing cadence (the smoothed gap between printable keystrokes), so the AutoFix deadlines
/// scale to the person at the keyboard (spec 13 section 5.4).
/// </summary>
public sealed class TypingCadenceTracker
{
    /// <summary>Gaps at or above this are pauses, not typing rhythm.</summary>
    public const double PauseCutoff = 2.0;

    /// <summary>EMA weight of the newest gap.</summary>
    public const double Smoothing = 0.1;

    public const double MinGap = 0.04;

    public const double MaxGap = 0.8;

    /// <summary>Gap assumed before anything is known: a middling ~65 WPM typist.</summary>
    public const double DefaultGap = 0.18;

    private double? lastKeystroke;

    public TypingCadenceTracker(double averageGap = 0)
    {
        AverageGap = averageGap > 0 ? ClampedToGapRange(averageGap) : DefaultGap;
    }

    public double AverageGap { get; private set; }

    /// <summary>How long a run waits for the next word before it is judged.</summary>
    public double CommitPause => Math.Clamp(AverageGap * 4, 0.45, 1.5);

    /// <summary>Grace before a lone word's fix is applied.</summary>
    public double SingleWordGrace => Math.Clamp(AverageGap * 2, 0.2, 0.6);

    /// <summary>How long the proposal panel stays up.</summary>
    public double ProposalDuration => Math.Clamp(AverageGap * 25, 4, 8);

    /// <summary>How long a deferred chip survives while the user keeps typing.</summary>
    public double ChipTimeToLive => Math.Clamp(AverageGap * 60, 8, 15);

    /// <summary>Seed from the typing test: 1 word = 5 characters.</summary>
    public static double SeededGap(double wordsPerMinute) =>
        wordsPerMinute > 0 ? ClampedToGapRange(60.0 / (wordsPerMinute * 5)) : DefaultGap;

    public void NotePrintable(double timestamp)
    {
        var last = lastKeystroke;
        lastKeystroke = timestamp;
        if (last is not { } previous)
        {
            return;
        }

        var gap = timestamp - previous;
        if (!(gap > 0) || !(gap < PauseCutoff))
        {
            return;
        }

        AverageGap += Smoothing * (ClampedToGapRange(gap) - AverageGap);
    }

    /// <summary>The gap across a focus or app change is not typing rhythm.</summary>
    public void NoteInterruption() => lastKeystroke = null;

    private static double ClampedToGapRange(double value) => Math.Min(Math.Max(value, MinGap), MaxGap);
}
