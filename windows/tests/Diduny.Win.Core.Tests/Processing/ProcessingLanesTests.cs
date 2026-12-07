using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Processing;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Processing;

// Port of: ProcessingLanesTests (DidunyTests/ProcessingLanesTests.swift), the board and lane parts (spec 11 section 9.1).
// Ported: onThisMacTakesOneRecordingCloudSeveral (as ProcessingBoard.LaneHasRoom), boardEndsOnlyTheKindThatFinished
// (without notes, P7: a finished translation does not end a transcription).
// Dropped: cloudRecordingFinishesWhileWhisperWorksAndTheBoardShowsBoth (the meeting queue is S1's
// MeetingTranscriptionQueue; it publishes to this board after merge), completedTranscriptionAnnouncesItselfForNotes (notes, P7).
// Plus the line, percent and title rules and the tray Input › Processing selection (spec 11 sections 9.1, 9.3).
public sealed class ProcessingLanesTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "diduny-processing-" + Guid.NewGuid().ToString("N"));

    public ProcessingLanesTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        Directory.Delete(root, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void On_this_pc_takes_one_recording_cloud_several()
    {
        Assert.True(ProcessingBoard.LaneHasRoom(WorkLane.OnThisPc, []));
        Assert.False(ProcessingBoard.LaneHasRoom(WorkLane.OnThisPc, [WorkLane.OnThisPc]));
        Assert.True(ProcessingBoard.LaneHasRoom(WorkLane.OnThisPc, [WorkLane.Cloud, WorkLane.Cloud, WorkLane.Cloud]));
        Assert.True(ProcessingBoard.LaneHasRoom(WorkLane.Cloud, [WorkLane.OnThisPc, WorkLane.Cloud, WorkLane.Cloud]));
        Assert.False(ProcessingBoard.LaneHasRoom(WorkLane.Cloud, Enumerable.Repeat(WorkLane.Cloud, ProcessingBoard.CloudLaneLimit)));
    }

    [Fact]
    public void Board_ends_only_the_kind_that_finished()
    {
        var board = new ProcessingBoard();
        var id = Guid.NewGuid();
        var changes = 0;
        board.Changed += () => changes++;
        board.Start(id, WorkKind.Transcription, WorkLane.Cloud);
        board.Finish(id, WorkKind.Translation);
        Assert.Equal(WorkKind.Transcription, board.WorkFor(id)?.Kind);
        board.Update(id, WorkKind.Transcription, 0.5);
        board.Update(id, WorkKind.Transcription, 0.5); // no change, no event
        Assert.Equal(0.5, board.WorkFor(id)?.Fraction);
        board.Finish(id, WorkKind.Transcription);
        Assert.True(board.IsEmpty);
        board.Update(id, WorkKind.Transcription, 0.7); // nothing runs: ignored
        Assert.True(board.IsEmpty);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Ordered_is_oldest_start_first_and_a_restart_moves_to_the_end()
    {
        var clock = new FixedTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1_000));
        var board = new ProcessingBoard(clock);
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        board.Start(b, WorkKind.Transcription, WorkLane.Cloud);
        clock.Now = clock.Now.AddSeconds(1);
        board.Start(a, WorkKind.Transcription, WorkLane.Cloud);
        clock.Now = clock.Now.AddSeconds(1);
        board.Start(c, WorkKind.Transcription, WorkLane.OnThisPc);
        Assert.Equal([b, a, c], board.Ordered.Select(o => o.Id));

        clock.Now = clock.Now.AddSeconds(1);
        board.Start(b, WorkKind.Translation, WorkLane.Cloud);
        Assert.Equal([a, c, b], board.Ordered.Select(o => o.Id));
        Assert.Equal(WorkKind.Translation, board.WorkFor(b)?.Kind);
    }

    [Theory]
    [InlineData(WorkKind.Transcription, WorkLane.OnThisPc, "Tray_WorkTranscribingOnThisPc")]
    [InlineData(WorkKind.Transcription, WorkLane.Cloud, "Tray_WorkTranscribingInCloud")]
    [InlineData(WorkKind.Translation, WorkLane.OnThisPc, "Tray_WorkTranslatingOnThisPc")]
    [InlineData(WorkKind.Translation, WorkLane.Cloud, "Tray_WorkTranslatingInCloud")]
    public void Line_key_by_kind_and_lane(WorkKind kind, WorkLane lane, string key) =>
        Assert.Equal(key, ProcessingBoard.LineKey(new ProcessingBoard.Work(kind, lane, DateTimeOffset.UnixEpoch, null)));

    [Theory]
    [InlineData(WorkLane.OnThisPc, null, null)]
    [InlineData(WorkLane.OnThisPc, 0.629, 62)]
    [InlineData(WorkLane.OnThisPc, 1.0, 100)]
    [InlineData(WorkLane.OnThisPc, -0.2, 0)]
    [InlineData(WorkLane.Cloud, 0.99, 95)]
    [InlineData(WorkLane.Cloud, 0.401, 40)]
    public void Percent_is_rounded_down_and_cloud_stops_at_95(WorkLane lane, double? fraction, int? expected) =>
        Assert.Equal(expected, ProcessingBoard.Percent(new ProcessingBoard.Work(WorkKind.Transcription, lane, DateTimeOffset.UnixEpoch, fraction)));

    [Fact]
    public void Title_over_40_characters_is_cut_to_39_and_an_ellipsis()
    {
        var sixty = new string('a', 60);
        Assert.Equal(new string('a', 39) + "…", ProcessingBoard.ShortTitle(sixty, "Recording"));
        Assert.Equal(new string('b', 40), ProcessingBoard.ShortTitle(new string('b', 40), "Recording"));
        Assert.Equal("Recording", ProcessingBoard.ShortTitle(null, "Recording"));
        Assert.Equal("Запис", ProcessingBoard.ShortTitle(string.Empty, "Запис"));
        // Text elements, not UTF-16 units: an emoji counts once.
        var emoji = string.Concat(Enumerable.Repeat("😀", 41));
        Assert.Equal(string.Concat(Enumerable.Repeat("😀", 39)) + "…", ProcessingBoard.ShortTitle(emoji, "Recording"));
    }

    // MARK: - Input › Processing (MenuBarProcessingModeSelection)

    private SettingsStore NewSettings() => SettingsStore.Load(Path.Combine(root, Guid.NewGuid().ToString("N") + ".json"));

    [Fact]
    public void Fresh_install_shows_cloud()
    {
        // New-install defaults: every mode on Diduny Cloud, the meeting starting in Cloud.
        Assert.Equal(ProcessingMode.Cloud, ProcessingModeSelection.Displayed(NewSettings()));
    }

    [Fact]
    public void Local_writes_whisper_for_every_mode_that_runs_it()
    {
        var settings = NewSettings();
        ProcessingModeSelection.Select(settings, ProcessingMode.Local);
        var modes = new ModeDefaults(settings);

        Assert.Equal(MeetingEngineIds.Whisper, modes.Engine(SttJob.Dictation));
        Assert.Equal(MeetingEngineIds.Whisper, modes.Engine(SttJob.DictationTranslation));
        Assert.Equal(MeetingEngineIds.Whisper, modes.Engine(SttJob.File));
        Assert.Equal(MeetingSegment.ThisPc, modes.MeetingStartsIn);
        Assert.Equal(MeetingEngineIds.Whisper, modes.Engine(SttJob.Meeting));
        // Meeting translation is cloud only: it stays.
        Assert.Equal(MeetingEngineIds.DidunyCloud, modes.Engine(SttJob.MeetingTranslation));
        Assert.Equal(ProcessingMode.Local, ProcessingModeSelection.Displayed(settings));

        ProcessingModeSelection.Select(settings, ProcessingMode.Cloud);
        Assert.Equal(MeetingSegment.Cloud, modes.MeetingStartsIn);
        Assert.Equal(MeetingEngineIds.DidunyCloud, modes.Engine(SttJob.Dictation));
        Assert.Equal(ProcessingMode.Cloud, ProcessingModeSelection.Displayed(settings));
    }

    [Fact]
    public void Different_engines_per_mode_check_nothing()
    {
        var settings = NewSettings();
        var modes = new ModeDefaults(settings);
        modes.SetSelection(new JobProviderSelection(MeetingEngineIds.Whisper), SttJob.DictationTranslation);
        Assert.Null(ProcessingModeSelection.Displayed(settings));

        ProcessingModeSelection.Select(settings, ProcessingMode.Cloud);
        modes.SetSelection(new JobProviderSelection(MeetingEngineIds.ElevenLabs, "scribe_v2_realtime"), SttJob.Dictation);
        Assert.Null(ProcessingModeSelection.Displayed(settings));
    }

    [Fact]
    public void Effective_device_is_the_preferred_one_only_when_plugged_in()
    {
        Assert.Equal("usb", ProcessingModeSelection.EffectiveDeviceId("usb", ["builtin", "usb"]));
        Assert.Null(ProcessingModeSelection.EffectiveDeviceId("gone", ["builtin"]));
        Assert.Null(ProcessingModeSelection.EffectiveDeviceId(null, ["builtin"]));
    }
}
