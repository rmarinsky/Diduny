using System.Globalization;
using Diduny.Win.Core.Clipboard;
using Diduny.Win.Core.Logging;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// P7 E. Port of: ClipboardView (Diduny/Features/Clipboard/ClipboardView.swift), spec 12 section 10.1: the title with
/// "Settings" (General), search and the Show filter, day groups, rows with Copy (back on the clipboard without a new
/// entry, "Copied" for 1,200 ms) and Delete (no confirm); the empty, no-results and off states.
/// <para>Files rows show a document glyph, not the shell icon (no <c>SHGetFileInfo</c> bitmap path yet).</para>
/// </summary>
public sealed partial class ClipboardPage : UserControl
{
    private const double ThumbWidth = 132;
    private const double ThumbHeight = 78;
    private const double TitleMaxWidth = 440;

    private readonly ClipboardHistoryStore store;
    private readonly ClipboardHistoryService service;
    private readonly Diduny.Win.Core.Settings.SettingsStore settings;
    private readonly Localizer s;
    private readonly ClipboardRowText rows;
    private readonly CultureInfo culture;
    private readonly DispatcherQueue dispatcher;
    private readonly StackPanel list = new() { Spacing = 0 };
    private readonly TextBox search;
    private readonly SegmentedControl filterControl = new();
    private ClipboardPageFilter filter = ClipboardPageFilter.All;
    private bool reloadQueued;

    public ClipboardPage(ClipboardHistoryStore store, ClipboardHistoryService service, Diduny.Win.Core.Settings.SettingsStore settings, Localizer strings)
    {
        this.store = store;
        this.service = service;
        this.settings = settings;
        s = strings;
        rows = new ClipboardRowText(key => strings[key]);
        culture = CultureInfo.GetCultureInfo(strings.Language);
        dispatcher = DispatcherQueue.GetForCurrentThread();
        AutomationProperties.SetName(this, s["Section_Clipboard"]);

        var (root, column) = Page(s["Section_Clipboard"], s["Clipboard_PageSubtitle"], "section.clipboard");
        // Top right "Settings": General, Clipboard group.
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = column.Children[0];
        var subtitle = column.Children[1];
        column.Children.Clear();
        var titles = new StackPanel();
        titles.Children.Add(title);
        titles.Children.Add(subtitle);
        header.Children.Add(titles);
        var settingsButton = new Button { Content = s["Clipboard_Settings"], Style = Style("ChipButtonStyle"), VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetAutomationId(settingsButton, "clipboard.settings");
        settingsButton.Click += (_, _) => OpenSettingsRequested?.Invoke();
        Grid.SetColumn(settingsButton, 1);
        header.Children.Add(settingsButton);
        column.Children.Add(header);

        // Search row: the field and the Show filter.
        var searchRow = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 6) };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        search = new TextBox { PlaceholderText = s["Clipboard_SearchPlaceholder"], VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(search, s["Clipboard_Search"]);
        AutomationProperties.SetAutomationId(search, "clipboard.search");
        search.TextChanged += (_, _) => Rebuild();
        searchRow.Children.Add(search);
        filterControl.SetItems(s["Clipboard_Show"], [s["Clipboard_FilterAll"], s["Clipboard_FilterText"], s["Clipboard_FilterScreenshots"], s["Clipboard_FilterDiduny"]]);
        filterControl.SelectedIndex = 0;
        filterControl.VerticalAlignment = VerticalAlignment.Center;
        filterControl.SelectionChanged += index =>
        {
            filter = (ClipboardPageFilter)index;
            Rebuild();
        };
        AutomationProperties.SetAutomationId(filterControl, "clipboard.filter");
        Grid.SetColumn(filterControl, 1);
        searchRow.Children.Add(filterControl);
        column.Children.Add(searchRow);
        column.Children.Add(list);
        Content = root;

        store.Changed += () => dispatcher.TryEnqueue(QueueReload);
        settings.Changed += key =>
        {
            if (key == Diduny.Win.Core.Settings.SettingsStore.Keys.ClipboardRetention)
            {
                dispatcher.TryEnqueue(QueueReload);
            }
        };
        Rebuild();
    }

    /// <summary>"Settings" and "Turn on in Settings": the host shows General.</summary>
    public event Action? OpenSettingsRequested;

    /// <summary>Puts the search in focus (Show All from the tray, View All in the palette).</summary>
    public void Reset()
    {
        search.Text = string.Empty;
        filterControl.SelectedIndex = 0;
        filter = ClipboardPageFilter.All;
        Rebuild();
    }

