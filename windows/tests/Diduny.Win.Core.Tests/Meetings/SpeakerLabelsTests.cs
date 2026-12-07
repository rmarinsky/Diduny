using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Speakers;
using Diduny.Win.Core.Tests.Library;

namespace Diduny.Win.Core.Tests.Meetings;

// Port of: SpeakerLabelsTests (DidunyTests/SpeakerLabelsTests.swift), rule A (spec 11 section 6.5).
// Ported: test_sides_pickLouderChannelAndKeepPreviousOnTie, test_labelByTracks_withoutVoiceDetection_isMeAndOthers,
// test_format_groupsSameSpeakerWithinGapLikeCloud, test_tracksFile_roundTripsChannelsAndRespectsTrim (without the mono
// channel files, which only rule B uses), test_library_productionCompressionKeepsTwoChannelsForTheReader.
// Ported earlier in MeetingFilesTests (P3): test_tracksFile_headerIsRepairedWhenNeverClosed,
// test_tracksUndoMixGainSoChannelsCompareRealLevels.
// Dropped, rule B deferred (Q33): test_labelByTracks_dominantMicVoiceIsMe_othersNumberedByFirstAppearance,
// test_labelByTracks_channelWithoutOverlap_fallsBackToMeOrOthers, test_enrolledVoice_overridesDominantMicSpeaker,
// test_voiceMatch_needsDistanceUnderThresholdAndClearGap, test_labelByVoice_plainSpeakerNumbersFromOne,
// test_voiceProfile_savesLoadsAndDeletes, test_enrollmentSpeechSeconds_countsOnlyLoudWindows,
// test_identifyingSpeakersStage_sitsBetweenTranscribingAndFinishing (the stage shows only while a model runs, 6.2).
// Not here: test_library_keepsTracksAndDeletesThemWithTheRecording (library, P3 RecordingsLibraryStorageTests).
// Plus the spec 11 section 6.5 fixture (Me 0-5 s, Others 5-10 s) through the labeler, its no-throw rules and FLAC decoding.
public sealed class SpeakerLabelsTests : LibraryTestBase
{
    private static readonly SpeakerSideNames Names = new("Me", "Others");

    private static TimedTranscriptSegment Segment(double start, double end, string text = "text") =>
        new() { StartMilliseconds = (int)(start * 1000), EndMilliseconds = (int)(end * 1000), Text = text };

    private static MeetingTracksReader.Envelope Envelope(float[] mic, float[] system) => new(mic, system);

    // MARK: - A: louder channel

    [Fact]
    public void Sides_pick_louder_channel_and_keep_previous_on_tie()
    {
        // 100 frames per second: mic loud for 0-2 s, system loud for 2-4 s, silence for 4-5 s.
        var envelope = Envelope(
            [.. Enumerable.Repeat(1f, 200), .. Enumerable.Repeat(0f, 300)],
            [.. Enumerable.Repeat(0f, 200), .. Enumerable.Repeat(1f, 200), .. Enumerable.Repeat(0f, 100)]);
        var segments = new[] { Segment(0, 2), Segment(2, 4), Segment(4, 5) };

        Assert.Equal(
            [SpeakerLabeling.Side.Microphone, SpeakerLabeling.Side.System, SpeakerLabeling.Side.System],
            SpeakerLabeling.Sides(segments, envelope));
    }

    [Fact]
    public void Sides_first_tie_is_system_and_a_missing_end_runs_to_the_next_start()
    {
        var envelope = Envelope([.. Enumerable.Repeat(0f, 100), .. Enumerable.Repeat(1f, 100)], [.. Enumerable.Repeat(0f, 200)]);
        var segments = new[]
        {
            new TimedTranscriptSegment { StartMilliseconds = 0, Text = "a" }, // to 1 s: silence, first tie
            new TimedTranscriptSegment { StartMilliseconds = 1000, Text = "b" }, // last: 1-2 s, mic
        };

        Assert.Equal([SpeakerLabeling.Side.System, SpeakerLabeling.Side.Microphone], SpeakerLabeling.Sides(segments, envelope));
    }

    [Fact]
    public void Label_by_tracks_without_voice_detection_is_me_and_others()
    {
        var labelled = SpeakerLabeling.LabelByTracks(
            [Segment(0, 1), Segment(1, 2), Segment(2, 3)],
            [SpeakerLabeling.Side.Microphone, SpeakerLabeling.Side.System],
            "Me",
            "Others");
        Assert.Equal(["Me", "Others", "Others"], labelled.Select(s => s.Speaker));
    }

    // MARK: - Transcript text

