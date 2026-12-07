using System.Globalization;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Typing.Pages;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages.Overview;

/// <summary>What Overview reads besides the recordings list (spec 13 section 12.3).</summary>
public sealed class OverviewSources
{
    /// <summary>The usage rows (<c>RecordingsLibrary.UsageStatRows</c>): they outlive deleted recordings.</summary>
    public required Func<IReadOnlyList<UsageStatRow>> Usage { get; init; }

    /// <summary>The typing engine's daily fix counts (<c>Typing\typing_stats_daily.json</c>).</summary>
    public Func<IReadOnlyList<TypingDayStat>> TypingStats { get; init; } = () => [];

    /// <summary>The saved typing baseline (<c>typingSpeedWordsPerMinute</c>).</summary>
    public required Func<double> WordsPerMinute { get; init; }

    /// <summary>Vocabulary suggestions waiting for a decision (the pending card hides at 0).</summary>
    public Func<int> PendingSuggestions { get; init; } = () => 0;

    public Action? OpenRecordings { get; init; }

    public Action? OpenVocabulary { get; init; }

    public Func<DateTime> Now { get; init; } = () => DateTime.Now;
}

// Port of: OverviewView (Diduny/Features/Overview/OverviewView.swift). Spec 13 section 12.3 (Q80: P7 did not ship it, so
// P8 ships the whole page). The numbers are OverviewSnapshot (Core). Not ported: updateCard (the Windows updater shows
// its own prompt, spec 09) and OverviewLaunchCard (permissions/What's New, Mac only). The bars grow without the Mac
// spring stagger [Win: simple layout]. A recent row opens Recordings (the Mac sheet is the Recordings detail here).
/// <summary>Overview: time saved this week, month or year, five metrics, the chart, suggestions and recent recordings.</summary>
public sealed partial class OverviewPage : UserControl
{
    private const double ChartHeight = 120;
    private static readonly double[] RibbonHeights = [0.3, 0.5, 0.4, 0.7, 1.0, 0.8, 0.6, 0.9, 0.5, 0.3, 0.6, 0.4];

    private readonly MainWindowServices services;
    private readonly OverviewSources sources;
    private readonly Localizer s;
    private readonly StackPanel cards = new() { Spacing = 12 };
    private readonly RecordingPlayer player;
    private OverviewPeriod period = OverviewPeriod.Month;

    public OverviewPage(MainWindowServices services, OverviewSources sources)
    {
        this.services = services;
        this.sources = sources;
        s = services.Strings;
        player = new RecordingPlayer(DispatcherQueue.GetForCurrentThread());
        player.StateChanged += Build;
        AutomationProperties.SetName(this, s["Section_Overview"]);

        var (root, column) = Page(s["Section_Overview"], string.Empty, "section.overview");
        var title = (TextBlock)column.Children[0];
        column.Children.Clear();
        var heading = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.Children.Add(title);
        var periods = new SegmentedControl { Width = 220, VerticalAlignment = VerticalAlignment.Center };
        periods.SetItems(s["Section_Overview"], [s["Overview_Week"], s["Overview_Month"], s["Overview_Year"]]);
        periods.SelectedIndex = (int)period;
        periods.SelectionChanged += index =>
        {
            period = (OverviewPeriod)index;
            Build();
        };
        AutomationProperties.SetAutomationId(periods, "overview.period");
        Grid.SetColumn(periods, 1);
        heading.Children.Add(periods);
        column.Children.Add(heading);
        column.Children.Add(cards);
        Content = root;

        EventHandler changed = (_, _) => DispatcherQueue.TryEnqueue(Build);
        Loaded += (_, _) =>
        {
            services.Recordings.Changed += changed;
            Build();
        };
        Unloaded += (_, _) =>
        {
            services.Recordings.Changed -= changed;
            player.Stop();
        };
        ActualThemeChanged += (_, _) => Build();
    }

    private void Build()
    {
        var now = sources.Now();
        var wpm = sources.WordsPerMinute();
        var snapshot = OverviewSnapshot.Build(period, sources.Usage(), sources.TypingStats(), wpm, now);
        cards.Children.Clear();
        cards.Children.Add(Hero(snapshot, wpm, now));
        cards.Children.Add(Metrics(snapshot, wpm));
        cards.Children.Add(Chart(snapshot, now));
        if (Pending() is { } pending)
        {
            cards.Children.Add(pending);
        }

        cards.Children.Add(Recent(now));
    }

    // MARK: Hero

