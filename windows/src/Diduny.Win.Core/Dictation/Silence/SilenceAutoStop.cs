namespace Diduny.Win.Core.Dictation.Silence;

// Port of: SpeechProbabilityGate (Diduny/Core/Services/SilenceAutoStop.swift)
/// <summary>
/// Hysteresis over per-frame speech probabilities from a VAD model: becomes speech above <see cref="OnThreshold"/>,
/// returns to silence only below <see cref="OffThreshold"/>, so values hovering around one threshold don't flicker.
/// </summary>
/// <remarks>Silero reference values: 0.5 on, 0.35 off (a 0.15 gap).</remarks>
public sealed class SpeechProbabilityGate(float onThreshold = 0.5f, float offThreshold = 0.35f)
{
    public float OnThreshold { get; } = onThreshold;

    public float OffThreshold { get; } = offThreshold;

    public bool IsSpeech { get; private set; }

    public bool Update(float probability)
    {
        if (IsSpeech)
        {
            if (probability < OffThreshold)
            {
                IsSpeech = false;
            }
        }
        else if (probability > OnThreshold)
        {
            IsSpeech = true;
        }

        return IsSpeech;
    }
}

// Port of: SilenceAutoStopTimer.Decision (Diduny/Core/Services/SilenceAutoStop.swift)
/// <summary>What the silence timer asks for: keep recording, show the countdown, or stop.</summary>
public abstract record SilenceAutoStopDecision
{
    public static readonly SilenceAutoStopDecision KeepRecording = new Keep();

    public static readonly SilenceAutoStopDecision Stop = new StopNow();

    public static SilenceAutoStopDecision Countdown(int secondsLeft) => new CountdownDecision(secondsLeft);

    public sealed record Keep : SilenceAutoStopDecision;

    public sealed record StopNow : SilenceAutoStopDecision;

    public sealed record CountdownDecision(int SecondsLeft) : SilenceAutoStopDecision;
}

// Port of: ModesViewModel.silenceOptions(for: .dictation) (Diduny/Features/Settings/Modes/ModesViewModel.swift)
public static class SilenceAutoStopOptions
{
    /// <summary>3, 5, 10 s, plus a stored value that is not one of them (shown, not changed).</summary>
    public static IReadOnlyList<double> Dictation(double stored)
    {
        double[] options = [3, 5, 10];
        return options.Contains(stored) ? options : [.. options.Append(stored).Order()];
    }
}

// Port of: SilenceAutoStopTimer (Diduny/Core/Services/SilenceAutoStop.swift)
/// <summary>
/// Decides when a recording should stop after silence. The timer starts only after the first speech, any speech
/// resets it, the last <see cref="CountdownWindow"/> seconds are reported as a countdown, and stop is reported once.
/// </summary>
public sealed class SilenceAutoStopTimer(TimeSpan timeout)
{
    public static readonly TimeSpan CountdownWindow = TimeSpan.FromSeconds(3);

    private DateTimeOffset? lastSpeechAt;
    private bool didStop;

    public TimeSpan Timeout { get; } = timeout;

    public SilenceAutoStopDecision Update(bool isSpeech, DateTimeOffset now)
    {
        if (didStop)
        {
            return SilenceAutoStopDecision.KeepRecording;
        }

        if (isSpeech)
        {
            lastSpeechAt = now;
            return SilenceAutoStopDecision.KeepRecording;
        }

        if (lastSpeechAt is not { } last)
        {
            return SilenceAutoStopDecision.KeepRecording;
        }

        var remaining = (Timeout - (now - last)).TotalSeconds;
        if (remaining <= 0)
        {
            didStop = true;
            return SilenceAutoStopDecision.Stop;
        }

        if (remaining <= Math.Min(CountdownWindow.TotalSeconds, Timeout.TotalSeconds))
        {
            return SilenceAutoStopDecision.Countdown((int)Math.Ceiling(remaining));
        }

        return SilenceAutoStopDecision.KeepRecording;
    }
}
