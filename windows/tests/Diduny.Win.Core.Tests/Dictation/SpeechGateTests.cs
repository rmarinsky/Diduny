using Diduny.Win.Core.Dictation;

namespace Diduny.Win.Core.Tests.Dictation;

// Port of: PreConnectAudioBufferTests (DidunyTests/PreConnectAudioBufferTests.swift), the speech tests:
// testRealtimeSpeechGateKeepsSilenceLocalAndTimesOut, testRealtimeSpeechGateReleasesBufferedAudioAfterSpeech,
// testRealtimeSpeechGateOpensWhenSpeechStartsImmediately, testSpeechPrecheckFailsClosedWhenAudioCannotBeDecoded,
// testSpeechPrecheckAcceptsAudioThatStartsWithSpeech (the WAV built with AVAudioFile becomes 16-bit samples here).
// Skipped: none. The buffer tests are in Realtime/PreConnectAudioBufferTests.cs. Plus the threshold edges of
// AudioSpeechDetector (9 voiced frames, a run of 4), and the Swift test of requireNonemptyVoiceDictation
// (OnboardingManagerTests.test_voicePipelineRejectsCleanedEmptyTextAndMissingRequiredSave; the requireSavedSetupRecording
// half is skipped: onboarding is P4).
public sealed class SpeechGateTests
{
    private static byte[] Samples(short value, int count) => Pcm.Bytes(Enumerable.Repeat(value, count).ToArray());

    [Fact]
    public void Gate_keeps_silence_local_and_times_out_once()
    {
        var gate = new RealtimeSpeechGate(maxBytes: 640);
        var silence = Samples(0, 320);

        Assert.Empty(gate.Append(silence));
        Assert.False(gate.ConsumeNoSpeechTimeout());
        Assert.Empty(gate.Append(silence));
        Assert.Empty(gate.Append(silence));
        Assert.True(gate.ConsumeNoSpeechTimeout());
        Assert.Empty(gate.Append(silence));
        Assert.False(gate.ConsumeNoSpeechTimeout());
    }

    [Fact]
    public void Gate_releases_buffered_audio_after_speech()
    {
        var gate = new RealtimeSpeechGate(maxBytes: 20_000);
        var silence = Samples(0, 960);
        var speech = Samples(1_000, 3_200);

        Assert.Empty(gate.Append(silence));
        Assert.Equal([silence, speech], gate.Append(speech));

        var laterSpeech = Samples(2_000, 320);
        Assert.Equal([laterSpeech], gate.Append(laterSpeech));
        Assert.False(gate.ConsumeNoSpeechTimeout());
    }

    [Fact]
    public void Gate_opens_when_speech_starts_immediately()
    {
        var gate = new RealtimeSpeechGate(maxBytes: 20_000);
        var speech = Samples(1_000, 3_200);

        Assert.Equal([speech], gate.Append(speech));
    }

    [Fact]
    public void Default_gate_times_out_after_480000_bytes()
    {
        var gate = new RealtimeSpeechGate();
        for (var i = 0; i < 150; i++)
        {
            Assert.Empty(gate.Append(Pcm.Silence()));
        }

        Assert.False(gate.ConsumeNoSpeechTimeout());
        Assert.Empty(gate.Append(Pcm.Silence()));
        Assert.True(gate.ConsumeNoSpeechTimeout());
    }

    [Fact]
    public void Precheck_fails_closed_for_no_audio()
    {
        Assert.False(AudioSpeechDetector.HasSpeechInPcm16([]));
        Assert.False(AudioSpeechDetector.HasSpeech(ReadOnlySpan<short>.Empty));
    }

    [Fact]
    public void Precheck_accepts_audio_that_starts_with_speech()
    {
        var samples = Enumerable.Range(0, 16_000)
            .Select(i => (short)(0.05 * Math.Sin(i * 2 * Math.PI * 220 / 16_000) * 32767))
            .ToArray();

        Assert.True(AudioSpeechDetector.HasSpeech(samples));
    }

    [Fact]
    public void Thresholds_match_the_mac()
    {
        Assert.Equal(9, AudioSpeechDetector.MinSpeechFrames);
        Assert.Equal(4, AudioSpeechDetector.MinConsecutiveFrames);
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(8, false)]
    public void Needs_nine_voiced_frames(int voicedFrames, bool expected)
    {
        var samples = new List<short>();
        samples.AddRange(Enumerable.Repeat((short)1_000, voicedFrames * 320));
        samples.AddRange(Enumerable.Repeat((short)0, 20 * 320));

        Assert.Equal(expected, AudioSpeechDetector.HasSpeech(samples.ToArray()));
    }

    [Fact]
    public void Needs_a_run_of_four_voiced_frames()
    {
        // 12 voiced frames in runs of 3: enough frames, no run of 4.
        var samples = new List<short>();
        for (var run = 0; run < 4; run++)
        {
            samples.AddRange(Enumerable.Repeat((short)1_000, 3 * 320));
            samples.AddRange(Enumerable.Repeat((short)0, 320));
        }

        Assert.False(AudioSpeechDetector.HasSpeech(samples.ToArray()));
    }

    [Fact]
    public void Quiet_or_peakless_frames_are_not_voiced()
    {
        // RMS 0.0015 needs about 49 / 32768; peak 0.015 needs about 492. A steady 100 passes RMS, fails peak.
        Assert.False(AudioSpeechDetector.HasSpeech(Enumerable.Repeat((short)100, 16_000).ToArray()));
    }

    [Fact]
    public void Voice_pipeline_rejects_cleaned_empty_text()
    {
        Assert.Throws<EmptyTranscriptionException>(() => MessageFormatting.RequireNonempty(" \n "));
        Assert.Equal("First dictation", MessageFormatting.RequireNonempty("First dictation"));
    }

    [Fact]
    public void Escape_hint_counts_the_remaining_presses()
    {
        var many = DictationMessages.EscapeCancelRepeatHint(1, 3, "Esc");
        Assert.Equal(DictationMessageKeys.EscapeProgressMany, many.Key);
        Assert.Equal(2, many.Arguments[1]);
        Assert.Equal(DictationMessageKeys.EscapeProgressOne, DictationMessages.EscapeCancelRepeatHint(2, 3, "Esc").Key);
        Assert.Equal(DictationMessageKeys.EscapeProgressOne, DictationMessages.EscapeCancelRepeatHint(5, 3, "Esc").Key);
    }
}
