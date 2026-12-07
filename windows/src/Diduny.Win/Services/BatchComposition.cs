using System.Globalization;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.RemoteMedia;
using Diduny.Win.Core.Settings;
using Diduny.Win.Main.Pages;
using Diduny.Win.Main.Pages.Batches;
using Diduny.Win.Native.Media;
using Diduny.Win.Native.RemoteMedia;
using Diduny.Win.Native.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

namespace Diduny.Win.Services;

/// <summary>
/// P9: batches, files, URLs and groups, composed (spec 14 sections 2-13). S1's <see cref="FileTranscriptionBatchService"/>
/// on <see cref="TranscriptionBatchStorage"/> and <see cref="LibraryBatchRecordingStore"/>, S2's Media Foundation decoder,
/// YouTube extractor, runtime manager and browser sessions, S3's UI. Files and URLs run on this PC only (OPEN-QUESTION
/// Q90): Whisper (Parakeet is hidden, Q20). No business logic: it only connects the parts. Create it on the UI thread
/// (the service runs on that thread's context, as the Mac <c>@MainActor</c>).
/// </summary>
public sealed class BatchComposition : IDisposable
{
    private readonly HttpClient runtimeHttp = new() { Timeout = TimeSpan.FromMinutes(20) };

    public BatchComposition(
        DispatcherQueue dispatcher, SettingsStore settings, Localizer strings, DictationComposition dictation, RecordingsPage page, Action openLocalModels)
    {
        var culture = CultureInfo.GetCultureInfo(strings.Language);
        var text = dictation.BatchText;
        var engines = dictation.Engines;
        var models = dictation.WhisperModels;

        Runtime = new RemoteMediaRuntimeManager(runtimeHttp, new SandboxedRuntimeSmokeCheck(), new SettingsRemoteMediaRuntimeSettings(settings));
        RemoteMedia = new LiveBatchRemoteMedia(settings, Runtime, key => strings[key]);
        Library = new StorageBatchLibrary(
            dictation.BatchStorage,
            dictation.Library,
            dispatcher,
            parts => RecordingsGroupName.DefaultName(parts, culture, typeName: r => page.TypeName(r.Type)));
        Service = new FileTranscriptionBatchService(
            new ImportedMediaDecoder(),
            new LiveFileBatchTranscriber(
                engines,
                () => dictation.Auth.IsLoggedIn,
                name => WhisperModelCatalog.Find(name) is { } model && models.IsDownloaded(model),
                () => settings.WhisperPrompt.Length > 0 ? settings.WhisperPrompt : null,
                text),
            new LibraryBatchRecordingStore(dictation.Library),
            () => FileTranscriptionSettingsSnapshot.Resolve(
                engines.Modes,
                id => engines.Readiness(id, SttJob.File),
                models.State,
                settings.SpeechLanguageHints,
                settings.SelectedWhisperModel,
                text),
            () =>
            {
                // The completion sound has no asset yet on Windows (as dictation and meetings): only the setting is read.
                if (dictation.DictationSettings.PlaySoundOnCompletion)
                {
                    Log.Ui.Debug($"batch completion sound (no asset yet)");
                }
            },
            new BundledRemoteMediaExtractor(Runtime),
            () => new BrowserSessionChoice(RemoteMedia.Selected),
            () => settings.RemoteMediaRightsAcknowledged,
            dictation.BatchStorage,
            keepAwake: () => new KeepAwakeScope(),
            text: text);
        Services = new BatchUiServices
        {
            Service = Service,
            Library = Library,
            RemoteMedia = RemoteMedia,
            Engines = new WhisperBatchEngines(models, engines.Modes),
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

    public StorageBatchLibrary Library { get; }

    public FileTranscriptionBatchService Service { get; }

    public LiveBatchRemoteMedia RemoteMedia { get; }

    public RemoteMediaRuntimeManager Runtime { get; }

    public BatchUiServices Services { get; }

    /// <summary>The batch texts in the UI language: the <c>Batch_*</c>, <c>Media_*</c> and <c>Remote_*</c> keys.</summary>
    public static BatchText Text(Localizer strings) => new(key =>
    {
        try
        {
            return strings[key] is { Length: > 0 } value ? value : null;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or KeyNotFoundException)
        {
            return null;
        }
    });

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

    /// <summary>Port of: RecordingsGroupName.defaultName for the demo's rows (the app passes the library's recordings).</summary>
    internal static string GroupName(RecordingsPage page, CultureInfo culture, IEnumerable<RecordingRowItem> items, IReadOnlyList<Guid> ids)
    {
        var parts = items.Where(r => ids.Contains(r.Id)).Select(r => r.Source).OfType<Recording>().ToList();
        if (parts.Count > 0)
        {
            return RecordingsGroupName.DefaultName(parts, culture, typeName: r => page.TypeName(r.Type));
        }

        var first = items.Where(r => ids.Contains(r.Id)).OrderBy(r => r.CreatedAt).FirstOrDefault();
        if (first is null)
        {
            return string.Empty;
        }

        var when = first.CreatedAt.ToLocalTime();
        return $"{page.TypeName(first.Kind)}, {when.ToString("d MMM", culture)}, {when.ToString("HH:mm", culture)}";
    }

    public void Dispose()
    {
        // Mac parity: a quit does not mark items cancelled; the stored batch reads as interrupted and Retry resumes it.
        Service.Dispose();
        runtimeHttp.Dispose();
    }

    /// <summary>Keeps the PC awake while a batch runs (Mac <c>idleSystemSleepDisabled</c>); on the service's thread.</summary>
    private sealed class KeepAwakeScope : IDisposable
    {
        private bool ended;

        public KeepAwakeScope() => KeepAwake.Begin();

        public void Dispose()
        {
            if (!ended)
            {
                ended = true;
                KeepAwake.End();
            }
        }
    }
}