    private void QueueReload()
    {
        if (reloadQueued)
        {
            return;
        }

        reloadQueued = true;
        dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            reloadQueued = false;
            Rebuild();
        });
    }

    private void Rebuild()
    {
        list.Children.Clear();
        if (settings.ClipboardRetention == ClipboardRetention.Never)
        {
            list.Children.Add(EmptyState(s["Clipboard_Off"], s["Clipboard_TurnOn"]));
            return;
        }

        var entries = store.Entries;
        if (entries.Count == 0)
        {
            list.Children.Add(EmptyState(s["Clipboard_EmptyPage"], null));
            return;
        }

        var zone = TimeZoneInfo.Local;
        var now = DateTimeOffset.Now;
        var days = ClipboardPageModel.Days(entries, filter, search.Text, rows, zone);
        if (days.Count == 0)
        {
            list.Children.Add(EmptyState(s["Palette_NoResults"], null));
            return;
        }

        foreach (var day in days)
        {
            var heading = ClipboardPageModel.DayTitleKey(day.Day, now, zone) is { } key
                ? s[key]
                : day.Day.ToString("d MMM yyyy", culture);
            var dayHeading = GroupHeading(heading);
            dayHeading.Margin = new Thickness(0, 18, 0, 2);
            list.Children.Add(dayHeading);
            for (var i = 0; i < day.Entries.Count; i++)
            {
                list.Children.Add(Row(day.Entries[i], now, zone, last: i == day.Entries.Count - 1));
            }
        }
    }

    private StackPanel EmptyState(string text, string? action)
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(0, 60, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = text, Style = Style("MetaTextStyle"), HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        if (action is not null)
        {
            var button = new Button { Content = action, Style = Style("ChipButtonStyle"), HorizontalAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetAutomationId(button, "clipboard.turnOn");
            button.Click += (_, _) => OpenSettingsRequested?.Invoke();
            panel.Children.Add(button);
        }

        return panel;
    }

    private Grid Row(ClipboardEntry entry, DateTimeOffset now, TimeZoneInfo zone, bool last)
    {
        var available = ClipboardRowText.IsAvailable(entry, File.Exists);
        var grid = new Grid { Padding = new Thickness(0, 8, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var column = 0;
        if (entry.Kind == ClipboardEntryKind.Image)
        {
            grid.Children.Add(Thumbnail(entry));
        }
        else if (entry.Kind == ClipboardEntryKind.Files)
        {
            grid.Children.Add(new FontIcon { Glyph = "", FontSize = 20, Width = 20, VerticalAlignment = VerticalAlignment.Center, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily") });
        }
        column++;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Margin = new Thickness(entry.Kind is ClipboardEntryKind.Image or ClipboardEntryKind.Files ? 12 : 0, 0, 12, 0) };
        var title = Body(rows.Title(entry));
        title.MaxWidth = TitleMaxWidth;
        title.HorizontalAlignment = HorizontalAlignment.Left;
        title.TextWrapping = TextWrapping.NoWrap;
        text.Children.Add(title);
        text.Children.Add(Meta(available ? rows.Caption(entry) : s["Clipboard_MovedOrDeleted"], wrap: false));
        Grid.SetColumn(text, column++);
        grid.Children.Add(text);

        var time = Meta(ClipboardRowText.Time(entry.Date, now, zone, culture), wrap: false);
        time.VerticalAlignment = VerticalAlignment.Center;
        time.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(time, column++);
        grid.Children.Add(time);

        var copy = new Button { Content = s["Clipboard_Copy"], Style = Style("ChipButtonStyle"), MinWidth = 84, VerticalAlignment = VerticalAlignment.Center, IsEnabled = available };
        AutomationProperties.SetAutomationId(copy, "clipboard.copy");
        copy.Click += (_, _) => Copy(entry, copy);
        Grid.SetColumn(copy, column++);
        grid.Children.Add(copy);

        var delete = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 13, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily") },
            Style = Style("CircleIconButtonStyle"),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(delete, s["Clipboard_DeleteItem"]);
        AutomationProperties.SetAutomationId(delete, "clipboard.delete");
        ToolTipService.SetToolTip(delete, s["Clipboard_DeleteItem"]);
        delete.Click += (_, _) =>
        {
            store.Delete(entry.Id);
            Log.Clipboard.Info($"page delete kind={entry.Kind}");
        };
        Grid.SetColumn(delete, column);
        grid.Children.Add(delete);

        if (!last)
        {
            var line = Line();
            Grid.SetRow(line, 1);
            Grid.SetColumnSpan(line, 5);
            line.Margin = new Thickness(0, 8, 0, -8);
            grid.Children.Add(line);
        }

        return grid;
    }

    /// <summary>The stored thumbnail (never the full image), 132 × 78.</summary>
    private Border Thumbnail(ClipboardEntry entry)
    {
        var border = new Border { Width = ThumbWidth, Height = ThumbHeight, CornerRadius = new CornerRadius(6) };
        border.Loaded += (_, _) => border.Background = ThemeBrushes.Get(border, "BoxBrush");
        if (store.ThumbnailPath(entry) is { } path && File.Exists(path))
        {
            border.Child = new Image
            {
                Source = new BitmapImage(new Uri(path)) { DecodePixelWidth = (int)(ThumbWidth * 2) },
                Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
            };
        }

        return border;
    }

    private void Copy(ClipboardEntry entry, Button button)
    {
        var copied = service.CopyToClipboard(entry);
        Log.Clipboard.Info($"page copy kind={entry.Kind} ok={copied}");
        if (!copied)
        {
            return;
        }

        button.Content = s["Clipboard_Copied"];
        var timer = dispatcher.CreateTimer();
        timer.Interval = ClipboardPageModel.CopiedDuration;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => button.Content = s["Clipboard_Copy"];
        timer.Start();
    }
}
