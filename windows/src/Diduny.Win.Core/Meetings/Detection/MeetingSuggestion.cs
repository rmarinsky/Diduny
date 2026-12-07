using Diduny.Win.Core.Engines;

namespace Diduny.Win.Core.Meetings.Detection;

// Port of: MeetingPromptDefaults (Diduny/Features/EdgeCommandPanel/EdgeCommandPanelModel.swift)
/// <summary>What the prompt reads from Settings › Modes › Meeting: "Starts in" and each segment's engine.</summary>
public sealed record MeetingPromptDefaults(MeetingSegment StartsIn, IReadOnlyDictionary<MeetingSegment, string> Engines)
{
    /// <summary>Modes defaults: Cloud; Local Whisper, Cloud Diduny Cloud, Record only Whisper.</summary>
    public static readonly MeetingPromptDefaults Standard = new(
        MeetingSegment.Cloud,
        new Dictionary<MeetingSegment, string>
        {
            [MeetingSegment.ThisPc] = MeetingEngineIds.Whisper,
            [MeetingSegment.Cloud] = MeetingEngineIds.DidunyCloud,
            [MeetingSegment.RecordOnly] = MeetingEngineIds.Whisper,
        });

    public static readonly IReadOnlyList<MeetingSegment> Segments = [MeetingSegment.ThisPc, MeetingSegment.Cloud, MeetingSegment.RecordOnly];

    /// <summary>Settings › Modes today (Windows <see cref="ModeDefaults"/>).</summary>
    public static MeetingPromptDefaults From(ModeDefaults modes)
    {
        ArgumentNullException.ThrowIfNull(modes);
        return new MeetingPromptDefaults(modes.MeetingStartsIn, Segments.ToDictionary(s => s, s => modes.Selection(s).ProviderId));
    }

    public string Engine(MeetingSegment segment) =>
        Engines.TryGetValue(segment, out var engine) ? engine
        : Standard.Engines.TryGetValue(segment, out var standard) ? standard
        : MeetingEngineIds.DidunyCloud;
}

// Port of: MeetingPromptStart
/// <summary>The meeting the prompt starts: its segment and that segment's engine.</summary>
public sealed record MeetingPromptStart(MeetingSegment Segment, string Engine)
{
    /// <summary>The start request for <see cref="MeetingController"/> (spec 11 section 7.4).</summary>
    public MeetingStartRequest ToRequest() => new(MeetingKind.Meeting, Segment, Engine);
}

// Port of: MeetingSuggestion (Diduny/Features/EdgeCommandPanel/EdgeCommandPanelModel.swift)
/// <summary>One prompt: a segment and engine pick that apply to this meeting only (never written to Settings).</summary>
public sealed record MeetingSuggestion(
    Guid CallId,
    MeetingPromptDefaults Defaults,
    MeetingSegment SelectedSegment,
    bool IsCloudAvailable,
    IReadOnlyDictionary<MeetingSegment, string> PickedEngines)
{
    public string Engine => PickedEngines.TryGetValue(SelectedSegment, out var picked) ? picked : Defaults.Engine(SelectedSegment);

    /// <summary>Field label "Transcript after Stop" instead of "Engine".</summary>
    public bool IsEngineAfterStop => SelectedSegment == MeetingSegment.RecordOnly;

    public MeetingPromptStart Start => new(SelectedSegment, Engine);

    public bool IsSelectable(MeetingSegment segment) => segment != MeetingSegment.Cloud || IsCloudAvailable;

    /// <summary>Initial segment = "Starts in"; Cloud unavailable → Local; Local not ready → Record only (spec 11
    /// section 7.4; the Mac has only the Cloud rule).</summary>
    public static MeetingSuggestion Resolve(Guid callId, MeetingPromptDefaults defaults, bool cloudAvailable, bool localReady = true)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        var segment = defaults.StartsIn == MeetingSegment.Cloud && !cloudAvailable ? MeetingSegment.ThisPc : defaults.StartsIn;
        if (segment == MeetingSegment.ThisPc && !localReady)
        {
            segment = MeetingSegment.RecordOnly;
        }

        return new MeetingSuggestion(callId, defaults, segment, cloudAvailable, new Dictionary<MeetingSegment, string>());
    }
}

