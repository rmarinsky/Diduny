using System.Runtime.InteropServices;
using Diduny.Win.Core.Audio;

namespace Diduny.Win.Core.Dictation;

// Port of: the AudioRecorderService consumers of one capture (WAV file + onRealtimeAudioData through
// speechGatedAudioDelivery, Diduny/App/AppDelegate+Recording.swift).
/// <summary>
/// One capture: every chunk goes to the recovery WAV, and through the no-speech gate to the realtime socket.
/// <see cref="Append"/> runs on the audio thread; the rest on the controller's thread. Thread-safe.
/// </summary>
internal sealed class DictationCapturePipeline
{
    private readonly Lock gate = new();
    private readonly Pcm16WavWriter writer;
    private readonly RealtimeSpeechGate speechGate;
    private readonly Action onNoSpeech;
    private Action<byte[]>? deliver;
    private bool gated = true;
    private bool closed;

    public DictationCapturePipeline(string wavPath, Action<byte[]>? deliver, Action onNoSpeech, int gateMaxBytes)
    {
        WavPath = wavPath;
        writer = new Pcm16WavWriter(wavPath);
        speechGate = new RealtimeSpeechGate(gateMaxBytes);
        this.deliver = deliver;
        this.onNoSpeech = onNoSpeech;
    }

    public string WavPath { get; }

    public void Append(byte[] chunk)
    {
        Action<byte[]>? target;
        lock (gate)
        {
            if (closed)
            {
                return;
            }

            var even = chunk.Length & ~1;
            writer.Write(MemoryMarshal.Cast<byte, short>(chunk.AsSpan(0, even)));
            if (!gated)
            {
                return;
            }

            target = deliver;
        }

        // Swift speechGatedAudioDelivery: the gate always runs while the realtime hook is set.
        foreach (var released in speechGate.Append(chunk))
        {
            target?.Invoke(released);
        }

        if (speechGate.ConsumeNoSpeechTimeout())
        {
            onNoSpeech();
        }
    }

    /// <summary>Swift <c>audioRecorder.onRealtimeAudioData = nil</c>: no more audio to the socket and no
    /// no-speech cancel. The WAV keeps recording.</summary>
    public void DetachRealtime()
    {
        lock (gate)
        {
            deliver = null;
            gated = false;
        }
    }

    /// <summary>Closes the WAV (final header) and returns its samples.</summary>
    public short[] CloseAndRead()
    {
        Close();
        return Pcm16WavWriter.ReadSamples(WavPath, out _);
    }

    public void Close()
    {
        lock (gate)
        {
            if (closed)
            {
                return;
            }

            closed = true;
            deliver = null;
            writer.Dispose();
        }
    }

    /// <summary>Closes and deletes the WAV.</summary>
    public void Discard()
    {
        Close();
        DeleteWav();
    }

    public void DeleteWav()
    {
        try
        {
            File.Delete(WavPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>16 kHz mono FLAC of the samples (the library and upload format).</summary>
    public static byte[] EncodeFlac(short[] samples)
    {
        using var stream = new MemoryStream();
        using (var flac = new FlacWriter(stream, Mono16kResampler.OutputRate, 1, leaveOpen: true))
        {
            flac.Write(samples);
            flac.Finish();
        }

        return stream.ToArray();
    }
}
