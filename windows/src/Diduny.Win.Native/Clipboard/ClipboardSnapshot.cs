using Diduny.Win.Core.Logging;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Diduny.Win.Native.Clipboard;

// Port of: PasteboardSnapshot (Diduny/Features/InplaceTranslation/InplaceTranslationService.swift) and
// ClipboardService.snapshot/restore (Diduny/Core/Services/ClipboardService.swift). Spec 02 section 3.2.
/// <summary>
/// The whole clipboard, so the user's clipboard survives a selection round trip. Every format that is memory
/// (<c>HGLOBAL</c>) is copied as bytes; GDI handle formats (<c>CF_BITMAP</c>, <c>CF_ENHMETAFILE</c>, <c>CF_PALETTE</c>,
/// <c>CF_METAFILEPICT</c>), owner-display and private formats are skipped. Images survive as <c>CF_DIB</c>/<c>CF_DIBV5</c>,
/// from which Windows makes the bitmap again. Delayed-render formats are read (rendered) at capture time.
/// Never logs the contents.
/// </summary>
public sealed unsafe class ClipboardSnapshot
{
    private const uint CfBitmap = 2;
    private const uint CfMetafilePict = 3;
    private const uint CfPalette = 9;
    private const uint CfEnhMetafile = 14;
    private const uint CfOwnerDisplay = 0x80;
    private const uint CfDspBitmap = 0x82;
    private const uint CfDspMetafilePict = 0x83;
    private const uint CfDspEnhMetafile = 0x8E;
    private const uint CfPrivateFirst = 0x200;
    private const uint CfGdiObjLast = 0x3FF;

    private readonly List<(uint Format, byte[] Data)> formats;

    private ClipboardSnapshot(List<(uint Format, byte[] Data)> formats) => this.formats = formats;

    /// <summary>The clipboard sequence number: it changes on every clipboard write (the Mac <c>changeCount</c>).</summary>
    public static uint SequenceNumber => PInvoke.GetClipboardSequenceNumber();

    /// <summary>The number of formats kept.</summary>
    public int FormatCount => formats.Count;

    /// <summary>Reads every copyable format; null when the clipboard cannot be opened.</summary>
    public static ClipboardSnapshot? Capture()
    {
        if (!ClipboardWriter.Open())
        {
            Log.Clipboard.Warning($"snapshot: OpenClipboard failed");
            return null;
        }

        var saved = new List<(uint, byte[])>();
        try
        {
            uint format = 0;
            while ((format = PInvoke.EnumClipboardFormats(format)) != 0)
            {
                if (!IsCopyable(format))
                {
                    continue;
                }

                var handle = PInvoke.GetClipboardData(format);
                if (handle.IsNull)
                {
                    continue;
                }

                var hglobal = (HGLOBAL)handle.Value;
                var size = PInvoke.GlobalSize(hglobal);
                if (size == 0)
                {
                    continue; // not memory
                }

                var p = PInvoke.GlobalLock(hglobal);
                if (p is null)
                {
                    continue;
                }

                try
                {
                    saved.Add((format, new ReadOnlySpan<byte>(p, checked((int)size)).ToArray()));
                }
                finally
                {
                    PInvoke.GlobalUnlock(hglobal);
                }
            }
        }
        finally
        {
            PInvoke.CloseClipboard();
        }

        Log.Clipboard.Debug($"snapshot: {saved.Count} formats");
        return new ClipboardSnapshot(saved);
    }

    /// <summary>
    /// Empties the clipboard and writes the saved formats back. Windows rule: the restored copy carries the
    /// clipboard-history exclusion formats, so the user's old item is not added to Win+V history a second time.
    /// </summary>
    public bool Restore()
    {
        using var pause = ClipboardCapturePause.Begin();
        if (!ClipboardWriter.Open())
        {
            Log.Clipboard.Warning($"restore: OpenClipboard failed");
            return false;
        }

        try
        {
            PInvoke.EmptyClipboard();
            var ok = true;
            foreach (var (format, data) in formats)
            {
                ok &= ClipboardWriter.SetData(format, data);
            }

            if (formats.Count > 0)
            {
                AddIfMissing(ClipboardWriter.ExcludeFromMonitorFormat, [0, 0, 0, 0]);
                AddIfMissing(ClipboardWriter.CanIncludeInHistoryFormat, BitConverter.GetBytes(0u));
                AddIfMissing(ClipboardWriter.CanUploadToCloudFormat, BitConverter.GetBytes(0u));
            }

            if (!ok)
            {
                Log.Clipboard.Warning($"restore: some formats failed");
            }

            return ok;
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }

    /// <summary>Restores only when the clipboard still holds the write that left <paramref name="expectedSequence"/>
    /// (a later change is the user's own copy). Returns true when it restored.</summary>
    public bool RestoreIfUnchanged(uint expectedSequence)
    {
        if (SequenceNumber != expectedSequence)
        {
            Log.Clipboard.Info($"restore skipped: clipboard changed since our write");
            return false;
        }

        return Restore();
    }

    /// <summary>Memory formats only: GDI handles, owner-display and private handle formats cannot be copied as bytes.</summary>
    internal static bool IsCopyable(uint format) => format switch
    {
        CfBitmap or CfMetafilePict or CfPalette or CfEnhMetafile => false,
        CfOwnerDisplay or CfDspBitmap or CfDspMetafilePict or CfDspEnhMetafile => false,
        >= CfPrivateFirst and <= CfGdiObjLast => false,
        _ => true,
    };

    private void AddIfMissing(uint format, ReadOnlySpan<byte> data)
    {
        if (!formats.Exists(f => f.Format == format))
        {
            ClipboardWriter.SetData(format, data);
        }
    }
}
