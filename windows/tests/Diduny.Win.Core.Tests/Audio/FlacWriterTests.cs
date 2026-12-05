using System.Diagnostics;
using Diduny.Win.Core.Audio;

namespace Diduny.Win.Core.Tests.Audio;

/// <summary>Encodes, then decodes with ffmpeg when it is on PATH (a dev tool, not shipped) and compares samples.</summary>
public sealed class FlacWriterTests
{
    public static TheoryData<string> Signals => ["silence", "tone", "noise", "speechlike", "short", "clipping"];

    [Theory]
    [MemberData(nameof(Signals))]
    public void Mono_16kHz_round_trips_through_a_reference_decoder(string signal)
    {
        var samples = Make(signal, signal == "short" ? 1000 : 16000 * 3 + 123);
        var (flac, decoded) = RoundTrip(samples, 16000, 1);
        Assert.Equal(samples, decoded);
        if (signal is "silence" or "tone")
        {
            Assert.True(flac.Length < samples.Length * 2 / 3, $"{signal}: {flac.Length} bytes");
        }
    }

    [Fact]
    public void Stereo_tracks_round_trip()
    {
        var left = Make("speechlike", 20000);
        var right = Make("tone", 20000);
        var interleaved = new short[40000];
        for (var i = 0; i < 20000; i++)
        {
            interleaved[2 * i] = left[i];
            interleaved[(2 * i) + 1] = right[i];
        }

        var (_, decoded) = RoundTrip(interleaved, 16000, 2);
        Assert.Equal(interleaved, decoded);
    }

    [Fact]
    public void Ten_minutes_encode_in_a_few_seconds()
    {
        var samples = Make("speechlike", 16000 * 600);
        var watch = Stopwatch.StartNew();
        using var ms = new MemoryStream();
        using (var w = new FlacWriter(ms, 16000, 1, leaveOpen: true))
        {
            w.Write(samples);
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed.TotalSeconds:0.0} s");
        Assert.True(ms.Length < samples.Length * 2, $"{ms.Length} bytes");
    }

    [Fact]
    public void Header_carries_sample_count_and_md5()
    {
        using var ms = new MemoryStream();
        using (var w = new FlacWriter(ms, 16000, 1, leaveOpen: true))
        {
            w.Write(Make("tone", 5000));
        }

        var b = ms.ToArray();
        Assert.Equal("fLaC"u8.ToArray(), b[..4]);
        // STREAMINFO: total samples are the low 36 bits of bytes 21..25 (after the 4-byte block header at offset 4).
        long total = ((long)(b[8 + 13] & 0x0F) << 32) | ((long)b[8 + 14] << 24) | ((long)b[8 + 15] << 16) | ((long)b[8 + 16] << 8) | b[8 + 17];
        Assert.Equal(5000, total);
        Assert.Contains(b[(8 + 18)..(8 + 34)], x => x != 0);
    }

    private static (byte[] Flac, short[] Decoded) RoundTrip(short[] samples, int rate, int channels)
    {
        using var ms = new MemoryStream();
        using (var w = new FlacWriter(ms, rate, channels, leaveOpen: true))
        {
            w.Write(samples);
        }

        var flac = ms.ToArray();
        var ffmpeg = FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "ffmpeg is not on PATH");
        var path = Path.Combine(Path.GetTempPath(), $"diduny-flac-{Guid.NewGuid():N}.flac");
        File.WriteAllBytes(path, flac);
        try
        {
            var psi = new ProcessStartInfo(ffmpeg!, ["-v", "error", "-xerror", "-i", path, "-f", "s16le", "-"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            using var output = new MemoryStream();
            var err = p.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            p.StandardOutput.BaseStream.CopyTo(output);
            p.WaitForExit();
            Assert.True(p.ExitCode == 0 && err.Result.Length == 0, err.Result);
            var bytes = output.ToArray();
            var decoded = new short[bytes.Length / 2];
            Buffer.BlockCopy(bytes, 0, decoded, 0, bytes.Length);
            return (flac, decoded);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string? FindFfmpeg() =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator)
            .Select(d => Path.Combine(d.Trim('"'), "ffmpeg.exe"))
            .FirstOrDefault(File.Exists);

    private static short[] Make(string signal, int n)
    {
        var rng = new Random(42);
        return [.. Enumerable.Range(0, n).Select(i => signal switch
        {
            "silence" => (short)0,
            "tone" => (short)(8000 * Math.Sin(2 * Math.PI * 440 * i / 16000)),
            "noise" => (short)rng.Next(short.MinValue, short.MaxValue + 1),
            "clipping" => (short)(i % 2 == 0 ? short.MaxValue : short.MinValue),
            _ => (short)((6000 * Math.Sin(2 * Math.PI * 180 * i / 16000) * Math.Sin(2 * Math.PI * 3 * i / 16000)) + rng.Next(-300, 300)),
        })];
    }
}
