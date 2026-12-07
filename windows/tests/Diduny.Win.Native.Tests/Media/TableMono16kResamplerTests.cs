using Diduny.Win.Core.Audio;
using Diduny.Win.Native.Media;

namespace Diduny.Win.Native.Tests.Media;

/// <summary>The table resampler gives the output of <see cref="Mono16kResampler"/> (spec 14 section 5.2 step 3).</summary>
public sealed class TableMono16kResamplerTests
{
    [Theory]
    [InlineData(44100, 2)]
    [InlineData(48000, 1)]
    [InlineData(22050, 2)]
    [InlineData(8000, 1)]
    [InlineData(44056, 1)] // no common rational step: rounded phases
    public void Output_matches_the_dictation_resampler(int rate, int channels)
    {
        var random = new Random(7);
        var reference = new Mono16kResampler(rate, channels);
        var table = new TableMono16kResampler(rate, channels);
        var expected = new List<short>();
        var actual = new List<short>();
        for (var buffer = 0; buffer < 12; buffer++)
        {
            var frames = 1000 + random.Next(3000);
            var data = new float[frames * channels];
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = (float)((0.4 * Math.Sin(((buffer * 4000) + i) * 0.031)) + (0.1 * ((random.NextDouble() * 2) - 1)));
            }

            expected.AddRange(reference.Process(data));
            actual.AddRange(table.Process(data));
        }

        expected.AddRange(reference.Flush());
        actual.AddRange(table.Flush());

        Assert.InRange(actual.Count, expected.Count - 1, expected.Count + 1);
        var tolerance = rate == 44056 ? 40 : 3;
        for (var i = 0; i < Math.Min(expected.Count, actual.Count); i++)
        {
            Assert.InRange(actual[i] - expected[i], -tolerance, tolerance);
        }
    }
}
