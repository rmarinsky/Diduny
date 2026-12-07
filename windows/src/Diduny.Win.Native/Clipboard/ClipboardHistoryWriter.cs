using System.Text;
using Diduny.Win.Core.Logging;
using Windows.Win32;

namespace Diduny.Win.Native.Clipboard;

// Port of: GeneralClipboardPasteboard.write(text:/png:/fileURLs:) (Diduny/Features/Clipboard/ClipboardHistoryService.swift).
/// <summary>
/// The palette pick (spec 10 section 16.1): puts a history entry back on the clipboard as the user's own copy, with no
/// exclusion formats: text, PNG plus CF_DIB, or CF_HDROP. Callers hold the capture pause. Never logs the content.
/// </summary>
public static class ClipboardHistoryWriter
{
    internal const uint CfDib = 8;
    internal const uint CfHdrop = 15;
    private const int DropFilesSize = 20;

    public static readonly uint PngFormat = PInvoke.RegisterClipboardFormat("PNG");

    public static bool WriteText(string text) => ClipboardWriter.SetText(text, excludeFromHistory: false);

    public static bool WritePng(byte[] png)
    {
        var dib = ClipboardImageCodec.DibFromPng(png);
        return Write((PngFormat, png), dib is null ? default : (CfDib, dib));
    }

    public static bool WriteFiles(IReadOnlyList<string> paths) => Write((CfHdrop, DropFiles(paths)), default);

    /// <summary>DROPFILES (pFiles = 20, fWide) followed by the paths, each NUL-terminated, and a final NUL.</summary>
    internal static byte[] DropFiles(IReadOnlyList<string> paths)
    {
        var list = Encoding.Unicode.GetBytes(string.Concat(paths.Select(p => p + "\0")) + "\0");
        var data = new byte[DropFilesSize + list.Length];
        BitConverter.GetBytes(DropFilesSize).CopyTo(data, 0);
        BitConverter.GetBytes(1).CopyTo(data, 16);
        list.CopyTo(data, DropFilesSize);
        return data;
    }

    /// <summary>The paths of a DROPFILES block; empty when it is not one.</summary>
    internal static IReadOnlyList<string> ParseDropFiles(ReadOnlySpan<byte> data)
    {
        if (data.Length < DropFilesSize)
        {
            return [];
        }

        var offset = BitConverter.ToInt32(data);
        var wide = BitConverter.ToInt32(data[16..]) != 0;
        if (offset < DropFilesSize || offset >= data.Length)
        {
            return [];
        }

        var text = wide ? Encoding.Unicode.GetString(data[offset..]) : Encoding.Default.GetString(data[offset..]);
        var end = text.IndexOf("\0\0", StringComparison.Ordinal);
        return (end >= 0 ? text[..end] : text).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool Write((uint Format, byte[] Data) first, (uint Format, byte[]? Data) second)
    {
        if (!ClipboardWriter.Open())
        {
            Log.Clipboard.Warning($"history write: OpenClipboard failed");
            return false;
        }

        try
        {
            PInvoke.EmptyClipboard();
            var ok = ClipboardWriter.SetData(first.Format, first.Data);
            if (second.Data is { } data)
            {
                ok &= ClipboardWriter.SetData(second.Format, data);
            }

            return ok;
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }
}
