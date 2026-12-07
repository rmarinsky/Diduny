using System.Globalization;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Main.Pages;
using Diduny.Win.Main.Pages.Batches;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

namespace Diduny.Win.Services;

/// <summary>
/// P9 S3: the batch UI, composed (spec 14 sections 2, 3, 8, 10). Until S1 and S2 merge it runs on the in-memory
/// stand-ins: <see cref="InMemoryBatchLibrary"/> (S1 storage and group calls), <see cref="ScriptedFileTranscriptionBatches"/>
/// (S1 service) and <see cref="FakeBatchRemoteMedia"/> (S2 URL rules and sessions). The engines are real (Whisper
/// models). No business logic.
/// </summary>
public sealed class BatchComposition
{
    public BatchComposition(DispatcherQueue dispatcher, Localizer strings, DictationComposition dictation, RecordingsPage page, Action openLocalModels)
    {
        var culture = CultureInfo.GetCultureInfo(strings.Language);
        Library = new InMemoryBatchLibrary(ids => GroupName(page, culture, dictation.Recordings.Items, ids), ids => DeleteAsync(dictation, ids));
        Service = new ScriptedFileTranscriptionBatches(Library, dispatcher);
        RemoteMedia = new FakeBatchRemoteMedia(strings["Batch_SessionNoBrowser"]);
        Services = new BatchUiServices
        {
            Service = Service,
            Library = Library,
            RemoteMedia = RemoteMedia,
            Engines = new WhisperBatchEngines(dictation.WhisperModels, dictation.Engines.Modes),
            OpenLocalModels = openLocalModels,
            Transcribe = async ids =>
            {
                foreach (var id in ids)
                {
                    await dictation.Recordings.ProcessAsync(id);
                }
            },
        };
        page.Batches = Services;
    }

    public InMemoryBatchLibrary Library { get; }

    public ScriptedFileTranscriptionBatches Service { get; }

    public FakeBatchRemoteMedia RemoteMedia { get; }

    public BatchUiServices Services { get; }

    /// <summary>Ctrl+Shift+B in the main window only, not global (spec 14 section 2, Q103).</summary>
    public static void AddAccelerator(UIElement root, Action open)
    {
        var accelerator = new KeyboardAccelerator { Key = VirtualKey.B, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift };
        accelerator.Invoked += (_, e) =>
        {
            e.Handled = true;
            Log.Ui.Info($"batch composer shortcut");
            open();
        };
        root.KeyboardAccelerators.Add(accelerator);
        root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }

    // Port of: RecordingsGroupName.defaultName: "<type name>, <d MMM>, <HH:mm>" of the first part. The Mac calendar
    // title comes first; Windows rows carry no calendar title yet (S1 brings the real port: pending integration).
    internal static string GroupName(RecordingsPage page, CultureInfo culture, IEnumerable<RecordingRowItem> items, IReadOnlyList<Guid> ids)
    {
        var first = items.Where(r => ids.Contains(r.Id)).OrderBy(r => r.CreatedAt).FirstOrDefault();
        if (first is null)
        {
            return string.Empty;
        }

        var when = first.CreatedAt.ToLocalTime();
        return $"{page.TypeName(first.Kind)}, {when.ToString("d MMM", culture)}, {when.ToString("HH:mm", culture)}";
    }

    private static async Task<bool> DeleteAsync(DictationComposition dictation, IReadOnlyList<Guid> ids)
    {
        try
        {
            await dictation.Recordings.DeleteAsync(ids);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Ui.Warning($"batch recordings delete failed {Log.Error(ex)}");
            return false;
        }
    }
}
