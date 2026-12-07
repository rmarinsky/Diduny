using Diduny.Win.Core.Engines;

namespace Diduny.Win.Core.Meetings.Engine;

/// <summary>Where a meeting starts (Swift <c>RunTimeRouting.meetingStart</c>). <see cref="Refusal"/> set: the meeting
/// does not start (spec 10 §8.2, Local not ready).</summary>
public sealed record MeetingStartRoute(MeetingEngineTarget Start, string AfterStopEngine, StartRefusal? Refusal = null);

/// <summary>The engines a meeting can use (spec 11 section 1.1): the start route, readiness for a switch, live
/// sessions, and the after-Stop engine.</summary>
public interface IMeetingEngines
{
    /// <summary>The Record only engine (after Stop).</summary>
    string RecordOnlyEngine { get; }

    /// <summary>The engine a segment uses (its picker).</summary>
    string EngineFor(MeetingSegment segment);

    MeetingStartRoute RouteStart(MeetingSegment? segment, string? engineOverride);

    /// <summary>Null when the live target may connect now.</summary>
    EngineFailure? Readiness(MeetingEngineTarget target);

    /// <summary>A live engine other than Diduny Cloud; null when it has no live text.</summary>
    ILiveTranscriber? CreateLive(string engine);

    /// <summary>What runs <paramref name="engine"/> after Stop; <see cref="MeetingEngineResolution.None"/> when nothing can.</summary>
    MeetingEngineResolution ResolveAfterStop(string engine);
}

// Port of: the P3 rule (MeetingController.StartAsync before P6): Diduny Cloud live when signed in, usage allows it
// and realtime is on, else Record only on Diduny Cloud. The default when no engine routing is wired (tests, P3).
/// <summary>Diduny Cloud only.</summary>
public sealed class CloudOnlyMeetingEngines(Func<bool> canOfferCloud, Func<bool> realtimeEnabled) : IMeetingEngines
{
    public string RecordOnlyEngine => MeetingEngineIds.DidunyCloud;

    public string EngineFor(MeetingSegment segment) => MeetingEngineIds.DidunyCloud;

    public MeetingStartRoute RouteStart(MeetingSegment? segment, string? engineOverride) =>
        new(canOfferCloud() && realtimeEnabled() && segment != MeetingSegment.RecordOnly
            ? MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud)
            : MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.DidunyCloud), MeetingEngineIds.DidunyCloud);

    public EngineFailure? Readiness(MeetingEngineTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Engine != MeetingEngineIds.DidunyCloud ? EngineFailure.Other
            : canOfferCloud() ? null : EngineFailure.SignedOut;
    }

    public ILiveTranscriber? CreateLive(string engine) => null;

    public MeetingEngineResolution ResolveAfterStop(string engine) =>
        engine == MeetingEngineIds.DidunyCloud && canOfferCloud() ? new MeetingEngineResolution(engine) : MeetingEngineResolution.None;
}

// Port of: RunTimeRouting.meetingStart, MeetingEngineReadiness and the after-Stop resolve
// (Diduny/Core/Providers/RunTimeRouting.swift, Diduny/App/AppDelegate+MeetingEngineSessions.swift).
/// <summary>The meeting engines from Modes › Meeting (<see cref="ModeDefaults"/>), readiness and the live factory.</summary>
public sealed class SettingsMeetingEngines(
    ModeDefaults modes,
    ITranscriptionEngines engines,
    Func<WhisperState> whisper,
    Func<bool> signedIn,
    Func<bool> canOfferCloud,
    Func<bool> realtimeEnabled) : IMeetingEngines
{
    public string RecordOnlyEngine => EngineFor(MeetingSegment.RecordOnly);

    public string EngineFor(MeetingSegment segment) => modes.Selection(segment).ProviderId;

    /// <summary>Spec 11 section 1.1: the segment's engine; Local not ready → refusal; Cloud unavailable → Local if ready,
    /// else Record only. Record only never needs the network at Start.</summary>
    public MeetingStartRoute RouteStart(MeetingSegment? segment, string? engineOverride)
    {
        var afterStop = RecordOnlyEngine;
        var start = segment ?? modes.MeetingStartsIn;
        var engine = engineOverride ?? EngineFor(start);
        if (start == MeetingSegment.RecordOnly)
        {
            return new MeetingStartRoute(MeetingEngineTarget.AfterStopOnly(engineOverride ?? afterStop), engineOverride ?? afterStop);
        }

        if (start == MeetingSegment.ThisPc)
        {
            var local = MeetingEngineTarget.Live(engine);
            return Readiness(local) is null
                ? new MeetingStartRoute(local, afterStop)
                : new MeetingStartRoute(local, afterStop, StartRefusal.LocalEngineNotReady);
        }

        var cloud = MeetingEngineTarget.Live(engine);
        if (realtimeEnabled() && Readiness(cloud) is null)
        {
            return new MeetingStartRoute(cloud, afterStop);
        }

        var localEngine = EngineFor(MeetingSegment.ThisPc);
        var fallback = MeetingEngineTarget.Live(localEngine);
        return Readiness(fallback) is null
            ? new MeetingStartRoute(fallback, afterStop)
            : new MeetingStartRoute(MeetingEngineTarget.AfterStopOnly(afterStop), afterStop);
    }

    public EngineFailure? Readiness(MeetingEngineTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!target.IsLive)
        {
            return null;
        }

        if (target.Engine == MeetingEngineIds.DidunyCloud)
        {
            return !signedIn() ? EngineFailure.SignedOut : canOfferCloud() ? null : EngineFailure.NoQuota;
        }

        // Parakeet is never live (spec 11 section 2.1).
        if (target.Engine == MeetingEngineIds.Parakeet)
        {
            return EngineFailure.Other;
        }

        return MeetingEngineController.Failure(engines.Readiness(target.Engine, SttJob.Meeting), target.Engine);
    }

    public ILiveTranscriber? CreateLive(string engine) =>
        engine == MeetingEngineIds.DidunyCloud ? null : engines.CreateLive(new EngineChoice(engine), SttJob.Meeting);

    /// <summary>The after-Stop engine as it can run now: Diduny Cloud needs the sign-in and quota; a local engine its
    /// model (Parakeet stands in with Whisper, spec 10 §8.4); ElevenLabs its key.</summary>
    public MeetingEngineResolution ResolveAfterStop(string engine)
    {
        if (engine == MeetingEngineIds.DidunyCloud)
        {
            return canOfferCloud() ? new MeetingEngineResolution(engine) : MeetingEngineResolution.None;
        }

        var result = EffectiveEngineResolver.Resolve(
            SttJob.Meeting,
            modes,
            id => engines.Readiness(id, SttJob.Meeting),
            whisper(),
            @override: new JobProviderSelection(engine, engine == MeetingEngineIds.Whisper ? whisper().SelectedDownloaded : null),
            allowsStandIn: true);
        return result.Kind switch
        {
            ResolveKind.Engine => new MeetingEngineResolution(result.EngineId!, result.ModelId),
            ResolveKind.Fallback => new MeetingEngineResolution(result.EngineId!, result.ModelId, IsFallback: true),
            _ => MeetingEngineResolution.None,
        };
    }
}
