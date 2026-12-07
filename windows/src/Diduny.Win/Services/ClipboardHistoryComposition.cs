using Diduny.Win.Core.Clipboard;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;
using Diduny.Win.Native.Clipboard;
using Diduny.Win.Native.Input;
using Diduny.Win.Palette;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;

namespace Diduny.Win.Services;

/// <summary>
/// The clipboard history (spec 10 sections 15 and 16), composed: the store under the app data folder, the Windows
/// clipboard, the listener (on while "Keep the clipboard for" is not Never), the 60 s prune, the capture pause of the
/// round trips, and the Ctrl+Alt+H palette with pick-and-paste. No business logic. Create it on the UI thread.
/// </summary>
public sealed partial class ClipboardHistoryComposition : IDisposable
{
    /// <summary>HistoryPaletteWindowController.closeAndPaste: up to 20 checks 25 ms apart for the target to be in front.</summary>
    private const int ForegroundPolls = 20;
    private static readonly TimeSpan ForegroundPollInterval = TimeSpan.FromMilliseconds(25);

    private readonly DispatcherQueue dispatcher;
    private readonly SettingsStore settings;
    private readonly Localizer strings;
    private readonly Action openGeneral;
    private readonly Action<string> showToast;
    private readonly ClipboardListener listener;
    private readonly Timer pruneTimer;
    private readonly ClipboardRowText rows;
    private HistoryPaletteWindow? window;
    private HistoryPaletteModel? model;
    private nint previousWindow;

    public ClipboardHistoryComposition(DispatcherQueue dispatcher, AppPaths paths, SettingsStore settings, Localizer strings, Action openGeneral, Action<string> showToast)
    {
        this.dispatcher = dispatcher;
        this.settings = settings;
        this.strings = strings;
        this.openGeneral = openGeneral;
        this.showToast = showToast;
        rows = new ClipboardRowText(key => strings[key]);
        Store = new ClipboardHistoryStore(Path.Combine(paths.Root, "Clipboard"));
        Service = new ClipboardHistoryService(Store, new WindowsClipboardSource(), settings, WindowsClipboardSource.ForegroundApp);
        listener = new ClipboardListener(Service.Poll);
        pruneTimer = new Timer(_ => Service.Poll(), null, ClipboardHistoryService.PruneInterval, ClipboardHistoryService.PruneInterval);
        ClipboardCapturePause.Attach(Service);
        Service.Start();
        ApplyRetention();
        settings.Changed += key =>
        {
            if (key == SettingsStore.Keys.ClipboardRetention)
            {
                dispatcher.TryEnqueue(() =>
                {
                    Service.RetentionChanged();
                    ApplyRetention();
                });
            }
        };
        Store.Changed += () => dispatcher.TryEnqueue(() =>
        {
            if (window?.IsShown == true)
            {
                window.Refresh();
            }
        });
        Log.Clipboard.Info($"history started entries={Store.Entries.Count} retention={settings.ClipboardRetention}");
    }

    public ClipboardHistoryStore Store { get; }

    public ClipboardHistoryService Service { get; }

    /// <summary>Mac recordDelivery: one entry for text Diduny delivered.</summary>
    public void RecordDelivery(string text, ClipboardEntryOrigin origin, bool pasted) => Service.RecordDelivery(text, origin, pasted);

    /// <summary>Ctrl+Alt+H: opens the palette, or closes it when it is open.</summary>
    public void TogglePalette()
    {
        if (window?.IsShown == true)
        {
            Close(restoreFocus: true);
            return;
        }

        previousWindow = GetForegroundWindow();
        if (window is null)
        {
            model = new HistoryPaletteModel(Service, settings, rows) { Picked = () => _ = CloseAndPasteAsync() };
            window = new HistoryPaletteWindow(model, rows, strings);
            window.CloseRequested += () => Close(restoreFocus: true);
            window.TurnOnRequested += () =>
            {
                Close(restoreFocus: false);
                openGeneral();
            };
        }

        var area = previousWindow != 0
            ? DisplayArea.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(previousWindow), DisplayAreaFallback.Primary)
            : DisplayArea.Primary;
        window.ShowCentered(area);
        Log.Clipboard.Info($"palette shown entries={Store.Entries.Count}");
    }

    private void Close(bool restoreFocus)
    {
        window?.Hide();
        if (restoreFocus && previousWindow != 0)
        {
            SetForegroundWindow(previousWindow);
        }
    }

    /// <summary>The picked entry is on the clipboard: gives the focus back and pastes. An elevated target gets the
    /// "Press Ctrl+V" toast (spec 01 section 3.4); the entry stays copied.</summary>
    private async Task CloseAndPasteAsync()
    {
        var target = previousWindow;
        Close(restoreFocus: true);
        if (target == 0)
        {
            return;
        }

        var targetProcess = ProcessOf(target);
        for (var i = 0; i < ForegroundPolls && PasteService.ForegroundProcessId() != targetProcess; i++)
        {
            await Task.Delay(ForegroundPollInterval);
        }

        if (PasteService.ForegroundProcessId() != targetProcess)
        {
            Log.Clipboard.Info($"palette paste skipped: target not in front");
            return;
        }

        if (!PasteService.CanSendInputTo(targetProcess))
        {
            showToast(strings["Toast_PasteElevated"]);
            return;
        }

        await Task.Delay(PasteService.PasteReadinessDelay);
        var sent = InputInjector.SendCtrlV();
        Log.Clipboard.Info($"palette paste sent={sent}");
    }

    private void ApplyRetention()
    {
        if (settings.ClipboardRetention == ClipboardRetention.Never)
        {
            listener.Stop();
        }
        else
        {
            listener.Start();
        }
    }

    public void Dispose()
    {
        ClipboardCapturePause.Attach(null);
        pruneTimer.Dispose();
        listener.Dispose();
    }

    private static uint ProcessOf(nint hwnd)
    {
        _ = GetWindowThreadProcessId(hwnd, out var pid);
        return pid;
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);
}
