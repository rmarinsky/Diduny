using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Engines.Switch;

// Port of: MeetingCutPoint (Diduny/Core/Providers/MeetingSwitchMachine.swift)
/// <summary>Where a click or a cut happened. Inputs, so the machine needs no audio or clock.</summary>
/// <param name="Turns">Turns in the panel at that moment; a marker renders after them.</param>
public sealed record MeetingCutPoint(int Frame, double Elapsed, int Turns);

// Port of: MeetingSwitchMarker (Diduny/Core/Providers/MeetingSwitchMachine.swift)
/// <summary>A panel-only line ("06:22 · switched to Cloud"). Never saved, never copied. <see cref="PairLabel"/> set:
/// a pair restart; else a switch from <see cref="From"/> to <see cref="To"/>.</summary>
public sealed record MeetingSwitchMarker(
    MeetingEngineTarget? From,
    MeetingEngineTarget? To,
    string? PairLabel,
    double Elapsed,
    int AfterTurnCount,
    double? GapStart = null,
    double? GapEnd = null)
{
    public bool IsSwitch => PairLabel is null;
}

public enum MeetingPersistentNote
{
    QuotaMoved,
    Offline,
}

/// <summary>An event of <see cref="MeetingSwitchMachine"/> (Swift <c>MeetingSwitchMachine.Event</c>).</summary>
public abstract record SwitchEvent
{
    private SwitchEvent()
    {
    }

    /// <summary><paramref name="Failure"/> is the pre-check result for a live target.</summary>
    public sealed record Click(MeetingEngineTarget Target, EngineFailure? Failure, MeetingCutPoint At) : SwitchEvent;

    /// <summary>Translate meeting's Between: a new session on the same engine.</summary>
    public sealed record RestartLive(string Label, EngineFailure? Failure) : SwitchEvent;

    public sealed record SessionReady(ulong Id, MeetingCutPoint At) : SwitchEvent;

    public sealed record SessionFailed(ulong Id, EngineFailure Failure) : SwitchEvent;

    public sealed record Dropped(ulong Id, bool Terminal, int Frame) : SwitchEvent;

    /// <summary>A reconnect lost [From, To); To null: it never came back.</summary>
    public sealed record AudioLost(ulong Id, int From, int? To) : SwitchEvent;

    public sealed record QuotaExhausted(MeetingCutPoint At) : SwitchEvent;

    public sealed record WordsArrived : SwitchEvent;

    /// <summary>The old engine's tail landed; the marker moves below it.</summary>
    public sealed record TailFinished(int Turns) : SwitchEvent;

    public sealed record End : SwitchEvent;
}

/// <summary>What the controller must do (Swift <c>MeetingSwitchMachine.Effect</c>).</summary>
public abstract record SwitchEffect
{
    private SwitchEffect()
    {
    }

    public sealed record StartSession(ulong Id, MeetingEngineTarget Target) : SwitchEffect;

    public sealed record CancelSession(ulong Id) : SwitchEffect;

    public sealed record CutTo(ulong Id) : SwitchEffect;

    public sealed record StopCurrent : SwitchEffect;
}

// Port of: MeetingSwitchMachine (Diduny/Core/Providers/MeetingSwitchMachine.swift). Shared by the dictation switch (P5)
// and the meeting switch (P6). No UI, audio, clock or singletons.
/// <summary>The switching rules of ADR-0013 D2.</summary>
public sealed class MeetingSwitchMachine
{
    public const double RoundTripWindow = 3;

    private readonly List<MeetingSwitchMarker> markers = [];
    private readonly List<MeetingEngineSpan> history;
    private Pending? pending;
    private ulong nextId;
    private bool wordsSinceLastMarker;

    /// <summary><see cref="Running"/> starts with session id 1 when live.</summary>
    public MeetingSwitchMachine(MeetingEngineTarget start, string afterStopEngine)
    {
        ArgumentNullException.ThrowIfNull(start);
        Selected = start;
        Running = start;
        AfterStopEngine = start.IsLive ? afterStopEngine : start.Engine;
        RunningId = start.IsLive ? 1 : null;
        nextId = 2;
        history = [new MeetingEngineSpan(start, 0)];
    }

    /// <summary>What the panel highlights.</summary>
    public MeetingEngineTarget Selected { get; private set; }

    /// <summary>What really receives audio.</summary>
    public MeetingEngineTarget Running { get; private set; }

    /// <summary>The session feeding on now; null on Record only.</summary>
    public ulong? RunningId { get; private set; }

    public IReadOnlyList<MeetingSwitchMarker> Markers => markers;

