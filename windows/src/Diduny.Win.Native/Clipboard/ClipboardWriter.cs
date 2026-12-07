using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Memory;

namespace Diduny.Win.Native.Clipboard;

/// <summary>
/// Port of the copy half of ClipboardService (spec 01 section 3.4). Dictated text stays on the clipboard and
/// is marked so Windows clipboard history and the cloud clipboard skip it (Mac: org.nspasteboard.TransientType).
/// </summary>
public static unsafe class ClipboardWriter
{
    private const uint CF_UNICODETEXT = 13;
    private const int OpenAttempts = 10;
    private static readonly TimeSpan OpenRetryDelay = TimeSpan.FromMilliseconds(10);

    public static readonly uint ExcludeFromMonitorFormat = PInvoke.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    public static readonly uint CanIncludeInHistoryFormat = PInvoke.RegisterClipboardFormat("CanIncludeInClipboardHistory");
    public static readonly uint CanUploadToCloudFormat = PInvoke.RegisterClipboardFormat("CanUploadToCloudClipboard");

    /// <summary>Puts <paramref name="text"/> on the clipboard. <paramref name="excludeFromHistory"/> adds the three exclusion formats.</summary>
    public static bool SetText(string text, bool excludeFromHistory = true)
    {
        if (!Open())
        {
            Log.Clipboard.Warning($"OpenClipboard failed after {OpenAttempts} attempts");
            return false;
        }

        try
        {
            PInvoke.EmptyClipboard();
            var ok = SetData(CF_UNICODETEXT, MemoryMarshal.AsBytes((text + "\0").AsSpan()));
            if (excludeFromHistory)
            {
                ok &= SetData(ExcludeFromMonitorFormat, [0, 0, 0, 0]);
                ok &= SetData(CanIncludeInHistoryFormat, BitConverter.GetBytes(0u));
                ok &= SetData(CanUploadToCloudFormat, BitConverter.GetBytes(0u));
            }

            return ok;
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }

    public static string? GetText()
    {
        if (!Open())
        {
            return null;
        }

        try
        {
            var handle = PInvoke.GetClipboardData(CF_UNICODETEXT);
            if (handle.IsNull)
            {
                return null;
            }

            var hglobal = (HGLOBAL)handle.Value;
            var p = PInvoke.GlobalLock(hglobal);
            try
            {
                return p is null ? null : new string((char*)p);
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

    /// <summary>True when the format is on the clipboard now.</summary>
    public static bool HasFormat(uint format) => PInvoke.IsClipboardFormatAvailable(format);

    internal static bool Open()
    {
        for (var i = 0; i < OpenAttempts; i++)
        {
            if (PInvoke.OpenClipboard(default))
            {
                return true;
            }

            Thread.Sleep(OpenRetryDelay);
        }

        return false;
    }

    internal static bool SetData(uint format, ReadOnlySpan<byte> bytes)
    {
        var mem = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, (nuint)bytes.Length);
        if (mem.IsNull)
        {
            return false;
        }

        var p = PInvoke.GlobalLock(mem);
        bytes.CopyTo(new Span<byte>(p, bytes.Length));
        PInvoke.GlobalUnlock(mem);

        if (PInvoke.SetClipboardData(format, (HANDLE)mem.Value).IsNull)
        {
            PInvoke.GlobalFree(mem);
            return false;
        }

        return true;
    }
}
