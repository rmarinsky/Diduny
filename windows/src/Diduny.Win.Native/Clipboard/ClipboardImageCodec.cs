using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Diduny.Win.Core.Clipboard;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Diduny.Win.Native.Clipboard;

// Port of: the image half of ClipboardHistoryStore.addImage (Diduny/Features/Clipboard/ClipboardHistoryStore.swift):
// PNG data is kept as it is, other data becomes one PNG; the thumbnail is a JPEG (quality 0.8) whose longest side is
// 320 px. Windows decodes with WIC (Windows.Graphics.Imaging). A CF_DIB/CF_DIBV5 gets a BITMAPFILEHEADER first.
/// <summary>Encodes clipboard images for the history and makes a CF_DIB back from a PNG. Blocking: call off the UI thread.</summary>
public static class ClipboardImageCodec
{
    private const int FileHeaderSize = 14;
    private const uint BiBitfields = 3;

    /// <summary>PNG (or BMP) bytes → the history image; null when the data is not an image.</summary>
    public static ClipboardImage? Encode(byte[] data)
    {
        try
        {
            using var input = Stream(data);
            var decoder = BitmapDecoder.CreateAsync(input).AsTask().GetAwaiter().GetResult();
            var isPng = decoder.DecoderInformation.CodecId == BitmapDecoder.PngDecoderId;
            using var bitmap = decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, isPng ? BitmapAlphaMode.Premultiplied : BitmapAlphaMode.Ignore)
                .AsTask().GetAwaiter().GetResult();
            var png = isPng ? data : EncodeBitmap(bitmap, BitmapEncoder.PngEncoderId, null);
            return new ClipboardImage(png, Thumbnail(bitmap), bitmap.PixelWidth, bitmap.PixelHeight);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A packed DIB (CF_DIB or CF_DIBV5) as a .bmp file: the 14-byte file header plus the DIB.</summary>
    public static byte[]? BmpFromDib(byte[] dib)
    {
        if (dib.Length < 40)
        {
            return null;
        }

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(dib);
        var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14));
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(16));
        var colorsUsed = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(32));
        var colors = colorsUsed != 0 ? colorsUsed : bitCount <= 8 ? 1u << bitCount : 0u;
        var masks = headerSize == 40 && compression == BiBitfields ? 12u : 0u;
        var offset = FileHeaderSize + headerSize + masks + (colors * 4);

        var bmp = new byte[FileHeaderSize + dib.Length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2), (uint)bmp.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10), offset);
        dib.CopyTo(bmp, FileHeaderSize);
        return bmp;
    }

    /// <summary>A PNG as a packed CF_DIB: BITMAPINFOHEADER, 32 bpp BI_RGB, bottom-up rows. Null when it does not decode.</summary>
    public static byte[]? DibFromPng(byte[] png)
    {
        try
        {
            using var input = Stream(png);
            var decoder = BitmapDecoder.CreateAsync(input).AsTask().GetAwaiter().GetResult();
            var pixels = decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(),
                    ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)
                .AsTask().GetAwaiter().GetResult().DetachPixelData();
            var width = (int)decoder.PixelWidth;
            var height = (int)decoder.PixelHeight;
            var stride = width * 4;
            var dib = new byte[40 + pixels.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(dib, 40);
            BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), width);
            BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), height); // positive: bottom-up
            BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 32);
            BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(20), (uint)pixels.Length);
            for (var row = 0; row < height; row++)
            {
                Array.Copy(pixels, row * stride, dib, 40 + ((height - 1 - row) * stride), stride);
            }

            return dib;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static byte[]? Thumbnail(SoftwareBitmap bitmap)
    {
        var longest = Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
        var scale = longest > ClipboardHistoryStore.ThumbnailPixelSize ? (double)ClipboardHistoryStore.ThumbnailPixelSize / longest : 1.0;
        try
        {
            return EncodeBitmap(bitmap, BitmapEncoder.JpegEncoderId, encoder =>
            {
                encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, Math.Round(bitmap.PixelWidth * scale));
                encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, Math.Round(bitmap.PixelHeight * scale));
                encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
            });
        }
        catch (Exception ex) when (ex is COMException or ArgumentException)
        {
            return null;
        }
    }

    private static byte[] EncodeBitmap(SoftwareBitmap bitmap, Guid encoderId, Action<BitmapEncoder>? configure)
    {
        using var output = new InMemoryRandomAccessStream();
        var options = encoderId == BitmapEncoder.JpegEncoderId
            ? new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.8f, Windows.Foundation.PropertyType.Single) }
            : null;
        var encoder = (options is null
            ? BitmapEncoder.CreateAsync(encoderId, output)
            : BitmapEncoder.CreateAsync(encoderId, output, options)).AsTask().GetAwaiter().GetResult();
        // JPEG has no alpha: give it an opaque copy.
        using var source = encoderId == BitmapEncoder.JpegEncoderId
            ? SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore)
            : SoftwareBitmap.Copy(bitmap);
        encoder.SetSoftwareBitmap(source);
        configure?.Invoke(encoder);
        encoder.FlushAsync().AsTask().GetAwaiter().GetResult();
        var bytes = new byte[output.Size];
        output.Seek(0);
        using var reader = new DataReader(output.GetInputStreamAt(0));
        reader.LoadAsync((uint)output.Size).AsTask().GetAwaiter().GetResult();
        reader.ReadBytes(bytes);
        return bytes;
    }

    private static InMemoryRandomAccessStream Stream(byte[] data)
    {
        var stream = new InMemoryRandomAccessStream();
        stream.WriteAsync(data.AsBuffer()).AsTask().GetAwaiter().GetResult();
        stream.Seek(0);
        return stream;
    }
}
