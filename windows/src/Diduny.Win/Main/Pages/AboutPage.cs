using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Diduny.Win.Core.Diagnostics;
using Diduny.Win.Core.Logging;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// About Diduny (spec 05 section 5, feature settings-about-diagnostics). Port of: AboutSettingsView
/// (Diduny/Features/Settings/AboutSettingsView.swift): the hero card with the update card (Velopack instead of
/// Sparkle, version from the win-v* tag), the Diagnostics card and the author card.
/// Windows: no Agents group (later, spec 05), no sibling-app grid (Papuga and AppCat are Mac apps) and no
/// FrequencyWords credit (the word lists ship with Papuga typing, P8).
/// </summary>
public sealed partial class AboutPage : UserControl
{
    private static readonly (string TitleKey, string? ValueKey, string Value, string Glyph, string Url)[] AuthorLinks =
    [
        ("About_LinkWebsite", null, "rmarinsky.com.ua", "", "https://rmarinsky.com.ua"),
        ("About_LinkGitHub", null, "@rmarinsky", "", "https://github.com/rmarinsky"),
        ("About_LinkLinkedIn", null, "in/rmarinsky", "", "https://linkedin.com/in/rmarinsky"),
        ("About_LinkYoy", "About_YoyValue", string.Empty, "", "https://yoy.fyi"),
        ("About_LinkMonobase", "About_MonobaseValue", string.Empty, "", "https://base.monobank.ua/3yGFDUvCLJuNhm#subscriptions"),
    ];

