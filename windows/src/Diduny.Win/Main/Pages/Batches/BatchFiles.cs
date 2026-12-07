using Diduny.Win.Core.Logging;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>The media file picker and the file drop of the composer, the Recordings page and the panel link (spec 14 sections 2, 3.1, Q99).</summary>
public static class BatchFiles
{
    // Port of: ImportedMediaPicker.allowedContentTypes, as Windows extensions (spec 14 section 3.1).
    public static readonly IReadOnlyList<string> Extensions =
    [
        ".mp3", ".m4a", ".aac", ".wav", ".aif", ".aiff", ".flac", ".ogg", ".oga", ".opus", ".wma",
        ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".3gp",
    ];

    /// <summary>
    /// Multi-select picker on the main window. The Windows App SDK picker has no title (spec 14 section 3.1
    /// [unverified]): the commit button says "Transcribe". OPEN-QUESTION: no named "All files" choice; the filter has
    /// the media extensions only.
    /// </summary>
    public static async Task<IReadOnlyList<string>> PickAsync(FrameworkElement owner, string commitText)
    {
        if (owner.XamlRoot is null)
        {
            return [];
        }

        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(owner.XamlRoot.ContentIslandEnvironment.AppWindowId)
        {
            CommitButtonText = commitText,
        };
        foreach (var extension in Extensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        try
        {
            var picked = await picker.PickMultipleFilesAsync();
            Log.Ui.Info($"batch files picked count={picked.Count}");
            return [.. picked.Select(p => p.Path)];
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log.Ui.Warning($"batch file picker failed {Log.Error(ex)}");
            return [];
        }
    }

    /// <summary>Accepts a drop of files on <paramref name="target"/>; folders are refused (spec 14 section 2, Q99).</summary>
    public static void AttachDrop(UIElement target, Action<IReadOnlyList<string>> dropped)
    {
        target.AllowDrop = true;
        target.DragOver += (_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.Handled = true;
            }
        };
        target.Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }

            e.Handled = true;
            var deferral = e.GetDeferral();
            try
            {
                var items = await e.DataView.GetStorageItemsAsync();
                var files = items.OfType<IStorageFile>().Select(f => f.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
                Log.Ui.Info($"batch files dropped count={files.Count} refused={items.Count - files.Count}");
                if (files.Count > 0)
                {
                    dropped(files);
                }
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
                Log.Ui.Warning($"batch file drop failed {Log.Error(ex)}");
            }
            finally
            {
                deferral.Complete();
            }
        };
    }
}