    private Border Hero(OverviewSnapshot snapshot, double wpm, DateTime now)
    {
        var culture = CultureInfo.CurrentCulture;
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Spacing = 6 };
        var periodName = s[PeriodKey(period)].ToUpper(culture);
        left.Children.Add(new TextBlock
        {
            Text = s.Format("Overview_HeroLabel", periodName),
            FontSize = Res<double>("CaptionFontSize"),
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 30,
            Foreground = Brush("AccentTextBrush"),
        });
        var hours = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        hours.Children.Add(new TextBlock { Text = snapshot.TotalHours.ToString("0.0", culture), FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Brush("TextBrush") });
        hours.Children.Add(new TextBlock { Text = s["Overview_Hrs"], FontSize = Res<double>("HeadlineFontSize"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3), Foreground = Brush("TextBrush") });
        left.Children.Add(hours);
        var wpmText = wpm.ToString("0", culture);
        var line = snapshot.HeroLine switch
        {
            OverviewHeroLine.WithLayoutFixes => s.Format("Overview_HeroWithFixes", Compact(snapshot.LayoutFixSeconds).Replace("≈ ", string.Empty, StringComparison.Ordinal), wpmText),
            OverviewHeroLine.TypingAndMedia => s.Format("Overview_HeroTypingMedia", Compact(snapshot.TypingTimeSavedSeconds), Compact(snapshot.MediaTimeSavedSeconds)),
            _ => s.Format("Overview_HeroBaseline", wpmText),
        };
        left.Children.Add(new TextBlock { Text = line, FontSize = Res<double>("CalloutFontSize"), TextWrapping = TextWrapping.Wrap, Foreground = Brush("SecondaryTextBrush") });
        grid.Children.Add(left);