    private readonly MainWindowServices services;
    private readonly Localizer s;
    private readonly TextBlock updateHeadline = new();
    private readonly TextBlock latestValue = new();
    private readonly TextBlock checkedValue = new();
    private readonly Button updateButton = new();
    private readonly TextBlock updateButtonText = new();
    private readonly Grid errorBanner = new() { Visibility = Visibility.Collapsed, ColumnSpacing = 12, Padding = new Thickness(12, 8, 12, 8) };
    private readonly TextBlock exportError = new() { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    private readonly Button exportButton = new();
    private UpdateCheckResult? result;
    private bool checking;

    public AboutPage(MainWindowServices services)
    {
        this.services = services;
        s = services.Strings;
        AutomationProperties.SetName(this, s["Section_About"]);

        var column = new StackPanel { Padding = new Thickness(24, 18, 24, 24), MaxWidth = 888, HorizontalAlignment = HorizontalAlignment.Stretch, Spacing = 16 };
        var heading = new TextBlock { Text = s["Section_About"], Style = Style("PageTitleTextStyle"), Margin = new Thickness(0, 0, 0, 2) };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        column.Children.Add(heading);
        column.Children.Add(ErrorBanner());
        column.Children.Add(Hero());
        column.Children.Add(DiagnosticsCard());
        column.Children.Add(AuthorCard());
        var footer = Meta(s["About_Footer"]);
        footer.FontSize = Res<double>("CalloutFontSize");
        footer.Margin = new Thickness(4, 0, 4, 0);
        column.Children.Add(footer);
        column.Children.Add(Licences()); // P9

        var root = new ScrollViewer { Content = column, VerticalScrollBarVisibility = Microsoft.UI.Xaml.Controls.ScrollBarVisibility.Auto };
        AutomationProperties.SetAutomationId(root, "section.about");
        Content = root;
        RenderUpdate();
    }

    private static void Themed(FrameworkElement element, Action apply)
    {
        element.Loaded += (_, _) => apply();
        element.ActualThemeChanged += (_, _) => apply();
    }

    private static Border Card(UIElement child, string fill, string border, double padding = 16)
    {
        var card = new Border { Child = child, Padding = new Thickness(padding), CornerRadius = Res<CornerRadius>("CardRadius"), BorderThickness = new Thickness(1) };
        Themed(card, () =>
        {
            card.Background = ThemeBrushes.Get(card, fill);
            card.BorderBrush = ThemeBrushes.Get(card, border);
        });
        return card;
    }

    private static TextBlock Text(string text, string sizeKey, bool strong = false, string brush = "TextBrush")
    {
        var block = new TextBlock { Text = text, FontSize = Res<double>(sizeKey), TextWrapping = TextWrapping.Wrap, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal };
        Themed(block, () => block.Foreground = ThemeBrushes.Get(block, brush));
        return block;
    }

    private static void Open(string url) => _ = Windows.System.Launcher.LaunchUriAsync(new Uri(url));

    /// <summary>
    /// P9 (spec 14 section 15.3): the open-source licences, one line each in the form of the Mac credit line
    /// ("Word frequency lists: FrequencyWords by Hermit Dave, CC BY-SA 4.0"): "purpose: name, licence", the name and
    /// the licence as links.
    /// </summary>
    private StackPanel Licences()
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(4, 0, 4, 0) };
        AutomationProperties.SetAutomationId(panel, "about.licences");
        var heading = Text(s["About_Licences"], "CalloutFontSize", strong: true, brush: "SecondaryTextBrush");
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        panel.Children.Add(heading);
        foreach (var notice in Core.Presentation.ThirdPartyNotices.All)
        {
            var line = new TextBlock { FontSize = Res<double>("CaptionFontSize"), TextWrapping = TextWrapping.Wrap };
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = s[notice.PurposeKey] + ": " });
            line.Inlines.Add(Link(notice.Name, notice.ProjectUrl));
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = ", " });
            line.Inlines.Add(Link(notice.Licence, notice.LicenceUrl));
            if (notice.ExtraLicenceUrl is { } extra)
            {
                line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = ", " });
                line.Inlines.Add(Link(s["About_LicenceThirdParty"], extra));
            }

            Themed(line, () => line.Foreground = ThemeBrushes.Get(line, "SecondaryTextBrush"));
            panel.Children.Add(line);
        }

        return panel;
    }

    private static Microsoft.UI.Xaml.Documents.Hyperlink Link(string text, string url)
    {
        var link = new Microsoft.UI.Xaml.Documents.Hyperlink { NavigateUri = new Uri(url) };
        link.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text });
        return link;
    }

    private Grid ErrorBanner()
    {
        errorBanner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        errorBanner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var message = Text(s["About_CheckFailed"], "BodyFontSize");
        message.VerticalAlignment = VerticalAlignment.Center;
        var retry = new Button { Content = s["About_TryAgain"], Style = Style("ChipButtonStyle") };
        retry.Click += async (_, _) => await CheckAsync();
        Grid.SetColumn(retry, 1);
        errorBanner.Children.Add(message);
        errorBanner.Children.Add(retry);
        errorBanner.CornerRadius = Res<CornerRadius>("CardRadius");
        Themed(errorBanner, () => errorBanner.Background = ThemeBrushes.Get(errorBanner, "BoxBrush"));
        AutomationProperties.SetLiveSetting(message, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        return errorBanner;
    }

    private Border Hero()
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });

        grid.Children.Add(ProductMark(76));

        var text = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Text(s["About_AppHeading"], "HeadlineFontSize", strong: true, brush: "AccentTextBrush"));
        text.Children.Add(Text(s["AppName"], "SettingsTitleFontSize", strong: true));
        text.Children.Add(Text(s["About_Description"], "CalloutFontSize", brush: "SecondaryTextBrush"));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var update = UpdateCard();
        Grid.SetColumn(update, 2);
        grid.Children.Add(update);
        return Card(grid, "TintBrush", "TintBorderBrush");
    }

    private static Border ProductMark(double size)
    {
        var glyph = new FontIcon { Glyph = "", FontSize = size * 0.36, FontFamily = Res<FontFamily>("SymbolThemeFontFamily") };
        var mark = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.22),
            BorderThickness = new Thickness(1),
            Child = glyph,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Themed(mark, () =>
        {
            mark.Background = ThemeBrushes.Get(mark, "CardBrush");
            mark.BorderBrush = ThemeBrushes.Get(mark, "CardBorderBrush");
            glyph.Foreground = ThemeBrushes.Get(mark, "AccentBrush");
        });
        AutomationProperties.SetAccessibilityView(mark, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return mark;
    }

    private Border UpdateCard()
    {
        var panel = new StackPanel { Spacing = 8 };
        updateHeadline.FontSize = Res<double>("HeadlineFontSize");
        updateHeadline.FontWeight = FontWeights.SemiBold;
        updateHeadline.TextWrapping = TextWrapping.Wrap;
        Themed(updateHeadline, () => updateHeadline.Foreground = ThemeBrushes.Get(updateHeadline, "AccentTextBrush"));
        panel.Children.Add(updateHeadline);

        var lines = new StackPanel { Spacing = 4 };
        lines.Children.Add(VersionLine(s["About_Current"], new TextBlock { Text = AppInfo.Version }));
        lines.Children.Add(VersionLine(s["About_Latest"], latestValue));
        lines.Children.Add(VersionLine(s["About_Checked"], checkedValue));
        panel.Children.Add(lines);

        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(new FontIcon { Glyph = "", FontSize = 11, FontFamily = Res<FontFamily>("SymbolThemeFontFamily") });
        content.Children.Add(updateButtonText);
        updateButton.Content = content;
        updateButton.Style = Style("BrandAccentButtonStyle");
        updateButton.FontSize = Res<double>("CaptionFontSize");
        updateButton.MinHeight = 22;
        updateButton.Padding = new Thickness(8, 2, 8, 3);
        updateButton.Click += async (_, _) => await CheckAsync();
        AutomationProperties.SetAutomationId(updateButton, "about.update");
        panel.Children.Add(updateButton);
        return Card(panel, "CardBrush", "TintBorderBrush", 12);
    }

    private static Grid VersionLine(string title, TextBlock value)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = Text(title, "CaptionFontSize", brush: "SecondaryTextBrush");
        value.FontSize = Res<double>("CaptionFontSize");
        value.FontWeight = FontWeights.SemiBold;
        value.TextTrimming = TextTrimming.CharacterEllipsis;
        Themed(value, () => value.Foreground = ThemeBrushes.Get(value, "TextBrush"));
        Grid.SetColumn(value, 1);
        grid.Children.Add(label);
        grid.Children.Add(value);
        return grid;
    }

    private Border DiagnosticsCard()
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 4 };
        text.Children.Add(Text(s["About_Diagnostics"], "HeadlineFontSize", strong: true));
        text.Children.Add(Text(s["About_DiagnosticsText"], "CalloutFontSize", brush: "SecondaryTextBrush"));
        exportError.Text = s["About_ExportFailed"];
        exportError.FontSize = Res<double>("MetaFontSize");
        Themed(exportError, () => exportError.Foreground = ThemeBrushes.Get(exportError, "NoBrush"));
        AutomationProperties.SetLiveSetting(exportError, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        text.Children.Add(exportError);
        grid.Children.Add(text);

        exportButton.Content = s["About_ExportDiagnostics"];
        exportButton.Style = Style("ChipButtonStyle");
        exportButton.VerticalAlignment = VerticalAlignment.Center;
        exportButton.Click += async (_, _) => await ExportAsync();
        AutomationProperties.SetAutomationId(exportButton, "about.exportDiagnostics");
        Grid.SetColumn(exportButton, 1);
        grid.Children.Add(exportButton);
        return Card(grid, "BoxBrush", "BoxBrush");
    }

    private Border AuthorCard()
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var initials = Text("RM", "SettingsTitleFontSize", strong: true, brush: "AccentTextBrush");
        initials.HorizontalAlignment = HorizontalAlignment.Center;
        initials.VerticalAlignment = VerticalAlignment.Center;
        var tile = new Border { Width = 56, Height = 56, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Child = initials, VerticalAlignment = VerticalAlignment.Top };
        Themed(tile, () =>
        {
            tile.Background = ThemeBrushes.Get(tile, "TintBrush");
            tile.BorderBrush = ThemeBrushes.Get(tile, "CardBorderBrush");
        });
        grid.Children.Add(tile);

        var right = new StackPanel { Spacing = 12 };
        var about = new StackPanel { Spacing = 4 };
        about.Children.Add(Text(s["About_Author"], "HeadlineFontSize", strong: true, brush: "AccentTextBrush"));
        about.Children.Add(Text(s["About_AuthorName"], "HeadlineFontSize", strong: true));
        about.Children.Add(Text(s["About_AuthorText"], "CalloutFontSize", brush: "SecondaryTextBrush"));
        right.Children.Add(about);

        var links = new Grid { ColumnSpacing = 1, RowSpacing = 1, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        links.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        links.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < (AuthorLinks.Length + 1) / 2; i++)
        {
            links.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < AuthorLinks.Length; i++)
        {
            var row = LinkRow(AuthorLinks[i]);
            Grid.SetRow(row, i / 2);
            Grid.SetColumn(row, i % 2);
            links.Children.Add(row);
        }

        Themed(links, () =>
        {
            links.Background = ThemeBrushes.Get(links, "CardBorderBrush");
            links.BorderBrush = ThemeBrushes.Get(links, "CardBorderBrush");
        });
        right.Children.Add(links);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return Card(grid, "CardBrush", "CardBorderBrush");
    }

    private Button LinkRow((string TitleKey, string? ValueKey, string Value, string Glyph, string Url) link)
    {
        var title = s[link.TitleKey];
        var value = link.ValueKey is null ? link.Value : s[link.ValueKey];
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon { Glyph = link.Glyph, FontSize = 12, FontFamily = Res<FontFamily>("SymbolThemeFontFamily") };
        var iconTile = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(6), Child = icon, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(iconTile);

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Text(title, "CalloutFontSize", strong: true));
        var valueText = Text(value, "CaptionFontSize", brush: "SecondaryTextBrush");
        valueText.TextWrapping = TextWrapping.NoWrap;
        valueText.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(valueText);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var external = new FontIcon { Glyph = "", FontSize = 11, FontFamily = Res<FontFamily>("SymbolThemeFontFamily"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(external, 2);
        grid.Children.Add(external);

        var button = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 0, 12, 0),
            Height = 44,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
        };
        Themed(button, () =>
        {
            button.Background = ThemeBrushes.Get(button, "CardBrush");
            iconTile.Background = ThemeBrushes.Get(button, "TintBrush");
            icon.Foreground = ThemeBrushes.Get(button, "AccentBrush");
            external.Foreground = ThemeBrushes.Get(button, "SecondaryTextBrush");
        });
        AutomationProperties.SetName(button, $"{title}, {value}");
        button.Click += (_, _) => Open(link.Url);
        return button;
    }

    private void RenderUpdate()
    {
        var latest = services.LatestVersion();
        updateHeadline.Text = s[result switch
        {
            UpdateCheckResult.Ready => "About_UpdateAvailable",
            UpdateCheckResult.UpToDate => "About_UpToDate",
            _ => "About_CheckForUpdates",
        }];
        latestValue.Text = checking ? s["About_Checking"] : result switch
        {
            null => "—",
            UpdateCheckResult.UpToDate or UpdateCheckResult.Ready when latest is not null => latest,
            _ => s["About_Unavailable"],
        };
        checkedValue.Text = result is UpdateCheckResult.UpToDate or UpdateCheckResult.Ready ? s["About_Today"] : "—";
        updateButtonText.Text = s[result == UpdateCheckResult.Ready ? "About_UpdateNow" : "About_CheckForUpdates"];
        AutomationProperties.SetName(updateButton, updateButtonText.Text);
        updateButton.IsEnabled = !checking;
        errorBanner.Visibility = result is UpdateCheckResult.Failed ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// OPEN-QUESTION: the Mac fetches the update information when About opens. Velopack has no info-only check (a check
    /// also downloads, and the host then restarts when idle), so Windows checks only when the button is clicked.
    /// </summary>
    private async Task CheckAsync()
    {
        if (checking)
        {
            return;
        }

        checking = true;
        RenderUpdate();
        try
        {
            result = await services.CheckForUpdates();
        }
        finally
        {
            checking = false;
            RenderUpdate();
        }
    }

    /// <summary>Port of: DiagnosticsExporter.exportInteractively: save picker, write the zip, show it in Explorer.</summary>
    private async Task ExportAsync()
    {
        exportError.Visibility = Visibility.Collapsed;
        string? path;
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(XamlRoot.ContentIslandEnvironment.AppWindowId)
            {
                SuggestedFileName = Path.GetFileNameWithoutExtension(DiagnosticsExport.DefaultFileName(DateTimeOffset.Now)),
                DefaultFileExtension = ".zip",
            };
            picker.FileTypeChoices.Add(s["About_DiagnosticsFileType"], [".zip"]);
            path = (await picker.PickSaveFileAsync())?.Path;
        }
        catch (COMException ex)
        {
            Log.Ui.Warning($"diagnostics picker failed {Log.Error(ex)}");
            exportError.Visibility = Visibility.Visible;
            return;
        }

        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        exportButton.IsEnabled = false;
        var summary = new Dictionary<string, object?>
        {
            ["generatedAt"] = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            ["appVersion"] = AppInfo.Version,
            ["channel"] = AppInfo.Channel.ToString(),
            ["windows"] = Environment.OSVersion.Version.ToString(),
            ["arch"] = RuntimeInformation.ProcessArchitecture.ToString(),
            ["appLanguage"] = s.Language,
            ["signedIn"] = services.Account.SignedIn,
            ["plan"] = services.Billing?.State?.Plan,
            ["recordings"] = services.Recordings.Items.Count,
        };
        foreach (var (key, value) in Services.CalendarClientConfig.Value.DiagnosticsSummary()) // P7 A: configured|missing only
        {
            summary[key] = value;
        }

        var paths = services.Paths;
        try
        {
            await Task.Run(() =>
            {
                // Written next to the target first: an existing file is replaced only once the new zip is complete.
                var temp = path + ".part";
                using (var stream = File.Create(temp))
                {
                    DiagnosticsExport.Write(stream, summary, paths.SettingsFile, paths.LogsDirectory);
                }

                File.Move(temp, path, overwrite: true);
            });
            Log.Ui.Info($"diagnostics exported");
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Ui.Warning($"diagnostics export failed {Log.Error(ex)}");
            exportError.Visibility = Visibility.Visible;
        }
        finally
        {
            exportButton.IsEnabled = true;
        }
    }
}
