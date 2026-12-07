using Diduny.Win.Core.Clipboard;
using Diduny.Win.Core.Settings;
using Diduny.Win.Native.Clipboard;

namespace Diduny.Win.Native.Tests;

/// <summary>
/// Spec 10 sections 15.1 and 16.1 on the real clipboard: the listener records a plain copy once and skips Diduny's
/// marked writes, the WIC image path, CF_HDROP, and the capture pause. Replaces the Mac ClipboardSyntheticEventTests
/// case "delivered text is marked transient but a user copy is not" and the store's TIFF and "not an image" cases.
/// </summary>
[Collection("Clipboard")]
public sealed class ClipboardHistoryNativeTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "diduny-clipboard-native-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        ClipboardCapturePause.Attach(null);
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private (ClipboardHistoryService Service, ClipboardHistoryStore Store) MakeService()
    {
        var settings = SettingsStore.Load(Path.Combine(root, "settings.json"));
        var store = new ClipboardHistoryStore(Path.Combine(root, "Clipboard"));
        var service = new ClipboardHistoryService(store, new WindowsClipboardSource(), settings, () => new ClipboardSourceApp("Test", "test.exe"));
        service.Start();
        return (service, store);
    }

    private static async Task<bool> WaitFor(Func<bool> condition, int milliseconds)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        return condition();
    }

    [Fact]
    public async Task The_listener_records_a_plain_copy_once_and_skips_text_with_the_exclusion_formats()
    {
        var (service, store) = MakeService();
        using var listener = new ClipboardListener(service.Poll);
        listener.Start();

        Assert.True(ClipboardWriter.SetText("diduny marked " + Guid.NewGuid()));
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Assert.Empty(store.Entries);

        var text = "diduny plain " + Guid.NewGuid();
        Assert.True(ClipboardWriter.SetText(text, excludeFromHistory: false));
        Assert.True(await WaitFor(() => store.Entries.Count == 1, 3000));
        Assert.Equal(text, store.Entries[0].Text);
        Assert.Equal("Test", store.Entries[0].AppName);

        Assert.True(ClipboardWriter.SetText(text, excludeFromHistory: false));
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Assert.Single(store.Entries);
    }

    [Fact]
    public async Task A_round_trip_under_the_capture_pause_records_nothing()
    {
        var (service, store) = MakeService();
        ClipboardCapturePause.Attach(service);
        using var listener = new ClipboardListener(service.Poll);
        listener.Start();

        var saved = ClipboardSnapshot.Capture()!;
        using (ClipboardCapturePause.Begin())
        {
            Assert.True(ClipboardWriter.SetText("selection " + Guid.NewGuid(), excludeFromHistory: false));
            saved.Restore();
        }

        await Task.Delay(400, TestContext.Current.CancellationToken);
        Assert.Empty(store.Entries);
    }

    [Fact]
    public void A_png_put_back_reads_as_the_same_image_and_also_as_a_dib()
    {
        var bmp = ClipboardImageCodec.BmpFromDib(Dib(600, 300))!;
        var image = ClipboardImageCodec.Encode(bmp);
        Assert.NotNull(image);
        Assert.Equal(600, image.PixelWidth);
        Assert.Equal(300, image.PixelHeight);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], image.Png[..4]);
        Assert.NotNull(image.ThumbnailJpeg);
        var thumbnail = ClipboardImageCodec.Encode(image.ThumbnailJpeg!)!;
        Assert.Equal(ClipboardHistoryStore.ThumbnailPixelSize, Math.Max(thumbnail.PixelWidth, thumbnail.PixelHeight));

        Assert.True(ClipboardHistoryWriter.WritePng(image.Png));
        var source = new WindowsClipboardSource();
        Assert.True(WindowsClipboardSource.ViewerIgnoreFormat != 0);
        Assert.Equal(ClipboardMarkers.None, source.Markers());
        var read = source.Image();
        Assert.NotNull(read);
        Assert.Equal(600, read.PixelWidth);
        Assert.True(ClipboardWriter.HasFormat(8)); // CF_DIB for apps that do not read PNG
    }

    [Fact]
    public void Data_that_is_not_an_image_gives_nothing()
    {
        Assert.Null(ClipboardImageCodec.Encode("not an image"u8.ToArray()));
        Assert.Null(ClipboardImageCodec.BmpFromDib([1, 2, 3]));
    }

    [Fact]
    public void Files_are_written_and_read_as_CF_HDROP_paths()
    {
        string[] paths = [@"C:\tmp\report.pdf", @"C:\tmp\Звіт.png"];
        Assert.Equal(paths, ClipboardHistoryWriter.ParseDropFiles(ClipboardHistoryWriter.DropFiles(paths)));

        Assert.True(ClipboardHistoryWriter.WriteFiles(paths));
        Assert.Equal(paths, new WindowsClipboardSource().FilePaths());
    }

    [Fact]
    public void Dictated_text_is_marked_and_a_user_copy_is_not()
    {
        var source = new WindowsClipboardSource();
        Assert.True(ClipboardWriter.SetText("dictated"));
        Assert.True(ClipboardCapturePolicy.IsMarked(source.Markers()));
        Assert.Equal(new ClipboardMarkers(true, true, false), source.Markers());

        Assert.True(ClipboardHistoryWriter.WriteText("copied"));
        Assert.False(ClipboardCapturePolicy.IsMarked(source.Markers()));
        Assert.Equal("copied", source.Text());
    }

    /// <summary>A 32 bpp BI_RGB packed DIB filled with one colour.</summary>
    private static byte[] Dib(int width, int height)
    {
        var dib = new byte[40 + (width * height * 4)];
        BitConverter.GetBytes(40).CopyTo(dib, 0);
        BitConverter.GetBytes(width).CopyTo(dib, 4);
        BitConverter.GetBytes(height).CopyTo(dib, 8);
        BitConverter.GetBytes((short)1).CopyTo(dib, 12);
        BitConverter.GetBytes((short)32).CopyTo(dib, 14);
        for (var i = 40; i < dib.Length; i += 4)
        {
            dib[i] = 200;
            dib[i + 1] = 120;
            dib[i + 2] = 40;
            dib[i + 3] = 255;
        }

        return dib;
    }
}
