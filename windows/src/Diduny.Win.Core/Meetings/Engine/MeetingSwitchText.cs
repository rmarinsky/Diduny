using System.Globalization;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Switch;

namespace Diduny.Win.Core.Meetings.Engine;

/// <summary>A name the panel shows: a segment's ("Cloud") when the segment changed, else the engine's.</summary>
public sealed record MeetingName(MeetingSegment? Segment, string? Engine)
{
    public static MeetingName Of(MeetingSegment segment) => new(segment, null);

    public static MeetingName OfEngine(string engine) => new(null, engine);
}

public enum MeetingLineAction
{
    None,
    TryAgain,
    UseLocal,
    UseCloud,
}

/// <summary>A warning or switch-failure line under the segments (spec 11 section 2.2). <see cref="Key"/> is a resw key;
/// <see cref="Current"/> fills its <c>{0}</c>.</summary>
public sealed record MeetingPanelLine(string Key, MeetingName? Current, MeetingLineAction Action);

/// <summary>A panel-only marker ("06:22 · switched to Cloud") after <see cref="AfterTurnCount"/> turns, with its gap note.
/// Never saved, never copied.</summary>
public sealed record MeetingPanelMarker(
    string Key,
    string Time,
    MeetingName? Name,
    string? PairLabel,
    int AfterTurnCount,
    string? GapKey,
    string? GapLength);

/// <summary>The stop line under the progress row: a resw key with the engine names for its <c>{0}</c> and <c>{1}</c>.</summary>
public sealed record MeetingStopLine(string Key, IReadOnlyList<MeetingName> Names);

/// <summary>The resw keys of the meeting engine switch (prefix <c>MeetingEngine_</c>; the dictation switch's
/// <c>Live_Switch*</c> failure lines are shared).</summary>
public static class MeetingEngineKeys
{
    public const string LineNoInternetRecording = "MeetingEngine_LineNoInternetRecording";
    public const string LineQuotaMoved = "MeetingEngine_LineQuotaMoved";
    public const string LineOffline = "MeetingEngine_LineOffline";
    public const string LineBattery = "MeetingEngine_LineBattery";
    public const string LinkTryAgain = "MeetingEngine_LinkTryAgain";
    public const string LinkUseLocal = "MeetingEngine_LinkUseLocal";
    public const string LinkUseCloud = "MeetingEngine_LinkUseCloud";
    public const string MarkerSwitched = "MeetingEngine_MarkerSwitched";
    public const string MarkerNow = "MeetingEngine_MarkerNow";
    public const string GapOpen = "MeetingEngine_GapOpen";
    public const string GapClosed = "MeetingEngine_GapClosed";
    public const string SegmentLocal = "MeetingEngine_SegmentLocal";
    public const string SegmentCloud = "MeetingEngine_SegmentCloud";
    public const string SegmentRecordOnly = "MeetingEngine_SegmentRecordOnly";
    public const string NoSpeakerLabels = "MeetingEngine_NoSpeakerLabels";
    public const string PreviewUnavailable = "MeetingEngine_PreviewUnavailable";
    public const string StopPartsPc = "MeetingEngine_StopPartsPc";
    public const string StopPartsCloud = "MeetingEngine_StopPartsCloud";
    public const string StopEndedPc = "MeetingEngine_StopEndedPc";
    public const string StopEndedCloud = "MeetingEngine_StopEndedCloud";
    public const string StopChangedPc = "MeetingEngine_StopChangedPc";
    public const string StopChangedCloud = "MeetingEngine_StopChangedCloud";
    public const string StopPreviewPc = "MeetingEngine_StopPreviewPc";
    public const string StopPreviewCloud = "MeetingEngine_StopPreviewCloud";
    public const string StopRecordOnlyPc = "MeetingEngine_StopRecordOnlyPc";
    public const string StopRecordOnlyCloud = "MeetingEngine_StopRecordOnlyCloud";
    public const string PartNotTranscribed = "MeetingEngine_PartNotTranscribed";

    public const string SwitchFailed = "Live_SwitchFailed";
    public const string SwitchNoInternet = "Live_SwitchNoInternet";
    public const string SwitchNoModel = "Live_SwitchNoModel";
    public const string SwitchNoQuota = "Live_SwitchNoQuota";
    public const string SwitchSignedOut = "Live_SwitchSignedOut";
    public const string SwitchNeedsKey = "Live_SwitchNeedsKey";

    public static string Segment(MeetingSegment segment) => segment switch
    {
        MeetingSegment.ThisPc => SegmentLocal,
        MeetingSegment.Cloud => SegmentCloud,
        _ => SegmentRecordOnly,
    };
}

