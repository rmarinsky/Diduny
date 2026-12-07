using System.Diagnostics;
using Diduny.Win.Core.Clipboard;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace Diduny.Win.Native.Clipboard;

// Port of: GeneralClipboardPasteboard and ClipboardHistoryService.frontmostApplication
// (Diduny/Features/Clipboard/ClipboardHistoryService.swift). Spec 10 section 15.1, Windows column.
/// <summary>
/// The system clipboard for the history: the exclusion marks, CF_HDROP paths, CF_UNICODETEXT, and an image from the
/// registered "PNG" format, CF_DIBV5 or CF_DIB (encoded with WIC). Each read opens the clipboard once; the service
/// drops a read when the sequence number moved meanwhile. Never logs the content.
/// </summary>
public sealed unsafe class WindowsClipboardSource : IClipboardSource
{
    private const uint CfDibV5 = 17;

    public static readonly uint ViewerIgnoreFormat = PInvoke.RegisterClipboardFormat("Clipboard Viewer Ignore");

    public uint SequenceNumber => PInvoke.GetClipboardSequenceNumber();

    public ClipboardMarkers Markers()
    {
        var exclude = PInvoke.IsClipboardFormatAvailable(ClipboardWriter.ExcludeFromMonitorFormat);
        var ignore = PInvoke.IsClipboardFormatAvailable(ViewerIgnoreFormat);
        var history = PInvoke.IsClipboardFormatAvailable(ClipboardWriter.CanIncludeInHistoryFormat)
            && Read(ClipboardWriter.CanIncludeInHistoryFormat) is { Length: >= 4 } value
            && BitConverter.ToUInt32(value) == 0;
        return new ClipboardMarkers(exclude, history, ignore);
    }

    public IReadOnlyList<string> FilePaths() =>
        PInvoke.IsClipboardFormatAvailable(ClipboardHistoryWriter.CfHdrop) && Read(ClipboardHistoryWriter.CfHdrop) is { } data
            ? ClipboardHistoryWriter.ParseDropFiles(data)
            : [];

    public string? Text() => ClipboardWriter.GetText();

    public ClipboardImage? Image()
    {
        if (PInvoke.IsClipboardFormatAvailable(ClipboardHistoryWriter.PngFormat) && Read(ClipboardHistoryWriter.PngFormat) is { } png
            && ClipboardImageCodec.Encode(png) is { } fromPng)
        {
            return fromPng;
        }

        foreach (var format in new[] { CfDibV5, ClipboardHistoryWriter.CfDib })
        {
            if (PInvoke.IsClipboardFormatAvailable(format) && Read(format) is { } dib && ClipboardImageCodec.BmpFromDib(dib) is { } bmp)
            {
                return ClipboardImageCodec.Encode(bmp);
            }
        }

        return null;
    }

    public bool WriteText(string text) => ClipboardHistoryWriter.WriteText(text);

    public bool WritePng(byte[] png) => ClipboardHistoryWriter.WritePng(png);

    public bool WriteFiles(IReadOnlyList<string> paths) => ClipboardHistoryWriter.WriteFiles(paths);

    /// <summary>The app that owns the window in front: its file description (else the file name without .exe) and its
    /// lowercase image name ("chrome.exe") as the bundle id.</summary>
    public static ClipboardSourceApp ForegroundApp()
    {
        var hwnd = PInvoke.GetForegroundWindow();
        uint pid = 0;
        if (hwnd.IsNull || PInvoke.GetWindowThreadProcessId(hwnd, &pid) == 0 || pid == 0)
        {
            return ClipboardSourceApp.Unknown;
        }

        var process = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == default)
        {
            return ClipboardSourceApp.Unknown;
        }

        string path;
        try
        {
            var buffer = stackalloc char[1024];
            var size = 1024u;
            if (!PInvoke.QueryFullProcessImageName(process, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buffer, &size))
            {
                return ClipboardSourceApp.Unknown;
            }

            path = new string(buffer, 0, (int)size);
        }
        finally
        {
            PInvoke.CloseHandle(process);
        }

        string? description = null;
        try
        {
            description = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
        }
        catch (FileNotFoundException)
        {
        }

        var name = string.IsNullOrEmpty(description) ? Path.GetFileNameWithoutExtension(path) : description;
        return new ClipboardSourceApp(name, Path.GetFileName(path).ToLowerInvariant());
    }

    /// <summary>The bytes of one memory format; null when the clipboard cannot be opened or the format is not memory.</summary>
    private static byte[]? Read(uint format)
    {
        if (!ClipboardWriter.Open())
        {
            return null;
        }

        try
        {
            var handle = PInvoke.GetClipboardData(format);
            if (handle.IsNull)
            {
                return null;
            }

            var hglobal = (HGLOBAL)handle.Value;
            var size = PInvoke.GlobalSize(hglobal);
            var p = size == 0 ? null : PInvoke.GlobalLock(hglobal);
            if (p is null)
            {
                return null;
            }

            try
            {
                return new ReadOnlySpan<byte>(p, checked((int)size)).ToArray();
            }
            finally
            {
                PInvoke.GlobalUnlock(hglobal);
            }
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }
}