    [Fact]
    public void Format_groups_same_speaker_within_gap_like_cloud()
    {
        TimedTranscriptSegment[] segments =
        [
            Segment(4, 6, "Let's start").WithSpeaker("Me"),
            Segment(7, 8, "with the roadmap.").WithSpeaker("Me"),
            Segment(9, 12, "Sure.").WithSpeaker("Speaker 2 (remote)"),
            Segment(20, 21, "Next?").WithSpeaker("Speaker 2 (remote)"),
        ];
        Assert.Equal(
            "[00:04] Me: Let's start with the roadmap.\n\n[00:09] Speaker 2 (remote): Sure.\n\n[00:20] Speaker 2 (remote): Next?",
            DiarizedTranscriptFormatter.Format(segments));
    }

    [Fact]
    public void Format_skips_empty_segments_and_joins_punctuation_without_a_space()
    {
        TimedTranscriptSegment[] segments =
        [
            Segment(0, 1, "Hello").WithSpeaker("Я"),
            Segment(1, 2, "  ").WithSpeaker("Я"),
            Segment(2, 3, ", team").WithSpeaker("Я"),
            new() { StartMilliseconds = 3_725_000, Text = "late\nline" },
        ];
        Assert.Equal("[00:00] Я: Hello, team\n\n[1:02:05] Unknown: late line", DiarizedTranscriptFormatter.Format(segments));
    }

    // MARK: - 2-channel file

    [Fact]
    public void Tracks_file_round_trips_channels_and_respects_trim()
    {
        var path = Path.Combine(Root, "tracks.wav");
        const int second = 16000;
        var writer = new MeetingTracksWriter(path);
        writer.Append(Enumerable.Repeat(0.5f, second).ToArray(), []); // 0-1 s: mic only
        writer.Append([], Enumerable.Repeat(0.5f, second).ToArray()); // 1-2 s: system only
        writer.Close();

        var whole = MeetingTracksReader.Read(path, null);
        Assert.Equal(200, whole.Mic.Count);
        Assert.True(whole.Mic[50] > 0);
        Assert.Equal(0, whole.Mic[150]);
        Assert.Equal(0, whole.System[50]);
        Assert.True(whole.System[150] > 0);

        var trimmed = MeetingTracksReader.Read(path, new AudioTrimRange { StartSeconds = 1, EndSeconds = 2 });
        Assert.Equal(100, trimmed.Mic.Count);
        Assert.Equal(0, trimmed.MicTotal);
        Assert.True(trimmed.SystemTotal > 0);
    }

    [Fact]
    public void Library_compression_keeps_two_channels_for_the_reader()
    {
        var wav = Path.Combine(Root, "tracks.wav");
        var writer = new MeetingTracksWriter(wav);
        var tone = Enumerable.Range(0, 16000 * 20).Select(i => (float)Math.Sin(i * 0.05) * 0.5f).ToArray();
        writer.Append(tone, []);
        writer.Close();
        var flac = Path.Combine(Root, "id.tracks.flac");
        FlacWriter.EncodeWav(wav, flac);

        var output = MeetingTracksReader.Read(flac, null);
        Assert.Equal(2000, output.Mic.Count);
        Assert.True(output.MicTotal > 0);
        Assert.Equal(0, output.SystemTotal);
        // Lossless: the FLAC envelope equals the WAV envelope.
        Assert.Equal(MeetingTracksReader.Read(wav, null).Mic, output.Mic);
    }

    [Fact]
    public void Flac_reader_decodes_noise_constant_and_a_short_last_block_exactly()
    {
        var random = new Random(7);
        var frames = (FlacWriter.BlockSize * 2) + 123;
        var samples = new short[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            samples[i * 2] = (short)random.Next(short.MinValue, short.MaxValue);
            samples[(i * 2) + 1] = (short)(i < FlacWriter.BlockSize ? 1234 : (i % 50) - 25);
        }

        var path = Path.Combine(Root, "noise.flac");
        using (var file = File.Create(path))
        using (var flac = new FlacWriter(file, 16000, 2))
        {
            flac.Write(samples);
            flac.Finish();
        }

        using var reader = new FlacReader(File.OpenRead(path));
        Assert.Equal((2, 16000, 16, (long)frames), (reader.Channels, reader.SampleRate, reader.BitsPerSample, reader.TotalSamples));
        var decoded = new List<short>();
        while (reader.ReadFrame() is { } frame)
        {
            for (var i = 0; i < frame[0].Length; i++)
            {
                decoded.Add((short)frame[0][i]);
                decoded.Add((short)frame[1][i]);
            }
        }

        Assert.Equal(samples, decoded);
    }