// Port of: MeetingSwitchText (Diduny/Features/DictationOverlay/MeetingSwitchText.swift) and MeetingStopPlan.stopLine
// (Diduny/Core/Providers/MeetingStopPlan.swift). Core has no UI strings: it returns resw keys and names.
public static class MeetingSwitchText
{
    /// <summary>06:22, or 1:06:22 past an hour.</summary>
    public static string Clock(double seconds)
    {
        var total = Math.Max((int)seconds, 0);
        var time = (total / 60 % 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (total % 60).ToString("00", CultureInfo.InvariantCulture);
        return total >= 3600 ? (total / 3600).ToString(CultureInfo.InvariantCulture) + ":" + time : time;
    }

    /// <summary>A segment's name when the segment changed, the engine's inside one, the engine's in Translate meeting.</summary>
    public static MeetingName Name(MeetingEngineTarget target, MeetingEngineTarget? from, bool translateMeeting)
    {
        ArgumentNullException.ThrowIfNull(target);
        return translateMeeting || from?.Segment == target.Segment ? MeetingName.OfEngine(target.Engine) : MeetingName.Of(target.Segment);
    }

    public static MeetingPanelMarker Marker(MeetingSwitchMarker marker, bool translateMeeting)
    {
        ArgumentNullException.ThrowIfNull(marker);
        var time = Clock(marker.Elapsed);
        var (gapKey, gapLength) = GapNote(marker);
        return marker.PairLabel is { } label
            ? new MeetingPanelMarker(MeetingEngineKeys.MarkerNow, time, null, label, marker.AfterTurnCount, gapKey, gapLength)
            : new MeetingPanelMarker(MeetingEngineKeys.MarkerSwitched, time, Name(marker.To!, marker.From, translateMeeting), null, marker.AfterTurnCount, gapKey, gapLength);
    }

    public static (string? Key, string? Length) GapNote(MeetingSwitchMarker marker)
    {
        ArgumentNullException.ThrowIfNull(marker);
        if (marker.GapStart is not { } start)
        {
            return (null, null);
        }

        return marker.GapEnd is { } end ? (MeetingEngineKeys.GapClosed, Clock(end - start)) : (MeetingEngineKeys.GapOpen, null);
    }

    /// <summary>The switch-failure or note line; else the battery line for a live Local segment (Windows, spec 11 §2.2).
    /// The Mac "Use Apple Speech" and "Use ElevenLabs" links are dropped on Windows.</summary>
    public static MeetingPanelLine? Line(MeetingSwitchMachine machine, bool translateMeeting, bool onBattery = false, bool cloudAvailable = false, bool localReady = false)
    {
        ArgumentNullException.ThrowIfNull(machine);
        var current = Name(machine.Running, null, translateMeeting);
        var tryAgain = machine.FailedTarget is null ? MeetingLineAction.None : MeetingLineAction.TryAgain;
        switch (machine.Failure)
        {
            case EngineFailure.NoInternet:
                return machine.Running.IsLive
                    ? new MeetingPanelLine(MeetingEngineKeys.SwitchNoInternet, current, tryAgain)
                    : new MeetingPanelLine(MeetingEngineKeys.LineNoInternetRecording, null, tryAgain);
            case EngineFailure.NoModel:
                return new MeetingPanelLine(MeetingEngineKeys.SwitchNoModel, current, MeetingLineAction.None);
            case EngineFailure.NoQuota:
                return new MeetingPanelLine(MeetingEngineKeys.SwitchNoQuota, current, MeetingLineAction.None);
            case EngineFailure.SignedOut:
                return new MeetingPanelLine(MeetingEngineKeys.SwitchSignedOut, current, MeetingLineAction.None);
            case EngineFailure.NeedsKey:
                return new MeetingPanelLine(MeetingEngineKeys.SwitchNeedsKey, current, MeetingLineAction.None);
            case EngineFailure.TimedOut or EngineFailure.Other:
                return new MeetingPanelLine(MeetingEngineKeys.SwitchFailed, current, tryAgain);
            default:
                break;
        }

        switch (machine.PersistentNote)
        {
            case MeetingPersistentNote.QuotaMoved:
                return new MeetingPanelLine(MeetingEngineKeys.LineQuotaMoved, null, MeetingLineAction.None);
            case MeetingPersistentNote.Offline when machine.Running.Segment == MeetingSegment.Cloud:
                return new MeetingPanelLine(MeetingEngineKeys.LineOffline, null, translateMeeting || !localReady ? MeetingLineAction.None : MeetingLineAction.UseLocal);
            default:
                break;
        }

        return onBattery && machine.Running.IsLive && machine.Running.Segment == MeetingSegment.ThisPc
            ? new MeetingPanelLine(MeetingEngineKeys.LineBattery, null, cloudAvailable ? MeetingLineAction.UseCloud : MeetingLineAction.None)
            : null;
    }

    /// <summary>The hand-off text after Stop. Null keeps the plain line. <paramref name="mode"/>: the segment the meeting
    /// ended in when it differs from where it started.</summary>
    public static MeetingStopLine? StopLine(MeetingStopPlan plan, string? preview, MeetingSegment? mode = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        static bool OnThisPc(string engine) => engine != MeetingEngineIds.DidunyCloud && engine != MeetingEngineIds.ElevenLabs;
        switch (plan)
        {
            case MeetingStopPlan.Parts parts:
                return new MeetingStopLine(OnThisPc(parts.Engine) ? MeetingEngineKeys.StopPartsPc : MeetingEngineKeys.StopPartsCloud, [MeetingName.OfEngine(parts.Engine)]);
            case MeetingStopPlan.WholeRecording whole:
                {
                    var name = MeetingName.OfEngine(whole.Engine);
                    var pc = OnThisPc(whole.Engine);
                    return whole.Reason switch
                    {
                        MeetingStopPlan.PlanReason.Mixed when mode is { } ended =>
                            new MeetingStopLine(pc ? MeetingEngineKeys.StopEndedPc : MeetingEngineKeys.StopEndedCloud, [MeetingName.Of(ended), name]),
                        MeetingStopPlan.PlanReason.Mixed =>
                            new MeetingStopLine(pc ? MeetingEngineKeys.StopChangedPc : MeetingEngineKeys.StopChangedCloud, [name]),
                        MeetingStopPlan.PlanReason.LiveDraft or MeetingStopPlan.PlanReason.LiveTextRejected =>
                            new MeetingStopLine(pc ? MeetingEngineKeys.StopPreviewPc : MeetingEngineKeys.StopPreviewCloud, [preview is { } p ? MeetingName.OfEngine(p) : name, name]),
                        _ => new MeetingStopLine(pc ? MeetingEngineKeys.StopRecordOnlyPc : MeetingEngineKeys.StopRecordOnlyCloud, [name]),
                    };
                }

            default:
                return null;
        }
    }
}
