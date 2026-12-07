using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Engine;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Tests.Meetings.Engine;

// Port of: MeetingAudioFanOutTests (DidunyTests/MeetingSwitchingTests.swift), 4 tests.
public sealed class MeetingAudioFanOutTests
{
    private static byte[] Tone(short amplitude, int frames = 1600)
    {
        var bytes = new byte[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), i % 2 == 0 ? amplitude : (short)-amplitude);
        }

        return bytes;
    }

    [Fact]
    public async Task Each_buffer_reaches_exactly_one_consumer_across_swaps()
    {
        var fanOut = new MeetingAudioFanOut();
        var first = 0;
        var second = 0;
        fanOut.SetConsumer(_ => Interlocked.Increment(ref first));
        var deliver = Task.Run(
            () =>
            {
                for (var i = 0; i < 2000; i++)
                {
                    fanOut.Deliver([1, 0]);
                }
            },
            TestContext.Current.CancellationToken);
        var swap = Task.Run(
            () =>
            {
                for (var i = 0; i < 200; i++)
                {
                    fanOut.SetConsumer(i % 2 == 0 ? _ => Interlocked.Increment(ref second) : _ => Interlocked.Increment(ref first));
                }
            },
            TestContext.Current.CancellationToken);
        await Task.WhenAll(deliver, swap);
        Assert.Equal(2000, first + second);
        Assert.Equal(2000, fanOut.DeliveredFrames);
    }

    [Fact]
    public void The_swap_returns_the_frame_it_read_and_no_consumer_drops_the_audio()
    {
        var fanOut = new MeetingAudioFanOut();
        var sink = 0;
        Assert.Equal(1234, fanOut.SetConsumer(_ => sink++, () => 1234));
        fanOut.Deliver([1, 0]);
        fanOut.SetConsumer(null);
        fanOut.Deliver([1, 0]);
        Assert.Equal(1, sink);
    }

    [Fact]
    public void Mixed_audio_sets_the_level_with_no_consumer_and_silence_drops_it()
    {
        var fanOut = new MeetingAudioFanOut();
        fanOut.Deliver(Tone(short.MaxValue / 10)); // -20 dB
        Assert.True(Math.Abs(fanOut.Level - (40f / 60f)) < 0.01f);
        fanOut.Deliver(Tone(0));
        Assert.Equal(0, fanOut.Level);
    }

    [Fact]
    public async Task The_level_pump_carries_the_fan_out_level_to_the_panel_sink_and_zeroes_it_on_cancel()
    {
        var fanOut = new MeetingAudioFanOut();
        var seen = new List<float>();
        var gate = new Lock();
        using var cts = new CancellationTokenSource();
        var pump = MeetingAudioFanOut.RunLevelPumpAsync(
            fanOut,
            TimeSpan.FromMilliseconds(5),
            level =>
            {
                lock (gate)
                {
                    seen.Add(level);
                }
            },
            Task.Delay,
            cts.Token);
        fanOut.Deliver(Tone(short.MaxValue / 10));
        bool Loud()
        {
            lock (gate)
            {
                return seen.Any(l => l > 0.5f);
            }
        }

        for (var i = 0; i < 200 && !Loud(); i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.True(Loud());
        await cts.CancelAsync();
        await pump;
        lock (gate)
        {
            Assert.Equal(0, seen[^1]);
        }
    }
}

// Port of: LiveTranscriptCommitTests (DidunyTests/MeetingSwitchingTests.swift), 2 tests, on MeetingLiveTranscript (the
// Mac LiveTranscriptStore's meeting part). The Mac wordCount check has no Windows property; the text checks stay.
public sealed class LiveTranscriptCommitTests
{
    [Fact]
    public void Whispers_provisional_text_stays_at_a_cut_and_the_next_batch_does_not_replace_it()
    {
        var store = new MeetingLiveTranscript { SpeakerLabels = false };
        store.Process([new RealtimeToken("draft words", false)]);
        store.CommitProvisional();
        store.MarkSegmentBoundary();
        store.Process([new RealtimeToken("new words", false)]);
        Assert.Equal(["draft words"], store.TimedSegments.Select(s => s.Text));
        Assert.Equal("new words", store.ProvisionalText);
        Assert.Equal(4, store.PlainText.Split(' ').Length + store.ProvisionalText.Split(' ').Length);
    }

    [Fact]
    public void Nothing_provisional_nothing_added()
    {
        var store = new MeetingLiveTranscript();
        store.CommitProvisional();
        Assert.Empty(store.TimedSegments);
    }
}
