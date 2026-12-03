namespace Diduny.Win.Core.Time;

// Port of: MonotonicClock, ScheduledWork, DelayScheduler (Diduny/Core/Services/ShortcutPressTracker.swift)

/// <summary>Seconds on a clock that never jumps; only differences matter.</summary>
public interface IMonotonicClock
{
    double Now { get; }
}

public interface IScheduledWork
{
    void Cancel();
}

/// <summary>
/// Runs <c>work</c> once after <c>delaySeconds</c>, on the scheduler's own thread, unless cancelled first.
/// </summary>
public interface IDelayScheduler
{
    IScheduledWork Schedule(double delaySeconds, Action work);
}

/// <summary>Production clock: <see cref="Environment.TickCount64"/> in seconds (the same base as hook event times).</summary>
public sealed class SystemClock : IMonotonicClock
{
    public static readonly SystemClock Instance = new();

    public double Now => Environment.TickCount64 / 1000.0;
}
