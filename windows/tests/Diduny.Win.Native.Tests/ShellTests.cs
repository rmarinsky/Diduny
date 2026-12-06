using Diduny.Win.Native.Shell;

namespace Diduny.Win.Native.Tests;

/// <summary>Recycle Bin delete (OPEN-QUESTIONS Q12), the microphone privacy rule and the tray pin check (spec 05 section 4.2).</summary>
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

    [Fact]
    public void Tray_pin_reads_the_entry_of_this_exe()
    {
        const string exe = @"C:\Program Files\Diduny\Diduny.exe";
        Assert.True(TrayIconPin.Evaluate([(@"D:\Tools\app.exe", 0), (exe.ToUpperInvariant(), 1)], exe));
        Assert.False(TrayIconPin.Evaluate([(exe, 0)], exe));
        Assert.False(TrayIconPin.Evaluate([(exe, null)], exe));
        Assert.True(TrayIconPin.Evaluate([(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Diduny\Diduny.exe", 1)], exe));
        Assert.Null(TrayIconPin.Evaluate([(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Other\Diduny.exe", 1), (null, 1)], exe));
        Assert.Null(TrayIconPin.Evaluate([], exe));
    }
}
