namespace Diduny.Win.Core.Audio;

/// <summary>
/// The dictation WAV: 16 kHz mono signed 16-bit (spec 01 section 3.3). The header sizes are rewritten about once a
/// second, so a file left by a killed process still opens with nearly all its audio (crash recovery, spec 08).
/// </summary>
public sealed class Pcm16WavWriter : IDisposable
{
    private const int HeaderBytes = 44;
    private readonly FileStream stream;
    private readonly int sampleRate;
    private long dataBytes;
    private long bytesSinceHeader;

    public Pcm16WavWriter(string path, int sampleRate = Mono16kResampler.OutputRate)
    {
        this.sampleRate = sampleRate;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        WriteHeader();
    }

    public long DataBytes => dataBytes;

    public double DurationSeconds => dataBytes / 2.0 / sampleRate;

    public void Write(ReadOnlySpan<short> samples)
    {
        var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples);
        stream.Write(bytes);
        dataBytes += bytes.Length;
        bytesSinceHeader += bytes.Length;
        if (bytesSinceHeader >= sampleRate * 2)
        {
            bytesSinceHeader = 0;
            var position = stream.Position;
            WriteHeader();
            stream.Position = position;
            stream.Flush();
        }
    }

    public void Dispose()
    {
        stream.Position = 0;
        WriteHeader();
        stream.Dispose();
    }

    /// <summary>Reads the PCM of a 16-bit mono WAV, also one whose header sizes were never written.</summary>
    public static short[] ReadSamples(string path, out int sampleRate)
    {
        var bytes = File.ReadAllBytes(path);
        sampleRate = BitConverter.ToInt32(bytes, 24);
        var pos = 12;
        while (pos + 8 <= bytes.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            var size = BitConverter.ToInt32(bytes, pos + 4);
            if (id == "data")
            {
                var available = bytes.Length - (pos + 8);
                var length = size <= 0 || size > available ? available : size;
                var samples = new short[length / 2];
                Buffer.BlockCopy(bytes, pos + 8, samples, 0, samples.Length * 2);
                return samples;
            }

            pos += 8 + size + (size & 1);
        }

        return [];
    }

    private void WriteHeader()
    {
        stream.Position = 0;
        using var w = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        w.Write("RIFF"u8);
        w.Write((uint)(HeaderBytes - 8 + dataBytes));
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16u);
        w.Write((ushort)1); // PCM
        w.Write((ushort)1); // mono
        w.Write((uint)sampleRate);
        w.Write((uint)(sampleRate * 2));
        w.Write((ushort)2);
        w.Write((ushort)16);
        w.Write("data"u8);
        w.Write((uint)dataBytes);
    }
}
