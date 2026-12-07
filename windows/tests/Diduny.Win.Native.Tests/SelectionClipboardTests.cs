using Diduny.Win.Native.Clipboard;
using Diduny.Win.Native.Overlay;

namespace Diduny.Win.Native.Tests;

/// <summary>Spec 02 sections 3.2 and 3.7: clipboard snapshot, the round-trip lock, the timings and the hint placement.</summary>
[Collection("Clipboard")]
public sealed class SelectionClipboardTests
{
    [Theory]
    [InlineData(2u, false)] // CF_BITMAP
    [InlineData(3u, false)] // CF_METAFILEPICT
    [InlineData(9u, false)] // CF_PALETTE
    [InlineData(14u, false)] // CF_ENHMETAFILE
    [InlineData(0x80u, false)] // CF_OWNERDISPLAY
    [InlineData(0x8Eu, false)] // CF_DSPENHMETAFILE
    [InlineData(0x200u, false)] // CF_PRIVATEFIRST
    [InlineData(0x3FFu, false)] // CF_GDIOBJLAST
    [InlineData(1u, true)] // CF_TEXT
    [InlineData(8u, true)] // CF_DIB
    [InlineData(13u, true)] // CF_UNICODETEXT
    [InlineData(15u, true)] // CF_HDROP
    [InlineData(17u, true)] // CF_DIBV5
    [InlineData(0xC100u, true)] // a registered format
    public void Only_memory_formats_are_copied(uint format, bool copyable) =>
        Assert.Equal(copyable, ClipboardSnapshot.IsCopyable(format));

    [Fact]
    public void Timings_follow_the_spec()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(40), SelectionClipboard.PollInterval);
        Assert.Equal(TimeSpan.FromMilliseconds(800), SelectionClipboard.CaptureTimeout);
        Assert.Equal(TimeSpan.FromMilliseconds(400), SelectionClipboard.ConvertCaptureTimeout);
        Assert.Equal(TimeSpan.FromMilliseconds(400), SelectionClipboard.InPlaceRestoreDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(500), SelectionClipboard.ConvertRestoreDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(30), SelectionClipboard.ModifierPollInterval);
        Assert.Equal(TimeSpan.FromMilliseconds(300), SelectionClipboard.ModifierWaitLimit);
    }

    [Fact]
    public async Task The_round_trip_lock_lets_one_flow_in_at_a_time()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await ClipboardRoundTrip.AcquireAsync(ct);
        var second = ClipboardRoundTrip.AcquireAsync(ct);
        await Task.Delay(50, ct);
        Assert.False(second.IsCompleted);

        first.Dispose();
        first.Dispose(); // a second dispose does not release twice
        using var held = await second.WaitAsync(TimeSpan.FromSeconds(5), ct);
        var third = ClipboardRoundTrip.AcquireAsync(ct);
        await Task.Delay(50, ct);
        Assert.False(third.IsCompleted);
        held.Dispose();
        (await third.WaitAsync(TimeSpan.FromSeconds(5), ct)).Dispose();
    }

    [Fact]
    public void Snapshot_restores_text_and_the_sequence_number_tracks_writes()
    {
        // Uses the real clipboard; the user's clipboard is saved first and put back at the end.
        var user = ClipboardSnapshot.Capture();
        Assert.NotNull(user);
        try
        {
            Assert.True(ClipboardWriter.SetText("before", excludeFromHistory: true));
            var saved = ClipboardSnapshot.Capture()!;
            Assert.True(saved.FormatCount > 0);

            Assert.True(ClipboardWriter.SetText("ours", excludeFromHistory: true));
            var written = ClipboardSnapshot.SequenceNumber;
            Assert.True(saved.RestoreIfUnchanged(written));
            Assert.Equal("before", ClipboardWriter.GetText());

            // A later write (the user's own copy) blocks the restore.
            Assert.True(ClipboardWriter.SetText("ours", excludeFromHistory: true));
            written = ClipboardSnapshot.SequenceNumber;
            Assert.True(ClipboardWriter.SetText("user copy", excludeFromHistory: true));
            Assert.NotEqual(written, ClipboardSnapshot.SequenceNumber);
            Assert.False(saved.RestoreIfUnchanged(written));
            Assert.Equal("user copy", ClipboardWriter.GetText());
        }
        finally
        {
            user!.Restore();
        }
    }

    [Fact]
    public void Hint_goes_right_of_and_below_the_point_and_stays_on_the_work_area()
    {
        var work = new PixelRect(0, 0, 1920, 1040);
        Assert.Equal(new PixelRect(114, 106, 314, 138), HintPlacement.Frame(100, 100, 200, 32, work, 1.0));
        // 150%: offsets scale (14 → 21, 6 → 9).
        Assert.Equal(new PixelRect(121, 109, 421, 157), HintPlacement.Frame(100, 100, 300, 48, work, 1.5));
        // Near the bottom-right corner the hint is pushed back inside, 8 px from the edges.
        Assert.Equal(new PixelRect(1712, 1000, 1912, 1032), HintPlacement.Frame(1910, 1030, 200, 32, work, 1.0));
        // A monitor at negative coordinates.
        var left = new PixelRect(-1920, 0, 0, 1080);
        Assert.Equal(new PixelRect(-1912, 8, -1712, 40), HintPlacement.Frame(-2000, -50, 200, 32, left, 1.0));
    }
}
