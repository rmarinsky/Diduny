using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Tests.Realtime;

// Port of: PreConnectAudioBufferTests (DidunyTests/PreConnectAudioBufferTests.swift)
// Skipped: testRealtimeSpeechGateKeepsSilenceLocalAndTimesOut, testRealtimeSpeechGateReleasesBufferedAudioAfterSpeech,
// testRealtimeSpeechGateOpensWhenSpeechStartsImmediately (RealtimeSpeechGate needs AudioSpeechDetector, not in this
// port), testSpeechPrecheckFailsClosedWhenAudioCannotBeDecoded, testSpeechPrecheckAcceptsAudioThatStartsWithSpeech
// (AudioSpeechDetector, AVFoundation).
public sealed class PreConnectAudioBufferTests
{
    private static byte[] Chunk(byte value, int count) => Enumerable.Repeat(value, count).ToArray();

    [Fact]
    public void DrainsInFifoOrder()
    {
        var buffer = new PreConnectAudioBuffer(maxBytes: 1000);
        buffer.Append(Chunk(1, 10));
        buffer.Append(Chunk(2, 20));
        buffer.Append(Chunk(3, 30));

        Assert.Equal(3, buffer.Count);
        Assert.Equal(60, buffer.TotalBytes);
        Assert.Equal(Chunk(1, 10), buffer.RemoveFirst());
        Assert.Equal(Chunk(2, 20), buffer.RemoveFirst());
        Assert.Equal(Chunk(3, 30), buffer.RemoveFirst());
        Assert.Null(buffer.RemoveFirst());
        Assert.Equal(0, buffer.TotalBytes);
        Assert.True(buffer.IsEmpty);
    }

    [Fact]
    public void EvictsOldestBeyondByteCap()
    {
        var buffer = new PreConnectAudioBuffer(maxBytes: 100);
        buffer.Append(Chunk(1, 40));
        buffer.Append(Chunk(2, 40));
        Assert.False(buffer.DidOverflow);

        buffer.Append(Chunk(3, 40)); // 120 > 100: chunk 1 evicted

        Assert.True(buffer.DidOverflow);
        Assert.Equal(2, buffer.Count);
        Assert.Equal(80, buffer.TotalBytes);
        Assert.Equal(Chunk(2, 40), buffer.RemoveFirst());
        Assert.Equal(Chunk(3, 40), buffer.RemoveFirst());
    }

    [Fact]
    public void KeepsLatestChunkEvenWhenLargerThanCap()
    {
        var buffer = new PreConnectAudioBuffer(maxBytes: 10);
        buffer.Append(Chunk(1, 50));

        // The cap bounds accumulation, not chunk size: dropping it would lose the only audio.
        Assert.Equal(1, buffer.Count);
        Assert.Equal(Chunk(1, 50), buffer.RemoveFirst());
    }

    [Fact]
    public void RemoveAllResetsStateIncludingOverflowFlag()
    {
        var buffer = new PreConnectAudioBuffer(maxBytes: 50);
        buffer.Append(Chunk(1, 40));
        buffer.Append(Chunk(2, 40));
        Assert.True(buffer.DidOverflow);

        buffer.RemoveAll();

        Assert.True(buffer.IsEmpty);
        Assert.Equal(0, buffer.TotalBytes);
        Assert.False(buffer.DidOverflow);
    }

    [Fact]
    public void FifteenSecondsOfRealtimeAudioFitsDefaultCap()
    {
        // 16 kHz mono s16le = 32,000 bytes/s in 100 ms chunks: 15 s must fit without eviction.
        var buffer = new PreConnectAudioBuffer();
        for (var i = 0; i < 150; i++)
        {
            buffer.Append(Chunk(7, 3200));
        }

        Assert.False(buffer.DidOverflow);
        Assert.Equal(480_000, buffer.TotalBytes);
    }
}
