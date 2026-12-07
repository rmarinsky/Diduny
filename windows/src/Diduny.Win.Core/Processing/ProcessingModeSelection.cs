using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Processing;

/// <summary>The tray Input › Processing radio items.</summary>
public enum ProcessingMode
{
    Cloud,
    Local,
}

// Port of: MenuBarProcessingModeSelection (Diduny/Features/MenuBar/MenuBarContentView.swift) with the parts of
// ModeEngineRules it uses (useOneEngineForEverything, displayedUniformEngine; Diduny/Core/Providers/ModeEngineRules.swift),
// for the two engines the menu offers: Diduny Cloud and Whisper.
// OPEN-QUESTION: the base has no ModeEngineRules port (spec 11 section 0.2 lists it as P5); when one lands, call it here.
/// <summary>Cloud or Local writes what "Use one engine for everything" writes with Diduny Cloud or Whisper (spec 11 section 9.3).</summary>
public static class ProcessingModeSelection
{
    /// <summary>The checked item; null (no check) while the modes use different engines.</summary>
    public static ProcessingMode? Displayed(SettingsStore settings)
    {
        var modes = new ModeDefaults(settings);
        var dictation = modes.Engine(SttJob.Dictation);
        if (dictation is not (MeetingEngineIds.DidunyCloud or MeetingEngineIds.Whisper))
        {
            return null;
        }

        // Meeting translation is cloud only: it counts for a cloud engine; Files count for an engine on this PC.
        SttJob[] jobs = dictation == MeetingEngineIds.Whisper
            ? [SttJob.DictationTranslation, SttJob.Meeting, SttJob.File]
            : [SttJob.DictationTranslation, SttJob.Meeting, SttJob.MeetingTranslation];
        if (!jobs.All(job => modes.Engine(job) == dictation))
        {
            return null;
        }

        return dictation == MeetingEngineIds.DidunyCloud ? ProcessingMode.Cloud : ProcessingMode.Local;
    }

    /// <summary>
    /// Port of: ModeEngineRules.useOneEngineForEverything: Dictation and Translation always; Translate meeting for the
    /// cloud engine; Files for an engine on this PC; Meeting: "Starts in" (Cloud, or Local for Whisper, which has live
    /// text) and that segment's engine. Other segments and the pair stay.
    /// </summary>
    public static void Select(SettingsStore settings, ProcessingMode mode)
    {
        var modes = new ModeDefaults(settings);
        var engine = mode == ProcessingMode.Cloud ? MeetingEngineIds.DidunyCloud : MeetingEngineIds.Whisper;
        var selection = new JobProviderSelection(engine);
        SttJob[] jobs = mode == ProcessingMode.Cloud
            ? [SttJob.Dictation, SttJob.DictationTranslation, SttJob.MeetingTranslation]
            : [SttJob.Dictation, SttJob.DictationTranslation, SttJob.File];
        foreach (var job in jobs)
        {
            modes.SetSelection(selection, job);
        }

        var segment = mode == ProcessingMode.Cloud ? MeetingSegment.Cloud : MeetingSegment.ThisPc;
        settings.Set(ModeDefaults.MeetingTranscriptModeKey, ModeDefaults.SegmentRawValue(segment));
        modes.SetSelection(selection, segment);
    }

    /// <summary>Port of: AudioDeviceManager.effectiveDeviceUID: the preferred device when it is plugged in, else null (System Default).</summary>
    public static string? EffectiveDeviceId(string? preferred, IEnumerable<string> availableIds) =>
        preferred is not null && availableIds.Contains(preferred) ? preferred : null;
}