    public EngineFailure? Failure { get; private set; }

    /// <summary>What "Try again" clicks.</summary>
    public MeetingEngineTarget? FailedTarget { get; private set; }

    public MeetingPersistentNote? PersistentNote { get; private set; }

    public IReadOnlyList<MeetingEngineSpan> History => history;

    /// <summary>The engine that transcribes the whole recording after Stop.</summary>
    public string AfterStopEngine { get; set; }

    public bool IsEnded { get; private set; }

    public bool IsConnecting => pending is not null;

    public ulong? PendingId => pending?.Id;

    /// <summary>The target a connecting session will run, null when none connects.</summary>
    public MeetingEngineTarget? PendingTarget => pending?.Target;

    public IReadOnlyList<SwitchEffect> Handle(SwitchEvent switchEvent)
    {
        if (IsEnded)
        {
            return [];
        }

        switch (switchEvent)
        {
            case SwitchEvent.Click click:
                return OnClick(click.Target, click.Failure, click.At);
            case SwitchEvent.RestartLive restart:
                if (!Running.IsLive || pending is not null)
                {
                    return [];
                }

                if (restart.Failure is { } restartFailure)
                {
                    Failure = restartFailure;
                    return [];
                }

                return BeginSession(Running, restart.Label);
            case SwitchEvent.SessionReady ready:
                {
                    if (pending is not { } p || p.Id != ready.Id)
                    {
                        return [];
                    }

                    pending = null;
                    Failure = null;
                    PersistentNote = null;
                    AddSpan(p.Target, ready.At.Frame);
                    AddMarker(p.PairLabel is { } label ? new MeetingSwitchMarker(null, null, label, 0, 0) : new MeetingSwitchMarker(Running, p.Target, null, 0, 0), ready.At);
                    Running = p.Target;
                    RunningId = ready.Id;
                    Selected = p.Target;
                    return [new SwitchEffect.CutTo(ready.Id)];
                }

            case SwitchEvent.SessionFailed failed:
                {
                    if (pending is not { } p || p.Id != failed.Id)
                    {
                        return [];
                    }

                    pending = null;
                    Selected = Running;
                    Failure = failed.Failure;
                    FailedTarget = p.Target;
                    return [];
                }

            case SwitchEvent.Dropped dropped:
                if (dropped.Id != RunningId || !dropped.Terminal)
                {
                    return [];
                }

                if (history[^1].FailedAtFrame is null)
                {
                    history[^1] = history[^1] with { FailedAtFrame = dropped.Frame };
                }

                PersistentNote = MeetingPersistentNote.Offline;
                return [];
            case SwitchEvent.AudioLost lost:
                if (lost.Id != RunningId || lost.From < history[^1].StartFrame)
                {
                    return [];
                }

                if (lost.To is not { } to)
                {
                    if (history[^1].FailedAtFrame is null)
                    {
                        history[^1] = history[^1] with { FailedAtFrame = lost.From };
                    }

                    return [];
                }

                if (to <= lost.From)
                {
                    return [];
                }

                AddSpan(MeetingEngineTarget.AfterStopOnly(AfterStopEngine), lost.From);
                AddSpan(Running, to);
                return [];
            case SwitchEvent.QuotaExhausted quota:
                return OnQuotaExhausted(quota.At);
            case SwitchEvent.WordsArrived:
                wordsSinceLastMarker = true;
                return [];
            case SwitchEvent.TailFinished tail:
                if (markers.Count > 0)
                {
                    markers[^1] = markers[^1] with { AfterTurnCount = Math.Max(markers[^1].AfterTurnCount, tail.Turns) };
                }

                return [];
            case SwitchEvent.End:
                {
                    IsEnded = true;
                    if (pending is not { } p)
                    {
                        return [];
                    }

                    pending = null;
                    Selected = Running;
                    return [new SwitchEffect.CancelSession(p.Id)];
                }

            default:
                return [];
        }
    }

    // MARK: - Clicks

