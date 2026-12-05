using Diduny.Win.Native.Shell;

namespace Diduny.Win.Native.Tests;

/// <summary>Recycle Bin delete (OPEN-QUESTIONS Q12) and the microphone privacy rule (spec 05 section 4.2).</summary>
public sealed class ShellTests
{
    [Fact]
    public void Recycle_bin_removes_the_files_and_skips_missing_ones()
    {
        var dir = Path.Combine(Path.GetTempPath(), "diduny-recycle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var a = Path.Combine(dir, "a.flac");
        var b = Path.Combine(dir, "b.flac");
        File.WriteAllBytes(a, [1, 2, 3]);
        File.WriteAllBytes(b, [4]);

        Assert.True(RecycleBin.Send([a, b, Path.Combine(dir, "missing.flac")]));
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
        Assert.True(RecycleBin.Send([]));
        Directory.Delete(dir);
    }

    [Theory]
    [InlineData("Allow", "Allow", MicrophoneAccess.Allowed)]
    [InlineData("Deny", "Allow", MicrophoneAccess.Denied)]
    [InlineData("Allow", "Deny", MicrophoneAccess.Denied)]
    [InlineData("Allow", null, MicrophoneAccess.Unknown)]
    [InlineData(null, null, MicrophoneAccess.Unknown)]
    public void Microphone_access_needs_both_switches(string? global, string? desktop, MicrophoneAccess expected) =>
        Assert.Equal(expected, MicrophonePrivacy.Evaluate(global, desktop));
}