// Port of: the meeting suggestion part of EdgeCommandPanelModel (Diduny/Features/EdgeCommandPanel/EdgeCommandPanelModel.swift)
/// <summary>The prompt that shows now, if any. UI thread only.</summary>
public sealed class MeetingPromptModel
{
    public MeetingSuggestion? Suggestion { get; private set; }

    public void Present(MeetingSuggestion suggestion) => Suggestion = suggestion;

    public bool SelectSegment(MeetingSegment segment)
    {
        if (Suggestion is not { } suggestion || !suggestion.IsSelectable(segment))
        {
            return false;
        }

        Suggestion = suggestion with { SelectedSegment = segment };
        return true;
    }

    public void SelectEngine(string engine)
    {
        if (Suggestion is not { } suggestion)
        {
            return;
        }

        var picked = new Dictionary<MeetingSegment, string>(suggestion.PickedEngines) { [suggestion.SelectedSegment] = engine };
        Suggestion = suggestion with { PickedEngines = picked };
    }

    /// <summary>The suggestion to start, once: a second Start of the same prompt returns null.</summary>
    public MeetingSuggestion? ConsumeStart(Guid callId)
    {
        if (Suggestion?.CallId != callId)
        {
            return null;
        }

        var suggestion = Suggestion;
        Suggestion = null;
        return suggestion;
    }

    public bool Dismiss(Guid callId)
    {
        if (Suggestion?.CallId != callId)
        {
            return false;
        }

        Suggestion = null;
        return true;
    }
}

/// <summary>One engine row of the prompt's Engine menu.</summary>
public sealed record PromptEngineRow(string Engine, bool IsEnabled, bool IsLocalGroup);

// Port of: MeetingPanelState engine groups / resolved engine / isFieldStatic
// (Diduny/Features/DictationOverlay/MeetingLiveContent.swift), without Apple Speech (DECISIONS 7).
/// <summary>The engine field of the prompt for one segment: rows, the engine shown, static or a menu.</summary>
public sealed record PromptEngineField(IReadOnlyList<PromptEngineRow> Rows, string Engine, bool IsStatic)
{
    public static PromptEngineField For(MeetingSegment segment, string picked, Func<string, EngineReadiness> readiness)
    {
        ArgumentNullException.ThrowIfNull(readiness);

        // Hidden: a key engine without a key, an engine this PC cannot run.
        bool Offered(string id) => readiness(id).State is not (EngineReadinessState.NeedsKey or EngineReadinessState.UnsupportedHardware);
        bool Usable(string id) => readiness(id).State switch
        {
            EngineReadinessState.Ready => true,
            EngineReadinessState.NotDownloaded => id == MeetingEngineIds.Parakeet,
            _ => false,
        };

        (bool Local, string[] Engines)[] groups = segment switch
        {
            MeetingSegment.ThisPc => [(true, [MeetingEngineIds.Whisper])],
            MeetingSegment.Cloud => [(false, [MeetingEngineIds.DidunyCloud, MeetingEngineIds.ElevenLabs])],
            _ =>
            [
                (true, [MeetingEngineIds.Whisper, MeetingEngineIds.Parakeet]),
                (false, [MeetingEngineIds.DidunyCloud, MeetingEngineIds.ElevenLabs]),
            ],
        };
        var rows = groups
            .SelectMany(g => g.Engines.Where(Offered).Select(id => new PromptEngineRow(id, Usable(id), g.Local)))
            .ToList();
        var all = rows.Select(r => r.Engine).ToList();
        var engine = all.Contains(picked) ? picked
            : segment == MeetingSegment.RecordOnly && picked == MeetingEngineIds.Parakeet ? MeetingEngineIds.Whisper
            : all.FirstOrDefault() ?? picked;
        return new PromptEngineField(rows, engine, rows.Count <= 1);
    }
}
