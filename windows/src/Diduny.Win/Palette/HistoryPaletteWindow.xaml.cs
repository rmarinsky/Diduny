using System.Globalization;
using Diduny.Win.Core.Clipboard;
using Diduny.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace Diduny.Win.Palette;

/// <summary>One list row (Mac <c>ClipboardMenuRowView</c>): title, "caption · time", a thumbnail or a file icon.</summary>
public sealed class PaletteRow
{
    public required ClipboardEntry Entry { get; init; }

    public required string Title { get; init; }

    public required string Subtitle { get; init; }

    public required bool IsAvailable { get; init; }

    public ImageSource? Thumbnail { get; init; }

    public double Opacity => IsAvailable ? 1 : 0.4;

    public Visibility HasThumbnail => Entry.Kind == ClipboardEntryKind.Image ? Visibility.Visible : Visibility.Collapsed;

    public Visibility IsFiles => Entry.Kind == ClipboardEntryKind.Files ? Visibility.Visible : Visibility.Collapsed;
}

// Port of: HistoryPaletteView and HistoryPaletteWindowController.showWindow (Diduny/Features/HistoryPalette/). Spec 10
// section 16.4: a WinUI window in the HUD style of the Translate window, no caption buttons, no taskbar button, always on
// top, centred on the monitor of the window that was in front. Esc closes; Up and Down move; Enter and a click pick.
/// <summary>The clipboard history window. No logic: rows and picks come from <see cref="HistoryPaletteModel"/>.</summary>
public sealed partial class HistoryPaletteWindow : Window
{
    private const int Width = 420;
    private const int TitleHeight = 28;
    private const int SearchHeight = 53;
    private const int OffRowHeight = 33;
    private const int FooterHeight = 29;
    private const int RowHeight = 40;

    private readonly HistoryPaletteModel model;
    private readonly ClipboardRowText rows;
    private readonly Localizer strings;
    private bool refreshing;

    public HistoryPaletteWindow(HistoryPaletteModel model, ClipboardRowText rows, Localizer strings)
    {
        this.model = model;
        this.rows = rows;
        this.strings = strings;
        InitializeComponent();
        Title = strings["Palette_Title"];
        TitleText.Text = strings["Palette_Title"];
        SearchBox.PlaceholderText = strings["Palette_Placeholder"];
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SearchBox, strings["Palette_Search"]);
        OffText.Text = strings["Palette_Off"];
        TurnOnButton.Content = strings["Palette_TurnOn"];

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(true, false);
        }

        // The search field has the keys whenever the window is active.
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => SearchBox.Focus(FocusState.Programmatic));
            }
        };
        AppWindow.Closing += (_, args) =>
        {
            args.Cancel = true;
            CloseRequested?.Invoke();
        };
    }

    /// <summary>Esc or the system close: the host hides the window and gives the focus back.</summary>
    public event Action? CloseRequested;

    /// <summary>"Turn on in Settings": the host opens General.</summary>
    public event Action? TurnOnRequested;

    public bool IsShown => AppWindow.IsVisible;

    /// <summary>Clears the search, sizes the window for the visible rows and shows it centred on <paramref name="area"/>.</summary>
    public void ShowCentered(DisplayArea area)
    {
        SearchBox.Text = string.Empty;
        model.Query = string.Empty;
        Refresh();
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var height = TitleHeight + SearchHeight + (model.IsOff ? OffRowHeight : 0) + (model.VisibleRows * RowHeight) + FooterHeight;
        AppWindow.ResizeClient(new Windows.Graphics.SizeInt32((int)Math.Round(Width * scale), (int)Math.Round(height * scale)));
        var size = AppWindow.Size;
        var work = area.WorkArea;
        AppWindow.Move(new Windows.Graphics.PointInt32(work.X + ((work.Width - size.Width) / 2), work.Y + ((work.Height - size.Height) / 2)));
        AppWindow.Show(true);
        Activate();
        TakeForeground(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    public void Hide() => AppWindow.Hide();

    /// <summary>Reads the model again: rows, selection, empty text, history-off row and the count.</summary>
    public void Refresh()
    {
        refreshing = true;
        try
        {
            var entries = model.Entries;
            var now = DateTimeOffset.Now;
            var culture = CultureInfo.CurrentCulture;
            var items = entries.Select(e =>
            {
                var available = ClipboardRowText.IsAvailable(e, File.Exists);
                return new PaletteRow
                {
                    Entry = e,
                    Title = rows.RowTitle(e),
                    Subtitle = rows.RowSubtitle(e, available, now, TimeZoneInfo.Local, culture),
                    IsAvailable = available,
                    Thumbnail = e.Kind == ClipboardEntryKind.Image && model.ThumbnailPath(e) is { } path && File.Exists(path)
                        ? new BitmapImage(new Uri(path)) { DecodePixelWidth = 72 }
                        : null,
                };
            }).ToList();
            List.ItemsSource = items;
            ListArea.Height = model.VisibleRows * RowHeight;
            OffRow.Visibility = model.IsOff ? Visibility.Visible : Visibility.Collapsed;
            ClearButton.Visibility = model.Query.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            var showEmpty = items.Count == 0 && (!model.IsOff || model.Query.Length > 0);
            EmptyText.Text = strings[model.Query.Length == 0 ? "Palette_Empty" : "Palette_NoResults"];
            EmptyText.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
            CountText.Text = strings.Format("Palette_Count", items.Count);
            SyncSelection();
        }
        finally
        {
            refreshing = false;
        }
    }

    private void SyncSelection()
    {
        if (List.ItemsSource is not List<PaletteRow> items)
        {
            return;
        }

        var selected = model.Selected;
        var index = selected is null ? -1 : items.FindIndex(r => r.Entry.Id == selected.Id);
        List.SelectedIndex = index;
        if (index >= 0)
        {
            List.ScrollIntoView(items[index]);
        }
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e)
    {
        if (refreshing)
        {
            return;
        }

        model.Query = SearchBox.Text;
        Refresh();
    }

    private void OnClearQuery(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                e.Handled = true;
                CloseRequested?.Invoke();
                break;
            case VirtualKey.Down or VirtualKey.Up:
                e.Handled = true;
                model.MoveSelection(e.Key == VirtualKey.Down ? 1 : -1);
                SyncSelection();
                break;
            case VirtualKey.Enter:
                e.Handled = true;
                model.PickSelected();
                break;
        }
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PaletteRow { IsAvailable: true } row)
        {
            model.Pick(row.Entry);
        }
    }

    private void OnTurnOn(object sender, RoutedEventArgs e) => TurnOnRequested?.Invoke();

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, nint processId);

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(uint idAttach, uint idAttachTo, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool attach);

    /// <summary>
    /// The gesture comes from the low-level keyboard hook, so Windows does not count the key press as
    /// input to this process and refuses a plain SetForegroundWindow. Joining the input queue of the
    /// window in front for the call lets the palette take the focus.
    /// </summary>
    private static void TakeForeground(nint hwnd)
    {
        var front = GetWindowThreadProcessId(GetForegroundWindow(), 0);
        var own = GetCurrentThreadId();
        var attached = front != 0 && front != own && AttachThreadInput(own, front, true);
        try
        {
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(own, front, false);
            }
        }
    }
}
