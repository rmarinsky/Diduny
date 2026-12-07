using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Engines;

/// <summary>Downloaded Whisper models (catalog names) and the selected one.</summary>
public sealed record WhisperState(IReadOnlySet<string> Downloaded, string? Selected)
{
    public static readonly WhisperState None = new(new HashSet<string>(), null);

    /// <summary>The selected model when it is downloaded.</summary>
    public string? SelectedDownloaded => Selected is { Length: > 0 } s && Downloaded.Contains(s) ? s : null;
}

public enum ResolveKind
{
    Engine,
    Fallback,
    None,
}

// Port of: EffectiveEngineResolver.Result (Diduny/Core/Providers/EffectiveEngineResolver.swift)
public sealed record ResolveResult(ResolveKind Kind, string? EngineId, string? ModelId, EngineReadiness? Because)
{
    public static ResolveResult Engine(string engine, string? model) => new(ResolveKind.Engine, engine, model, null);

    public static ResolveResult Fallback(string engine, string? model, EngineReadiness because) => new(ResolveKind.Fallback, engine, model, because);

    public static ResolveResult NoEngine(EngineReadiness because) => new(ResolveKind.None, null, null, because);
}

// Port of: EffectiveEngineResolver (Diduny/Core/Providers/EffectiveEngineResolver.swift). Apple Speech is dropped
// (DECISIONS 7): every Mac fallback to Apple Speech is "none" here.
/// <summary>The engine a recording actually runs. Pure over its inputs.</summary>
public static class EffectiveEngineResolver
{
    /// <summary>The override wins over the mode default. A Parakeet V3 mode default that is not ready falls back to
    /// Whisper Large v3 Turbo if downloaded, else the selected downloaded Whisper model, else none.</summary>
    public static ResolveResult Resolve(
        SttJob job,
        ModeDefaults defaults,
        Func<string, EngineReadiness> readiness,
        WhisperState whisper,
        MeetingSegment? segment = null,
        JobProviderSelection? @override = null,
        bool allowsStandIn = false)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        ArgumentNullException.ThrowIfNull(readiness);
        ArgumentNullException.ThrowIfNull(whisper);
        var selection = @override ?? (job == SttJob.Meeting
            ? defaults.Selection(segment ?? defaults.MeetingStartsIn)
            : defaults.Selection(job));
        if (!ProviderDefaultsStore.WindowsEngineIds.Contains(selection.ProviderId))
        {
            return ResolveResult.NoEngine(new EngineReadiness(EngineReadinessState.Unavailable));
        }

        var state = readiness(selection.ProviderId);
        if (state.State == EngineReadinessState.Ready)
        {
            return ResolveResult.Engine(selection.ProviderId, selection.ModelId);
        }

        // An explicit pick never silently changes engine: Start refuses and names Local models.
        if (selection.ProviderId != MeetingEngineIds.Parakeet || !(@override is null || allowsStandIn))
        {
            return ResolveResult.NoEngine(state);
        }

        if (whisper.Downloaded.Contains(WhisperModelCatalog.RecommendedName))
        {
            return ResolveResult.Fallback(MeetingEngineIds.Whisper, WhisperModelCatalog.RecommendedName, state);
        }

        return whisper.SelectedDownloaded is { } selected
            ? ResolveResult.Fallback(MeetingEngineIds.Whisper, selected, state)
            : ResolveResult.NoEngine(state);
    }
}

public enum StartRefusal
{
    /// <summary>"The selected on-device engine isn't ready on this PC…"</summary>
    LocalEngineNotReady,

    /// <summary>"The selected engine isn't available. Check Settings › Providers."</summary>
    EngineUnavailable,

    /// <summary>Signed out with no downloaded Whisper model: the existing signed-out error.</summary>
    SignedOut,
}

// Port of: RunTimeRoute (Diduny/Core/Providers/RunTimeRouting.swift), dictation and voice translation part.
/// <summary>What a dictation or voice translation runs at Start (spec 10 §8.4).</summary>
public sealed record RunTimeRoute(string EngineId, string? ModelId, EngineReadiness? Unavailable)
{
    public EngineChoice Choice => new(EngineId, ModelId);

    public bool IsCloud => EngineId == MeetingEngineIds.DidunyCloud;
}

// Port of: RunTimeRouting (Diduny/Core/Providers/RunTimeRouting.swift)
public static class RunTimeRouting
{
    /// <summary>
    /// 1. An explicit override wins; 2. else the mode default; 3. signed out and Diduny Cloud: Whisper with the
    /// selected downloaded model, else unavailable (signed out; the Mac falls to Apple Speech, dropped);
    /// 4. Parakeet not ready: Turbo, then the selected Whisper model.
    /// </summary>
    public static RunTimeRoute Route(
        SttJob job,
        ModeDefaults defaults,
        Func<string, EngineReadiness> readiness,
        WhisperState whisper,
        bool signedIn,
        JobProviderSelection? @override = null)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        ArgumentNullException.ThrowIfNull(whisper);
        var selection = @override ?? defaults.Selection(job);
        var result = EffectiveEngineResolver.Resolve(job, defaults, readiness, whisper, @override: @override);
        var route = result.Kind == ResolveKind.None
            ? new RunTimeRoute(selection.ProviderId, selection.ModelId, result.Because)
            : new RunTimeRoute(result.EngineId!, result.ModelId, null);

        // Mac baseProvider: signed out, Diduny Cloud runs on the local Whisper model.
        if (!signedIn && route.EngineId == MeetingEngineIds.DidunyCloud)
        {
            return whisper.SelectedDownloaded is { } model
                ? new RunTimeRoute(MeetingEngineIds.Whisper, model, null)
                : route with { Unavailable = new EngineReadiness(EngineReadinessState.SignedOut) };
        }

        return route;
    }

    /// <summary>The Start refusal for an engine that cannot run; null when it can.</summary>
    public static StartRefusal? StartError(RunTimeRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (route.Unavailable is null)
        {
            return null;
        }

        if (route.Unavailable.State == EngineReadinessState.SignedOut && route.IsCloud)
        {
            return StartRefusal.SignedOut;
        }

        return MeetingEngineIds.IsLocal(route.EngineId) ? StartRefusal.LocalEngineNotReady : StartRefusal.EngineUnavailable;
    }

    public enum LocalTranslation
    {
        Whisper,
        DidunyStep,
        SignInNeeded,
    }

    // Port of: JobRequest.whisperTranslationUsable (Diduny/Core/Providers/JobRouter.swift)
    public static bool WhisperTranslationUsable(string? model, string target) =>
        target == "en" && WhisperModelCatalog.Find(model) is { TranslatesToEnglish: true };

    /// <summary>Local Whisper translation into <paramref name="target"/>: Whisper itself where its model can; else Whisper
    /// transcribes and the Diduny text step translates; signed out that step cannot run.</summary>
    public static LocalTranslation LocalTranslationFor(string? model, string target, bool signedIn) =>
        WhisperTranslationUsable(model, target) ? LocalTranslation.Whisper
        : signedIn ? LocalTranslation.DidunyStep
        : LocalTranslation.SignInNeeded;
}
