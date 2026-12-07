using Diduny.Win.Core.Library.Versions;
using Diduny.Win.Core.Meetings;
using static Diduny.Win.Core.Library.Versions.TranscribeChoice;

namespace Diduny.Win.Core.Tests.Library.Trim;

// Port of: TranscribeChoiceTests (DidunyTests/TranscribeChoiceTests.swift). Kept: the 5 cases without Apple Speech;
// "parakeetIsNotOnIntel..." keeps its Parakeet half (Parakeet not shipped → not on this PC) and drops the speaker-model
// half (no local diarization on Windows, spec 12 section 0.3); one Windows case for the labels switch rule.
public sealed class TranscribeChoiceTests
{
    private static TranscribeFacts Facts(IReadOnlySet<PcModel>? downloaded = null, bool parakeet = true, bool meAndOthers = true) =>
        new(parakeet, downloaded ?? new HashSet<PcModel> { PcModel.Parakeet, PcModel.WhisperTurbo }, ElevenLabsKey: false, meAndOthers);

    [Fact]
    public void LabelsDefaultOnWithWhisperAndOffWhenWhisperIsMissing()
    {
        var ready = Defaults(offersLabels: true, Facts());
        Assert.True(ready.Labels && ready.Pc == PcModel.WhisperTurbo);
        var missing = Defaults(offersLabels: true, Facts(new HashSet<PcModel> { PcModel.Parakeet }));
        Assert.True(!missing.Labels && missing.Pc == PcModel.Parakeet);
        var note = Defaults(offersLabels: false, Facts());
        Assert.True(!note.Labels && note.Pc == PcModel.Parakeet);
        var noParakeet = Defaults(offersLabels: false, Facts(new HashSet<PcModel>(), parakeet: false));
        Assert.Equal(PcModel.WhisperTurbo, noParakeet.Pc);
    }

    [Fact]
    public void TurningLabelsOnSwitchesAParakeetChoiceToWhisperWithANote()
    {
        var choice = Defaults(offersLabels: true, Facts(new HashSet<PcModel> { PcModel.Parakeet })).SetLabels(true);
        Assert.Equal(PcModel.WhisperTurbo, choice.Pc);
        Assert.Equal(ChoiceNote.ModelChangedForLabels, choice.Note);
        Assert.Equal(new Blocker(BlockerKind.Download, PcModel.WhisperTurbo), choice.BlockerFor(Facts(new HashSet<PcModel> { PcModel.Parakeet })));
    }

    [Fact]
    public void PickingParakeetTurnsLabelsOffWithANote()
    {
        var choice = Defaults(offersLabels: true, Facts()).Pick(PcModel.Parakeet);
        Assert.False(choice.Labels);
        Assert.Equal(ChoiceNote.LabelsOffForModel, choice.Note);
    }

    [Fact]
    public void LocalRunWithoutLabelsIsAPerRunOptionNotTheGlobalSetting()
    {
        var choice = Defaults(offersLabels: true, Facts()).SetLabels(false);
        Assert.Equal(new Run(MeetingQueueAction.Transcribe, MeetingEngineIds.Whisper, "ggml-large-v3-turbo", false), choice.RunFor(offersLabels: true));
        choice = choice.SetLabels(true);
        Assert.True(choice.RunFor(offersLabels: true).SpeakerLabels);
        Assert.Null(choice.RunFor(offersLabels: false).SpeakerLabels);
    }

    [Fact]
    public void CloudLabelsAskTheServiceToDiarize()
    {
        var choice = Defaults(offersLabels: true, Facts()).Pick(CloudService.ElevenLabs);
        Assert.Equal(Place.Cloud, choice.Where);
        Assert.Equal(new Run(MeetingQueueAction.TranscribeDiarize, MeetingEngineIds.ElevenLabs, null, null), choice.RunFor(offersLabels: true));
        choice = choice.SetLabels(false);
        Assert.Equal(MeetingQueueAction.Transcribe, choice.RunFor(offersLabels: true).Action);
        Assert.Null(choice.BlockerFor(Facts(new HashSet<PcModel>())));
    }

    [Fact]
    public void ParakeetIsNotOnThisPcBeforeItShips()
    {
        var choice = Defaults(offersLabels: false, Facts()).Pick(PcModel.Parakeet);
        Assert.Equal(new Blocker(BlockerKind.NotOnThisPc), choice.BlockerFor(Facts(parakeet: false)));
    }

    [Fact]
    public void LabelsSwitchOnlyForMeetingsAndLocallyOnlyWithATracksFile()
    {
        var choice = Defaults(offersLabels: false, Facts());
        Assert.False(choice.OffersLabels(isMeeting: false, Facts()));
        Assert.True(choice.OffersLabels(isMeeting: true, Facts()));
        Assert.False(choice.OffersLabels(isMeeting: true, Facts(meAndOthers: false)));
        Assert.True(choice.Pick(CloudService.Diduny).OffersLabels(isMeeting: true, Facts(meAndOthers: false)));
    }
}
