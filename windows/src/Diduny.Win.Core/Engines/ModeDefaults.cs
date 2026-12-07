using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Engines;

// Port of: JobProviderSelection (Diduny/Core/Providers/ProviderDefaultsStore.swift)
/// <summary>An engine and its model; a null model is the engine's default.</summary>
public sealed record JobProviderSelection(string ProviderId, string? ModelId = null)
{
    public static readonly JobProviderSelection DidunyCloud = new(MeetingEngineIds.DidunyCloud);

    public EngineChoice ToChoice() => new(ProviderId, ModelId);
}

public static class SttJobExtensions
{
    public static readonly IReadOnlyList<SttJob> All =
        [SttJob.Dictation, SttJob.DictationTranslation, SttJob.Meeting, SttJob.MeetingTranslation, SttJob.File];

    /// <summary>The Mac raw value (<c>STTJob.rawValue</c>).</summary>
    public static string RawValue(this SttJob job) => job switch
    {
        SttJob.Dictation => "dictation",
        SttJob.DictationTranslation => "dictationTranslation",
        SttJob.Meeting => "meeting",
        SttJob.MeetingTranslation => "meetingTranslation",
        _ => "file",
    };
}

// Port of: ProviderDefaultsStore (Diduny/Core/Providers/ProviderDefaultsStore.swift)
/// <summary>Per-job default engine and model. Unset or unknown values read as Diduny Cloud.</summary>
public sealed class ProviderDefaultsStore(SettingsStore settings, IReadOnlySet<string>? knownProviderIds = null)
{
    /// <summary>The engines Windows has (Apple Speech is dropped, DECISIONS 7).</summary>
    public static readonly IReadOnlySet<string> WindowsEngineIds = new HashSet<string>(StringComparer.Ordinal)
    {
        MeetingEngineIds.DidunyCloud, MeetingEngineIds.ElevenLabs, MeetingEngineIds.Whisper, MeetingEngineIds.Parakeet,
    };

    private readonly IReadOnlySet<string> known = knownProviderIds ?? WindowsEngineIds;

    public static string StorageKey(SttJob job) => "sttJobDefault." + job.RawValue();

    public JobProviderSelection Selection(SttJob job) => StoredSelection(StorageKey(job)) ?? JobProviderSelection.DidunyCloud;

    public void SetSelection(JobProviderSelection selection, SttJob job) => SetSelection(selection, StorageKey(job));

    /// <summary>The raw stored value of any <c>sttJobDefault.*</c> key; null when unset, unreadable or unknown.</summary>
    public JobProviderSelection? StoredSelection(string key) =>
        settings.GetJobSelection(key) is { } selection && known.Contains(selection.ProviderId) ? selection : null;

    public void SetSelection(JobProviderSelection selection, string key) => settings.SetJobSelection(key, selection);

    /// <summary>Resets every job using <paramref name="providerId"/> to Diduny Cloud; returns those jobs.</summary>
    public IReadOnlyList<SttJob> ResetJobs(string providerId)
    {
        var affected = SttJobExtensions.All.Where(job => Selection(job).ProviderId == providerId).ToList();
        foreach (var job in affected)
        {
            settings.SetJobSelection(StorageKey(job), null);
        }

        return affected;
    }
}

// Port of: ModeDefaults (Diduny/Core/Providers/ModeDefaults.swift). The calendar start (P7) is not ported.
/// <summary>The default engine of each mode. New-install defaults are read-time defaults.</summary>
public sealed class ModeDefaults(SettingsStore settings, IReadOnlySet<string>? knownProviderIds = null)
{
    public const string MeetingTranscriptModeKey = "meetingTranscriptMode";

    private readonly ProviderDefaultsStore store = new(settings, knownProviderIds);

    /// <summary>The Mac raw value of a segment, so both apps write the same keys.</summary>
    public static string SegmentRawValue(MeetingSegment segment) => segment switch
    {
        MeetingSegment.ThisPc => "thisMac",
        MeetingSegment.Cloud => "cloud",
        _ => "recordOnly",
    };

    public static string StorageKey(MeetingSegment segment) => "sttJobDefault.meeting." + SegmentRawValue(segment);

    /// <summary>
    /// New-install value of a mode. Files default to Parakeet on the Mac; on Windows Parakeet is not shipped
    /// (OPEN-QUESTION Q20), so files run on Whisper Large v3 Turbo (spec 14 sections 6.1 and 15.1, Q90).
    /// </summary>
    public static string NewInstallEngine(SttJob job) => job == SttJob.File ? MeetingEngineIds.Whisper : MeetingEngineIds.DidunyCloud;

    /// <summary>The new-install selection of a mode: the Files job names its Whisper model (<c>ggml-large-v3-turbo</c>).</summary>
    public static JobProviderSelection NewInstallSelection(SttJob job) =>
        job == SttJob.File ? new JobProviderSelection(MeetingEngineIds.Whisper, Whisper.WhisperModelCatalog.RecommendedName) : new JobProviderSelection(NewInstallEngine(job));

    public static string NewInstallEngine(MeetingSegment segment) =>
        segment == MeetingSegment.Cloud ? MeetingEngineIds.DidunyCloud : MeetingEngineIds.Whisper;

    public MeetingSegment MeetingStartsIn => settings.GetString(MeetingTranscriptModeKey) switch
    {
        "thisMac" => MeetingSegment.ThisPc,
        "recordOnly" => MeetingSegment.RecordOnly,
        _ => MeetingSegment.Cloud,
    };

    /// <summary>The stored selection, or the new-install default. <see cref="SttJob.Meeting"/> reads "Starts in".</summary>
    public JobProviderSelection Selection(SttJob job) =>
        job == SttJob.Meeting
            ? Selection(MeetingStartsIn)
            : store.StoredSelection(ProviderDefaultsStore.StorageKey(job)) ?? NewInstallSelection(job);

    public JobProviderSelection Selection(MeetingSegment segment) =>
        store.StoredSelection(StorageKey(segment)) ?? new JobProviderSelection(NewInstallEngine(segment));

    public string Engine(SttJob job) => Selection(job).ProviderId;

    /// <summary>Sets a mode's engine. For <see cref="SttJob.Meeting"/> it edits the current "Starts in" segment.</summary>
    public void SetSelection(JobProviderSelection selection, SttJob job) =>
        store.SetSelection(selection, job == SttJob.Meeting ? StorageKey(MeetingStartsIn) : ProviderDefaultsStore.StorageKey(job));

    public void SetSelection(JobProviderSelection selection, MeetingSegment segment) => store.SetSelection(selection, StorageKey(segment));

    /// <summary>Key removal: modes on <paramref name="engine"/> go back to their new-install default. Returns the
    /// keys reset.</summary>
    public IReadOnlyList<string> ResetModes(string engine)
    {
        IEnumerable<string> keys =
        [
            .. new[] { SttJob.Dictation, SttJob.DictationTranslation, SttJob.MeetingTranslation, SttJob.File }.Select(ProviderDefaultsStore.StorageKey),
            .. new[] { MeetingSegment.ThisPc, MeetingSegment.Cloud, MeetingSegment.RecordOnly }.Select(StorageKey),
        ];
        var affected = keys.Where(key => store.StoredSelection(key)?.ProviderId == engine).ToList();
        foreach (var key in affected)
        {
            settings.SetJobSelection(key, null);
        }

        return affected;
    }
}
