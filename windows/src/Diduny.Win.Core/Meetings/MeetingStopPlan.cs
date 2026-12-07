using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Meetings;

// Port of: EngineID raw values (Diduny/Core/Providers/EngineCapabilities.swift). v1 runs only Diduny Cloud.
public static class MeetingEngineIds
{
    public const string DidunyCloud = "diduny-cloud";
    public const string ElevenLabs = "elevenlabs";
    public const string Whisper = "local-whisper";
    public const string Parakeet = "parakeet-v3";
    public const string AppleSpeech = "apple-speech";

    public static bool IsLocal(string engine) => engine is not (DidunyCloud or ElevenLabs);
}

public enum MeetingSegment
{
    ThisPc,
    Cloud,
    RecordOnly,
}

// Port of: MeetingEngineTarget (Diduny/Core/Providers/MeetingSwitchMachine.swift)
/// <summary>What a meeting's audio feeds: a live engine, or nothing until Stop.</summary>
public sealed record MeetingEngineTarget(string Engine, bool IsLive)
{
    public static MeetingEngineTarget Live(string engine) => new(engine, true);

    public static MeetingEngineTarget AfterStopOnly(string engine) => new(engine, false);

    public MeetingSegment Segment => !IsLive ? MeetingSegment.RecordOnly
        : MeetingEngineIds.IsLocal(Engine) ? MeetingSegment.ThisPc : MeetingSegment.Cloud;
}

// Port of: MeetingEngineSpan, MeetingEngineHistory (Diduny/Core/Providers/MeetingSwitchMachine.swift)
/// <summary>One stretch of the recording on one target. <paramref name="FailedAtFrame"/>: a terminal failure inside it.</summary>
public sealed record MeetingEngineSpan(MeetingEngineTarget Target, int StartFrame, int? FailedAtFrame = null);

// Port of: EffectiveEngineResolver.Result (Diduny/Core/Providers/EffectiveEngineResolver.swift)
/// <summary>The engine a recording actually runs; <see cref="Engine"/> null = nothing can run.</summary>
public sealed record MeetingEngineResolution(string? Engine, string? ModelId = null, bool IsFallback = false)
{
    public static readonly MeetingEngineResolution None = new(Engine: null);
}

// Port of: TranslatePart (Diduny/Core/Providers/MeetingStopPlan.swift)
public abstract record MeetingTranscriptPart
{
    private MeetingTranscriptPart()
    {
    }

    public sealed record LiveText(string Text) : MeetingTranscriptPart;

    public sealed record AfterStop(AudioTrimRange? Range, string Engine) : MeetingTranscriptPart;
}

// Port of: MeetingStopPlan (Diduny/Core/Providers/MeetingStopPlan.swift). The stopLine texts are UI (P6 engine switch):
// the app words them from Reason and the engine.
/// <summary>What Stop does with a meeting (ADR-0013 D3). Pure over the history and the after-Stop engine.</summary>
public abstract record MeetingStopPlan
{
    private MeetingStopPlan()
    {
    }

    public enum PlanReason
    {
        Mixed,
        LiveDraft,
        RecordOnly,
        LiveTextRejected,
    }

    public sealed record KeepLiveText(string Engine) : MeetingStopPlan;

    public sealed record WholeRecording(string Engine, string? ModelId, PlanReason Reason) : MeetingStopPlan;

    /// <summary>Cloud live text stays; only the audio without it goes to <paramref name="Engine"/>, in time order.</summary>
    public sealed record Parts(IReadOnlyList<MeetingTranscriptPart> Items, string Engine, string? ModelId) : MeetingStopPlan
    {
        public bool Equals(Parts? other) =>
            other is not null && Engine == other.Engine && ModelId == other.ModelId && Items.SequenceEqual(other.Items);

        public override int GetHashCode() => HashCode.Combine(Engine, ModelId, Items.Count);
    }

    public sealed record SaveOnly : MeetingStopPlan;

    /// <summary>Where the live texts sit. Unusable offsets (skipped chunks) redo the whole recording.</summary>
    public sealed record AudioInfo(IReadOnlyDictionary<int, string> LiveTexts, int TotalFrames, double SampleRate = 16000, int SkippedChunks = 0);