        var right = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        if (snapshot.TrendPercent is { } trend)
        {
            var text = new TextBlock { FontSize = 12, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Right };
            text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = trend >= 0 ? "↗" : "↘", Foreground = Brush(trend >= 0 ? "SystemGreenBrush" : "SystemRedBrush") });
            text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = s.Format("Overview_Trend", Math.Abs(trend).ToString(culture), ComparisonLabel(now)), Foreground = Brush("SecondaryTextBrush") });
            right.Children.Add(text);
        }

        right.Children.Add(Ribbon());
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        var card = new Border { Child = grid, Padding = new Thickness(20), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Background = Brush("TintBrush"), BorderBrush = Brush("TintBorderBrush") };
        AutomationProperties.SetAutomationId(card, "overview.hero");
        return card;
    }

    private StackPanel Ribbon()
    {
        var ribbon = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Height = 44, HorizontalAlignment = HorizontalAlignment.Right };
        var accent = Brush("AccentFillBrush");
        foreach (var height in RibbonHeights)
        {
            ribbon.Children.Add(new Border
            {
                Width = 4,
                Height = height * 44,
                CornerRadius = new CornerRadius(2),
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = accent,
                Opacity = 0.25 + (0.6 * height),
            });
        }

        AutomationProperties.SetAccessibilityView(ribbon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return ribbon;
    }

    private string ComparisonLabel(DateTime now) => period switch
    {
        OverviewPeriod.Week => s["Overview_LastWeek"],
        OverviewPeriod.Month => now.AddMonths(-1).ToString("MMM", CultureInfo.CurrentCulture),
        _ => (now.Year - 1).ToString(CultureInfo.InvariantCulture),
    };

    // MARK: Metrics

    private Grid Metrics(OverviewSnapshot snapshot, double wpm)
    {
        var culture = CultureInfo.CurrentCulture;
        var grid = new Grid { ColumnSpacing = 12 };
        for (var i = 0; i < 5; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var streakLabel = snapshot.Streak > 0 ? s.Format("Overview_Milestone", snapshot.DaysToMilestone) : s["Overview_StartToday"];
        Border[] items =
        [
            Metric("", snapshot.RecordingCount.ToString(culture), s["Overview_Recordings"], null),
            Metric("", Thousands(snapshot.WordsTranscribed), s["Overview_Words"], null),
            Metric("", Thousands(snapshot.LayoutFixCount), s["Overview_LayoutFixes"], null),
            Metric("", wpm.ToString("0", culture), s["Overview_Wpm"], null),
            Metric(null, s.Format("Overview_Streak", snapshot.Streak), streakLabel, snapshot.Streak),
        ];
        for (var i = 0; i < items.Length; i++)
        {
            Grid.SetColumn(items[i], i);
            grid.Children.Add(items[i]);
        }

        return grid;
    }

    private static string Thousands(int value) => value >= 1000
        ? (value / 1000.0).ToString("0.0", CultureInfo.CurrentCulture) + "k"
        : value.ToString(CultureInfo.CurrentCulture);

    private Border Metric(string? glyph, string value, string label, int? streak)
    {
        var panel = new StackPanel { Spacing = 6 };
        if (glyph is not null)
        {
            panel.Children.Add(new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = Brush("TintBrush"),
                Child = new FontIcon { Glyph = glyph, FontSize = 13, FontFamily = Res<FontFamily>("IconFontFamily"), Foreground = Brush("AccentTextBrush") },
            });
        }
        else if (streak is { } count)
        {
            var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Height = 26 };
            for (var i = 0; i < Math.Min(count, 7); i++)
            {
                dots.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 6, Height = 6, Fill = Brush("AccentFillBrush"), VerticalAlignment = VerticalAlignment.Center });
            }

            panel.Children.Add(dots);
        }

        // Five cards share the row: the value shrinks instead of cutting (Mac minimumScaleFactor 0.6).
        var valueText = new TextBlock { Text = value, FontSize = 22, FontWeight = FontWeights.Bold, MaxLines = 1, Foreground = Brush("TextBrush") };
        panel.Children.Add(new Viewbox { Child = valueText, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left, Height = 30 });
        panel.Children.Add(new TextBlock { Text = label, FontSize = Res<double>("CaptionFontSize"), MaxLines = 2, TextWrapping = TextWrapping.Wrap, Foreground = Brush("SecondaryTextBrush") });
        var card = new Border
        {
            Child = panel,
            Padding = new Thickness(16),
            CornerRadius = Res<CornerRadius>("CardRadius"),
            BorderThickness = new Thickness(1),
            Background = Brush(streak is null ? "CardBrush" : "TintBrush"),
            BorderBrush = Brush("CardBorderBrush"),
        };
        AutomationProperties.SetName(card, value + ", " + label);
        return card;
    }

    // MARK: Chart

    private Border Chart(OverviewSnapshot snapshot, DateTime now)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = s[period switch { OverviewPeriod.Week => "Overview_ChartWeek", OverviewPeriod.Month => "Overview_ChartMonth", _ => "Overview_ChartYear" }], FontSize = Res<double>("HeadlineFontSize"), FontWeight = FontWeights.SemiBold, Foreground = Brush("TextBrush") });
        panel.Children.Add(new TextBlock { Text = s[period == OverviewPeriod.Year ? "Overview_PerMonth" : "Overview_PerDay"], FontSize = Res<double>("CalloutFontSize"), Foreground = Brush("SecondaryTextBrush") });

        var series = snapshot.Series;
        var avg = snapshot.AvgMinutes;
        var placeholder = Math.Max(avg * 0.05, 3);
        var top = Math.Max(Math.Max(snapshot.MaxMinutes, placeholder), avg) * 1.15;
        var chart = new Grid { Margin = new Thickness(0, 8, 0, 0), ColumnSpacing = 8 };
        chart.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chart.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        chart.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ChartHeight) });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var bars = new Grid { ColumnSpacing = series.Count > 14 ? 3 : 8 };
        var labels = new Grid { ColumnSpacing = bars.ColumnSpacing, Margin = new Thickness(0, 4, 0, 0) };
        var accent = Brush("AccentFillBrush");
        var accentText = Brush("AccentTextBrush");
        var muted = Brush("SecondaryTextBrush");
        var labelFormat = period switch { OverviewPeriod.Month => "%d", OverviewPeriod.Week => "ddd", _ => "MMM" };
        for (var i = 0; i < series.Count; i++)
        {
            var bar = series[i];
            bars.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var empty = bar.IsFuture || bar.Minutes == 0;
            var height = (empty ? placeholder : bar.Minutes) / top * ChartHeight;
            var column = new Grid();
            var rect = new Border
            {
                Height = Math.Max(height, 2),
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(4),
                Background = empty ? muted : accent,
                Opacity = empty ? 0.12 : bar.IsToday ? 1 : 0.25 + (0.6 * (bar.Minutes / Math.Max(snapshot.MaxMinutes, 1))),
            };
            column.Children.Add(rect);
            if (bar.IsToday && !empty)
            {
                column.Children.Add(new TextBlock
                {
                    Text = s.Format("Overview_BarMinutes", (int)bar.Minutes),
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accentText,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(-20, 0, -20, height + 2),
                    TextAlignment = TextAlignment.Center,
                });
            }

            if (!empty)
            {
                AutomationProperties.SetName(column, $"{Label(bar.Start, labelFormat)}: {s.Format("Overview_BarMinutes", (int)bar.Minutes)}");
            }

            Grid.SetColumn(column, i);
            bars.Children.Add(column);

            // A month has up to 31 bars: every fifth day gets its label, as the Mac axis thins them.
            if (period != OverviewPeriod.Month || bar.Start.Day % 5 == 1)
            {
                var label = new TextBlock { Text = Label(bar.Start, labelFormat), FontSize = 10, Foreground = muted, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
                Grid.SetColumn(label, i);
                labels.Children.Add(label);
            }
        }

        chart.Children.Add(bars);
        if (avg > 0)
        {
            var y = ChartHeight - (avg / top * ChartHeight);
            var rule = new Microsoft.UI.Xaml.Shapes.Line { X1 = 0, Y1 = 0, X2 = 1, Y2 = 0, Stretch = Stretch.Fill, Stroke = muted, Opacity = 0.5, StrokeThickness = 1, StrokeDashArray = [4, 4], VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, y, 0, 0), IsHitTestVisible = false };
            chart.Children.Add(rule);
            var avgText = new TextBlock { Text = s.Format("Overview_Avg", (int)avg), FontSize = 10, Foreground = muted, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, Math.Max(0, y - 7), 0, 0) };
            Grid.SetColumn(avgText, 1);
            chart.Children.Add(avgText);
        }

        Grid.SetRow(labels, 1);
        chart.Children.Add(labels);
        panel.Children.Add(chart);
        var card = CardBorder(panel, new Thickness(20));
        AutomationProperties.SetAutomationId(card, "overview.chart");
        return card;
    }

    private static string Label(DateTime day, string format) => day.ToString(format, CultureInfo.CurrentCulture);

    // MARK: Pending suggestions

    private Border? Pending()
    {
        var count = sources.PendingSuggestions();
        if (count <= 0)
        {
            return null;
        }

        var grid = new Grid { ColumnSpacing = 20 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = count == 1 ? s["Overview_PendingOne"] : s.Format("Overview_PendingMany", count), FontSize = Res<double>("HeadlineFontSize"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextBrush") });
        text.Children.Add(new TextBlock { Text = s["Overview_PendingCaption"], FontSize = Res<double>("CalloutFontSize"), Foreground = Brush("SecondaryTextBrush") });
        grid.Children.Add(text);
        var open = new Button { Content = s["Typing_OpenVocabulary"], Style = Style("ChipButtonStyle"), VerticalAlignment = VerticalAlignment.Center };
        open.Click += (_, _) => sources.OpenVocabulary?.Invoke();
        Grid.SetColumn(open, 1);
        grid.Children.Add(open);
        var card = CardBorder(grid, new Thickness(16));
        AutomationProperties.SetAutomationId(card, "overview.pendingSuggestions");
        return card;
    }

    // MARK: Recent recordings

    private Border Recent(DateTime now)
    {
        var panel = new StackPanel();
        var header = new Grid { Padding = new Thickness(16, 16, 16, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = s["Overview_Recent"], FontSize = Res<double>("HeadlineFontSize"), FontWeight = FontWeights.SemiBold, Foreground = Brush("TextBrush") });
        var seeAll = new HyperlinkButton { Content = s["Overview_SeeAll"], Padding = new Thickness(0), FontSize = Res<double>("CalloutFontSize"), Foreground = Brush("AccentTextBrush") };
        AutomationProperties.SetAutomationId(seeAll, "overview.seeAll");
        seeAll.Click += (_, _) => sources.OpenRecordings?.Invoke();
        Grid.SetColumn(seeAll, 1);
        header.Children.Add(seeAll);
        panel.Children.Add(header);

        var recent = services.Recordings.Items.Take(3).ToList();
        if (recent.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = s["Overview_NoRecordings"], FontSize = 12, Margin = new Thickness(16, 0, 16, 16), Foreground = Brush("SecondaryTextBrush") });
        }
        else
        {
            var rows = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            for (var i = 0; i < recent.Count; i++)
            {
                if (i > 0)
                {
                    var divider = Line();
                    divider.Margin = new Thickness(16, 0, 16, 0);
                    rows.Children.Add(divider);
                }

                rows.Children.Add(RecentRow(recent[i], now));
            }

            panel.Children.Add(rows);
        }

        var card = CardBorder(panel, new Thickness(0));
        AutomationProperties.SetAutomationId(card, "overview.recent");
        return card;
    }

    private Grid RecentRow(RecordingRowItem item, DateTime now)
    {
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(16, 10, 16, 10), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var playing = player.IsPlayingRecording(item.Id);
        var play = new Button
        {
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(0),
            Background = Brush("ChipBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new FontIcon { Glyph = playing ? "" : "", FontSize = 10, FontFamily = Res<FontFamily>("IconFontFamily"), Foreground = Brush("AccentTextBrush") },
        };
        var path = services.Recordings.AudioPath(item.Id);
        play.IsEnabled = path is not null && item.HasPlayableAudio;
        AutomationProperties.SetName(play, s[playing ? "Overview_Pause" : "Overview_Play"]);
        play.Click += async (_, _) =>
        {
            if (path is not null)
            {
                await player.ToggleAsync(item.Id, path);
            }
        };
        grid.Children.Add(play);

        var title = new TextBlock { Text = RowTitle(item), FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("TextBrush") };
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);

        var right = new StackPanel { Spacing = 1, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var total = (int)Math.Max(0, item.DurationSeconds);
        right.Children.Add(new TextBlock
        {
            Text = s.Format("Overview_Duration", total / 60, (total % 60).ToString("00", CultureInfo.InvariantCulture)),
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            HorizontalAlignment = HorizontalAlignment.Right,
            Foreground = Brush("TextBrush"),
        });
        right.Children.Add(new TextBlock { Text = RelativeDay(item.CreatedAt.LocalDateTime, now), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right, Foreground = Brush("SecondaryTextBrush") });
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);

        grid.Tapped += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && IsInside(source, play))
            {
                return;
            }

            sources.OpenRecordings?.Invoke();
        };
        AutomationProperties.SetName(grid, title.Text);
        return grid;
    }

    private static bool IsInside(DependencyObject node, DependencyObject ancestor)
    {
        for (var current = node; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Port of: RecentRow.rowTitle: the title, else the first six words, else "Voice note — 14:32".</summary>
    private string RowTitle(RecordingRowItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Title))
        {
            return item.Title;
        }

        if (!string.IsNullOrEmpty(item.TranscriptText))
        {
            var words = string.Join(' ', item.TranscriptText.Split(' ').Take(6));
            return words.Length < item.TranscriptText.Length ? words + "…" : words;
        }

        var time = item.CreatedAt.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        return s.Format(item.Kind switch
        {
            RecordingRowKind.Translation => "Overview_RowTranslation",
            RecordingRowKind.Meeting => "Overview_RowMeeting",
            RecordingRowKind.MeetingTranslation => "Overview_RowMeetingTranslation",
            RecordingRowKind.FileTranscription => "Overview_RowFile",
            _ => "Overview_RowVoice",
        }, time);
    }

    /// <summary>Port of: RecentRow.relativeDay: "Today, 14:32", "Yesterday", the weekday within a week, else the short date.</summary>
    private string RelativeDay(DateTime created, DateTime now)
    {
        if (created.Date == now.Date)
        {
            return s.Format("Overview_TodayAt", created.ToString("HH:mm", CultureInfo.InvariantCulture));
        }

        if (created.Date == now.Date.AddDays(-1))
        {
            return s["Overview_Yesterday"];
        }

        return (now - created).TotalDays < 7
            ? created.ToString("ddd", CultureInfo.CurrentCulture)
            : created.ToString("d", CultureInfo.CurrentCulture);
    }

    // MARK: Building blocks

    /// <summary>Port of: formatDurationCompact: "≈ 12 min", from an hour "≈ 1.5 hrs".</summary>
    private string Compact(double seconds)
    {
        var (minutes, hours) = OverviewSnapshot.CompactDuration(seconds);
        return hours is { } h
            ? s.Format("Overview_CompactHours", h.ToString("0.0", CultureInfo.CurrentCulture))
            : s.Format("Overview_CompactMinutes", minutes);
    }

    private static string PeriodKey(OverviewPeriod period) => period switch
    {
        OverviewPeriod.Week => "Overview_Week",
        OverviewPeriod.Month => "Overview_Month",
        _ => "Overview_Year",
    };

    private Border CardBorder(UIElement child, Thickness padding) => new()
    {
        Child = child,
        Padding = padding,
        CornerRadius = Res<CornerRadius>("CardRadius"),
        BorderThickness = new Thickness(1),
        Background = Brush("CardBrush"),
        BorderBrush = Brush("CardBorderBrush"),
    };

    private Brush Brush(string key) => ThemeBrushes.Get(this, key);
}
