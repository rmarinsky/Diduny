using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Dictation;

// Port of: RealtimeSpeechGate (Diduny/Core/Services/PreConnectAudioBuffer.swift)
/// <summary>
/// Keeps realtime PCM local until speech is present (spec 01 section 1.7). The buffer cap doubles as the no-speech
/// timeout: 480,000 bytes is 15 s of 16 kHz mono s16le. Thread-safe.
/// </summary>
public sealed class RealtimeSpeechGate(int maxBytes = PreConnectAudioBuffer.DefaultMaxBytes)
{
    private readonly Lock gate = new();
    private readonly PreConnectAudioBuffer pendingAudio = new(maxBytes);
    private bool isOpen;
    private bool noSpeechTimeoutPending;
    private bool didReportNoSpeechTimeout;

    /// <summary>The chunks to send now: nothing while no speech was found, then the held audio plus this chunk,
    /// then each chunk as it comes.</summary>
    public IReadOnlyList<byte[]> Append(byte[] data)
    {
        if (data.Length == 0)
        {
            return [];
        }

        lock (gate)
        {
            if (isOpen)
            {
                return [data];
            }

            pendingAudio.Append(data);
            if (AudioSpeechDetector.HasSpeechInPcm16(pendingAudio.Data))
            {
                isOpen = true;
                var released = new List<byte[]>(pendingAudio.Count);
                while (pendingAudio.RemoveFirst() is { } chunk)
                {
                    released.Add(chunk);
                }

                return released;
            }

            if (pendingAudio.DidOverflow && !didReportNoSpeechTimeout)
            {
                noSpeechTimeoutPending = true;
                didReportNoSpeechTimeout = true;
            }

            return [];
        }
    }

    /// <summary>True once, after the buffer first overflowed with no speech in it.</summary>
    public bool ConsumeNoSpeechTimeout()
    {
        lock (gate)
        {
            var value = noSpeechTimeoutPending;
            noSpeechTimeoutPending = false;
            return value;
        }
    }
}