    public static MeetingStopPlan Plan(
        IReadOnlyList<MeetingEngineSpan> history,
        string recordOnlyEngine,
        Func<string, MeetingEngineResolution> resolve,
        bool liveTextAccepted,
        bool hasLiveText = true,
        AudioInfo? audio = null)
    {
        if (history.Count == 0)
        {
            return new SaveOnly();
        }

        var last = history[^1];
        var single = history.Count == 1;
        var clean = single && last.FailedAtFrame is null;
        if (clean && last.Target.IsLive && last.Target.Segment == MeetingSegment.Cloud && liveTextAccepted)
        {
            return new KeepLiveText(last.Target.Engine);
        }

        var reason = !clean ? PlanReason.Mixed
            : !last.Target.IsLive ? PlanReason.RecordOnly
            : last.Target.Segment == MeetingSegment.ThisPc ? PlanReason.LiveDraft : PlanReason.LiveTextRejected;

        (string Engine, string? Model)? Runnable(string engine) =>
            resolve(engine) is { Engine: { } id } r ? (id, r.ModelId) : null;

        (string Engine, string? Model)? chosen;
        if (last.Target.IsLive && last.Target.Segment == MeetingSegment.Cloud)
        {
            // Only that engine itself; with nothing to run, a single span's text stays.
            var resolution = resolve(last.Target.Engine);
            if (resolution is { Engine: { } id, IsFallback: false })
            {
                chosen = (id, resolution.ModelId);
            }
            else if (single && hasLiveText)
            {
                return new KeepLiveText(last.Target.Engine);
            }
            else
            {
                chosen = null;
            }
        }
        else if (last.Target.IsLive)
        {
            // Local: on this PC only. Its own engine, else a local Record only engine, else the best ready one.
            var candidates = new List<string> { last.Target.Engine };
            if (MeetingEngineIds.IsLocal(recordOnlyEngine))
            {
                candidates.Add(recordOnlyEngine);
            }

            candidates.AddRange([MeetingEngineIds.Parakeet, MeetingEngineIds.Whisper, MeetingEngineIds.AppleSpeech]);
            chosen = candidates.Select(Runnable).FirstOrDefault(c => c is { } value && MeetingEngineIds.IsLocal(value.Engine));
        }
        else
        {
            chosen = Runnable(last.Target.Engine);
        }

        if (chosen is not { } pick)
        {
            return new SaveOnly();
        }

        if (audio is not null && BuildParts(history, audio, liveTextAccepted, pick.Engine) is { } parts)
        {
            return parts.Any(p => p is MeetingTranscriptPart.AfterStop)
                ? new Parts(parts, pick.Engine, pick.Model)
                : new KeepLiveText(last.Target.Engine);
        }

        return new WholeRecording(pick.Engine, pick.Model, reason);
    }

    /// <summary>Cloud live text per span, and the engine for every stretch without it; adjacent stretches join.
    /// Null when no cloud text is kept or the offsets are unusable.</summary>
    private static List<MeetingTranscriptPart>? BuildParts(IReadOnlyList<MeetingEngineSpan> history, AudioInfo audio, bool lastAccepted, string engine)
    {
        if (audio.SkippedChunks != 0 || audio.SampleRate <= 0 || audio.TotalFrames <= 0)
        {
            return null;
        }

        var parts = new List<MeetingTranscriptPart>();
        var keptText = false;
        double Seconds(int frame) => frame / audio.SampleRate;
        void AddAudio(int start, int end)
        {
            if (end <= start)
            {
                return;
            }

            if (parts.Count > 0 && parts[^1] is MeetingTranscriptPart.AfterStop { Range: { } range } && range.EndSeconds == Seconds(start))
            {
                parts[^1] = new MeetingTranscriptPart.AfterStop(new AudioTrimRange { StartSeconds = range.StartSeconds, EndSeconds = Seconds(end) }, engine);
            }
            else
            {
                parts.Add(new MeetingTranscriptPart.AfterStop(new AudioTrimRange { StartSeconds = Seconds(start), EndSeconds = Seconds(end) }, engine));
            }
        }

        for (var index = 0; index < history.Count; index++)
        {
            var span = history[index];
            var end = index + 1 < history.Count ? history[index + 1].StartFrame : audio.TotalFrames;
            if (end <= span.StartFrame)
            {
                continue;
            }

            var rejected = index == history.Count - 1 && !lastAccepted;
            if (!span.Target.IsLive || span.Target.Segment != MeetingSegment.Cloud || rejected)
            {
                AddAudio(span.StartFrame, end);
                continue;
            }

            if (audio.LiveTexts.TryGetValue(index, out var text) && text.Length > 0)
            {
                parts.Add(new MeetingTranscriptPart.LiveText(text));
                keptText = true;
            }

            if (span.FailedAtFrame is { } failed)
            {
                AddAudio(Math.Max(failed, span.StartFrame), end);
            }
        }

        return keptText ? parts : null;
    }

    // Port of: AppDelegate+MeetingRecording.shouldAcceptRealtimeTranscript
    /// <summary>
    /// Keep the live text when it is not empty and either the <c>finished</c> signal arrived, the meeting is shorter
    /// than 30 s, or the trimmed text has at least 120 characters (short recordings often stop before the finished
    /// frame; a tiny unfinished text of a long meeting is partial).
    /// </summary>
    public static bool ShouldAcceptRealtimeTranscript(string text, double durationSeconds, bool didReceiveFinalization)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        if (didReceiveFinalization || durationSeconds < 30)
        {
            return true;
        }

        return trimmed.Length >= 120;
    }
}