    [Fact]
    public void Mono_file_is_not_two_channels()
    {
        var path = Path.Combine(Root, "mono.wav");
        File.WriteAllBytes(path, [.. MeetingWav.Header(3200, 1), .. new byte[3200]]);
        Assert.Throws<TracksNotTwoChannelsException>(() => MeetingTracksReader.Read(path, null));
    }

    // MARK: - Labeler (spec 11 section 6.5)

    private string WriteFixture(bool flac)
    {
        // Speech on channel 1 at 0-5 s, on channel 2 at 5-10 s.
        var wav = Path.Combine(Root, "fixture.tracks.wav");
        var writer = new MeetingTracksWriter(wav);
        var speech = Enumerable.Range(0, 16000 * 5).Select(i => (float)Math.Sin(i * 0.07) * 0.4f).ToArray();
        writer.Append(speech, []);
        writer.Append([], speech);
        writer.Close();
        if (!flac)
        {
            return wav;
        }

        var path = Path.Combine(Root, "fixture.tracks.flac");
        FlacWriter.EncodeWav(wav, path);
        return path;
    }

    private static Recording Meeting(RecordingType type = RecordingType.Meeting) => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = Now,
        Type = type,
        AudioFileName = "a.flac",
        DurationSeconds = 10,
        FileSizeBytes = 1,
        Status = ProcessingStatus.Transcribed,
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fixture_is_me_then_others(bool flac)
    {
        var tracks = WriteFixture(flac);
        var labeler = new MeetingSpeakerLabeler(_ => tracks, () => new SpeakerSideNames("Я", "Інші"));
        TimedTranscriptSegment[] segments = [Segment(0, 5, "Привіт усім."), Segment(5, 10, "Добрий день.")];

        var (text, labelled) = await labeler.LabelAsync(Meeting(), "Привіт усім. Добрий день.", segments, CancellationToken.None);

        Assert.Equal(["Я", "Інші"], labelled.Select(s => s.Speaker));
        Assert.Equal("[00:00] Я: Привіт усім.\n\n[00:05] Інші: Добрий день.", text);
    }

    [Fact]
    public async Task Without_a_tracks_file_the_transcript_stays()
    {
        var labeler = new MeetingSpeakerLabeler(_ => null, () => Names);
        TimedTranscriptSegment[] segments = [Segment(0, 5, "Hi.")];
        var result = await labeler.LabelAsync(Meeting(), "Hi.", segments, CancellationToken.None);
        Assert.Equal("Hi.", result.Text);
        Assert.Same(segments, result.Segments);
    }

    [Fact]
    public async Task A_broken_or_missing_file_never_throws()
    {
        var broken = Path.Combine(Root, "broken.tracks.flac");
        File.WriteAllBytes(broken, [.. "fLaC"u8, 0x80]);
        TimedTranscriptSegment[] segments = [Segment(0, 5, "Hi.")];
        foreach (var path in new[] { broken, Path.Combine(Root, "missing.tracks.wav") })
        {
            var labeler = new MeetingSpeakerLabeler(_ => path, () => Names);
            var result = await labeler.LabelAsync(Meeting(), "Hi.", segments, CancellationToken.None);
            Assert.Equal("Hi.", result.Text);
            Assert.Same(segments, result.Segments);
        }
    }

    [Fact]
    public async Task Only_meetings_and_files_with_segments_are_labelled()
    {
        var tracks = WriteFixture(flac: false);
        var labeler = new MeetingSpeakerLabeler(_ => tracks, () => Names);
        TimedTranscriptSegment[] segments = [Segment(0, 5, "Hi.")];

        Assert.Equal("Hi.", (await labeler.LabelAsync(Meeting(RecordingType.Voice), "Hi.", segments, CancellationToken.None)).Text);
        Assert.Equal("Hi.", (await labeler.LabelAsync(Meeting(), "Hi.", [], CancellationToken.None)).Text);
        Assert.Equal("[00:00] Me: Hi.", (await labeler.LabelAsync(Meeting(RecordingType.FileTranscription), "Hi.", segments, CancellationToken.None)).Text);
    }

    [Fact]
    public async Task A_trimmed_recording_reads_only_the_trim()
    {
        var tracks = WriteFixture(flac: true);
        var labeler = new MeetingSpeakerLabeler(_ => tracks, () => Names);
        // Trimmed to 5-10 s: segment times are relative to the trim start.
        var trimmed = Meeting() with { TrimRange = new AudioTrimRange { StartSeconds = 5, EndSeconds = 10 } };
        var (_, labelled) = await labeler.LabelAsync(trimmed, "x", [Segment(0, 5, "x")], CancellationToken.None);
        Assert.Equal(["Others"], labelled.Select(s => s.Speaker));
    }
}
