using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Presentation;

/// <summary>The meeting UI rules (spec 03 section 1.3, spec 04 section 5.4.2, AudioSettingsText, ModesViewModel).</summary>
public sealed class MeetingPresentationTests
{
    [Fact]
    public void Silence_options_are_the_mac_ones_plus_a_stored_value()
    {
        Assert.Equal([30, 60, 120], MeetingPresentation.SilenceOptions(60));
        Assert.Equal([30, 45, 60, 120], MeetingPresentation.SilenceOptions(45));
        Assert.Equal([30, 60, 120, 300], MeetingPresentation.SilenceOptions(300));
    }

    [Theory]
    [InlineData(1.0, "100%")]
    [InlineData(0.3, "30%")]
    [InlineData(0.0, "0%")]
    [InlineData(2.0, "200%")]
    [InlineData(0.125, "13%")]
    public void Gain_percent_rounds_like_the_mac(double gain, string expected) =>
        Assert.Equal(expected, MeetingPresentation.GainPercent(gain));

    [Fact]
    public void Microphone_level_shows_only_when_the_mic_records()
    {
        Assert.True(MeetingPresentation.ShowsMicrophoneLevel(MeetingAudioSource.SystemPlusMicrophone));
        Assert.False(MeetingPresentation.ShowsMicrophoneLevel(MeetingAudioSource.SystemOnly));
    }

    [Fact]
    public void Tile_caption_follows_the_audio_source()
    {
        Assert.Equal("Panel_TileMeetingCaptionSystemMic", MeetingPresentation.TileCaptionKey(MeetingAudioSource.SystemPlusMicrophone));
        Assert.Equal("Panel_TileMeetingCaptionSystem", MeetingPresentation.TileCaptionKey(MeetingAudioSource.SystemOnly));
    }

    [Theory]
    [InlineData(MeetingTrayState.Idle, "Tray_Meeting")]
    [InlineData(MeetingTrayState.Recording, "Tray_StopMeeting")]
    [InlineData(MeetingTrayState.Processing, "Tray_ProcessingMeeting")]
    public void Tray_title_follows_the_state(MeetingTrayState state, string key) =>
        Assert.Equal(key, MeetingPresentation.TrayTitleKey(state));

    [Fact]
    public void Notice_durations_are_the_spec_ones()
    {
        Assert.Equal(TimeSpan.FromSeconds(1.5), MeetingPresentation.Duration(MeetingNotice.StopCurrentRecordingFirst));
        Assert.Equal(TimeSpan.FromSeconds(5), MeetingPresentation.Duration(MeetingNotice.WokeAfterSleep));
        Assert.Equal(TimeSpan.FromSeconds(2), MeetingPresentation.Duration(MeetingNotice.SystemAudioInterrupted));
        Assert.Equal(TimeSpan.FromSeconds(2), MeetingPresentation.Duration(MeetingNotice.MicrophoneFallback));
        Assert.Equal(TimeSpan.FromSeconds(1), MeetingPresentation.ChapterAddedDuration);
    }

    [Fact]
    public void Turns_join_consecutive_segments_of_one_speaker()
    {
        var turns = MeetingPresentation.Turns(
        [
            new("1", "Good morning,"),
            new("1", " let's start."),
            new("2", "   "),
            new("2", "Так."),
            new(" ", "No label"),
            new(null, "still none"),
            new("1", "Great."),
        ]);

        Assert.Equal(
            [new("1", "Good morning, let's start."), new("2", "Так."), new(null, "No label still none"), new("1", "Great.")],
            turns);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("12", 12)]
    [InlineData("speaker_0", null)]
    [InlineData("Anna", null)]
    [InlineData("-1", null)]
    [InlineData("Me", null)]
    [InlineData("Others", null)]
    [InlineData("Я", null)]
    [InlineData("Інші", null)]
    public void Speaker_number_only_for_a_bare_number(string speaker, int? expected) =>
        Assert.Equal(expected, MeetingPresentation.SpeakerNumber(speaker));

    [Fact]
    public void Plain_text_prefixes_the_label()
    {
        var text = MeetingPresentation.PlainText([("Speaker 1", "Hi."), (null, "Bye.")]);
        Assert.Equal("Speaker 1: Hi." + Environment.NewLine + "Bye.", text);
    }

    [Fact]
    public void Duration_parts_round_to_whole_seconds()
    {
        Assert.Equal((6, 22), MeetingPresentation.DurationParts(TimeSpan.FromSeconds(382.4)));
        Assert.Equal((0, 7), MeetingPresentation.DurationParts(TimeSpan.FromSeconds(7)));
        Assert.Equal((0, 0), MeetingPresentation.DurationParts(TimeSpan.FromSeconds(-3)));
    }
}
