using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Library.Versions;

// Port of: TranscribeFacts (Diduny/Features/RecordingsLibrary/TranscribeChoice.swift)
/// <summary>
/// What this PC has, read once when the chooser draws. Windows drops the Apple silicon, Apple Speech and speaker-model
/// facts (spec 12 section 9.3): Parakeet runs only when it shipped (Q20), and local labels are only Me / Others from a
/// meeting's tracks file.
/// </summary>
public sealed record TranscribeFacts(
    bool ParakeetSupported,
    IReadOnlySet<TranscribeChoice.PcModel> Downloaded,
    bool ElevenLabsKey,
    bool MeAndOthersAvailable);

// Port of: TranscribeChoice (Diduny/Features/RecordingsLibrary/TranscribeChoice.swift)
/// <summary>The "Make a transcript" choice in the detail: where, which model or service, speaker labels.</summary>
public sealed record TranscribeChoice
{
    public enum Place
    {
        Pc,
        Cloud,
    }

    /// <summary>Mac <c>MacModel</c> without Apple Speech.</summary>
    public enum PcModel
    {
        Parakeet,
        WhisperTurbo,
        WhisperLarge,
    }

    public enum CloudService
    {
        Diduny,
        ElevenLabs,
    }

    /// <summary>A line under the switch after the choice changed something by itself.</summary>
    public enum ChoiceNote
    {
        ModelChangedForLabels,
        LabelsOffForModel,
    }

    public enum BlockerKind
    {
        /// <summary>Not on this PC (Parakeet before it ships).</summary>
        NotOnThisPc,
        Download,
    }

    public sealed record Blocker(BlockerKind Kind, PcModel? Model = null);

    /// <param name="SpeakerLabels">Per-run local labels; null for cloud runs (the service labels by itself).</param>
    public sealed record Run(MeetingQueueAction Action, string Engine, string? WhisperModel, bool? SpeakerLabels);

    public required Place Where { get; init; }

    public required PcModel Pc { get; init; }

    public required CloudService Cloud { get; init; }

    public required bool Labels { get; init; }

    public ChoiceNote? Note { get; init; }

    public static bool CanLabelSpeakers(PcModel model) => model is PcModel.WhisperTurbo or PcModel.WhisperLarge;

    public static string? WhisperModelName(PcModel model) => model switch
    {
        PcModel.WhisperTurbo => "ggml-large-v3-turbo",
        PcModel.WhisperLarge => "ggml-large-v3",
        _ => null,
    };

    public static string Engine(PcModel model) => model == PcModel.Parakeet ? MeetingEngineIds.Parakeet : MeetingEngineIds.Whisper;

    public static string Engine(CloudService service) => service == CloudService.Diduny ? MeetingEngineIds.DidunyCloud : MeetingEngineIds.ElevenLabs;

    /// <summary>Labels on when Whisper Turbo is already here; off when it is missing, so nothing blocks.</summary>
    public static TranscribeChoice Defaults(bool offersLabels, TranscribeFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var labels = offersLabels && facts.Downloaded.Contains(PcModel.WhisperTurbo);

        // Mac: Parakeet is the fast default on Apple silicon; Windows has it only when it shipped (Q20).
        var pc = labels || !facts.ParakeetSupported ? PcModel.WhisperTurbo : PcModel.Parakeet;
        return new TranscribeChoice { Where = Place.Pc, Pc = pc, Cloud = CloudService.Diduny, Labels = labels };
    }

    public TranscribeChoice SetLabels(bool on) =>
        on && Where == Place.Pc && !CanLabelSpeakers(Pc)
            ? this with { Labels = on, Pc = PcModel.WhisperTurbo, Note = ChoiceNote.ModelChangedForLabels }
            : this with { Labels = on, Note = null };

    public TranscribeChoice Pick(PcModel model) =>
        Labels && !CanLabelSpeakers(model)
            ? this with { Pc = model, Where = Place.Pc, Labels = false, Note = ChoiceNote.LabelsOffForModel }
            : this with { Pc = model, Where = Place.Pc, Note = null };

    public TranscribeChoice Pick(CloudService service) => this with { Cloud = service, Where = Place.Cloud, Note = null };

    public TranscribeChoice Choose(Place place) =>
        place == Place.Pc && Labels && !CanLabelSpeakers(Pc)
            ? this with { Where = place, Pc = PcModel.WhisperTurbo, Note = ChoiceNote.ModelChangedForLabels }
            : this with { Where = place, Note = null };

    public Blocker? BlockerFor(TranscribeFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (Where != Place.Pc)
        {
            return null;
        }

        if (Pc == PcModel.Parakeet && !facts.ParakeetSupported)
        {
            return new Blocker(BlockerKind.NotOnThisPc);
        }

        return facts.Downloaded.Contains(Pc) ? null : new Blocker(BlockerKind.Download, Pc);
    }

    /// <summary>
    /// Windows: the labels switch is offered for meetings only; on this PC only when Me / Others labels exist (a tracks
    /// file), since there is no local diarization (spec 12 sections 0.3 and 9.3).
    /// </summary>
    public bool OffersLabels(bool isMeeting, TranscribeFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return isMeeting && (Where == Place.Cloud || facts.MeAndOthersAvailable);
    }

    public Run RunFor(bool offersLabels)
    {
        var wantsLabels = offersLabels && Labels;
        return Where switch
        {
            Place.Pc => new Run(MeetingQueueAction.Transcribe, Engine(Pc), WhisperModelName(Pc),
                offersLabels ? wantsLabels && CanLabelSpeakers(Pc) : null),
            _ => new Run(wantsLabels ? MeetingQueueAction.TranscribeDiarize : MeetingQueueAction.Transcribe, Engine(Cloud), null, null),
        };
    }
}