    private List<SwitchEffect> OnClick(MeetingEngineTarget target, EngineFailure? newFailure, MeetingCutPoint point)
    {
        Failure = null;
        FailedTarget = null;
        if (!target.IsLive)
        {
            AfterStopEngine = target.Engine;
        }

        // The running engine died for good: clicking it is the retry.
        if (target == Running && target.IsLive && pending is null && PersistentNote == MeetingPersistentNote.Offline)
        {
            if (newFailure is { } retryFailure)
            {
                Failure = retryFailure;
                FailedTarget = target;
                return [];
            }

            return BeginSession(target, null);
        }

        // A pair restart has the running target too: clicking that target cancels it.
        if (target == Selected && pending?.PairLabel is null && (pending is not null || !target.IsLive || target == Running))
        {
            return [];
        }

        var effects = new List<SwitchEffect>();
        if (pending is { } p)
        {
            effects.Add(new SwitchEffect.CancelSession(p.Id));
            pending = null;
            Selected = Running;
        }

        if (target == Running)
        {
            // Back to where it was: a cancel with no span and no marker.
            return effects;
        }

        if (target.IsLive)
        {
            if (newFailure is { } failure)
            {
                Failure = failure;
                FailedTarget = target;
                return effects;
            }

            effects.AddRange(BeginSession(target, null));
            return effects;
        }

        // Record only: now, with no session.
        if (!Running.IsLive)
        {
            // Only the after-Stop engine changes: no session, no marker.
            Running = target;
            Selected = target;
            history[^1] = history[^1] with { Target = target };
            return effects;
        }

        effects.AddRange(CutToRecordOnly(target, point));
        return effects;
    }

    private List<SwitchEffect> BeginSession(MeetingEngineTarget target, string? pairLabel)
    {
        var id = nextId++;
        pending = new Pending(id, target, pairLabel);
        Selected = target;
        return [new SwitchEffect.StartSession(id, target)];
    }

    private List<SwitchEffect> CutToRecordOnly(MeetingEngineTarget target, MeetingCutPoint point)
    {
        AddSpan(target, point.Frame);
        AddMarker(new MeetingSwitchMarker(Running, target, null, 0, 0), point);
        Running = target;
        RunningId = null;
        Selected = target;
        return [new SwitchEffect.StopCurrent()];
    }

    private List<SwitchEffect> OnQuotaExhausted(MeetingCutPoint point)
    {
        var effects = new List<SwitchEffect>();
        if (pending is { } p && p.Target.Engine == MeetingEngineIds.DidunyCloud)
        {
            effects.Add(new SwitchEffect.CancelSession(p.Id));
            pending = null;
            Selected = Running;
        }

        PersistentNote = MeetingPersistentNote.QuotaMoved;
        // With a switch to another engine on its way, Diduny stops at that cut.
        if (Running.Engine != MeetingEngineIds.DidunyCloud || !Running.IsLive || pending is not null)
        {
            return effects;
        }

        effects.AddRange(CutToRecordOnly(MeetingEngineTarget.AfterStopOnly(AfterStopEngine), point));
        return effects;
    }

    // MARK: - History and markers

    private void AddSpan(MeetingEngineTarget target, int frame) => history.Add(new MeetingEngineSpan(target, frame));

    /// <summary>D7: a live-to-live switch with no words since the last line replaces it; a return to where the last
    /// line came from within 3 s, with no words, leaves no line. Record only with no text yet has nothing to say.</summary>
    private void AddMarker(MeetingSwitchMarker kind, MeetingCutPoint point)
    {
        try
        {
            if (kind.IsSwitch && !wordsSinceLastMarker && markers.Count > 0 && markers[^1] is { IsSwitch: true } last && last.To == kind.From)
            {
                if (kind.To == last.From && point.Elapsed - last.Elapsed < RoundTripWindow)
                {
                    markers.RemoveAt(markers.Count - 1);
                    return;
                }

                if (kind.From!.IsLive && kind.To!.IsLive)
                {
                    kind = kind with { From = last.From };
                    markers.RemoveAt(markers.Count - 1);
                }
            }

            if (kind.IsSwitch)
            {
                if (kind.From!.IsLive && !kind.To!.IsLive && point.Turns == 0)
                {
                    return;
                }

                if (!kind.From.IsLive && kind.To!.IsLive)
                {
                    CloseGap(point.Elapsed);
                }
            }

            var marker = kind with { Elapsed = point.Elapsed, AfterTurnCount = point.Turns };
            if (kind.IsSwitch && kind.From!.IsLive && !kind.To!.IsLive)
            {
                marker = marker with { GapStart = point.Elapsed };
            }

            markers.Add(marker);
        }
        finally
        {
            wordsSinceLastMarker = false;
        }
    }

    private void CloseGap(double elapsed)
    {
        if (markers.Count == 0 || markers[^1].GapStart is null || markers[^1].GapEnd is not null)
        {
            return;
        }

        markers[^1] = markers[^1] with { GapEnd = elapsed };
    }

    private sealed record Pending(ulong Id, MeetingEngineTarget Target, string? PairLabel);
}
