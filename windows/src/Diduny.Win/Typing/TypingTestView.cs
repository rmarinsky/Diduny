using System.Globalization;
using Diduny.Win.Core.Typing.Pages;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Typing;

// Port of: TypingTestView (Diduny/Features/TypingTest/TypingTestView.swift). Spec 13 section 13. The logic is
// TypingTestSession (Core); this view only draws it. Mac Cmd+Return saves; Windows Ctrl+Enter [Win text].
/// <summary>
/// The Typing Speed Test sub-page of Mistyping: six metric tiles, the reference coloured per character, the input,
/// Reset and Save Baseline. Diduny's own window: the typing engine skips it (spec 13 section 9), so it measures raw
/// typing. Typed text is never logged.
/// </summary>
public sealed partial class TypingTestView : UserControl
{
    private readonly TypingPageServices services;
    private readonly Localizer s;
    private readonly TypingTestSession session;
    private readonly DispatcherQueueTimer timer;
    private readonly TextBlock subtitle = new() { Style = Style("PageSubtitleTextStyle") };
    private readonly Dictionary<string, TextBlock> tiles = [];
    private readonly TextBlock reference = new() { FontSize = 16, TextWrapping = TextWrapping.Wrap, LineHeight = 24, IsTextSelectionEnabled = true };
    private readonly TextBlock completion = new() { Style = Style("MetaTextStyle") };
    private readonly TextBlock extra = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 2, Visibility = Visibility.Collapsed };
    private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 1, Height = 4 };
    private readonly TextBlock inputState = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 16, MinHeight = 176 };
    private readonly TextBlock footer = new() { Style = Style("MetaTextStyle"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button save = new() { Style = Style("BrandAccentButtonStyle") };
    private readonly SegmentedControl languages = new();

    public TypingTestView(TypingPageServices services, Action back)
    {
        this.services = services;
        s = services.Main.Strings;
        session = new TypingTestSession();
        AutomationProperties.SetName(this, s["TypingTest_Title"]);

        var (root, column) = Page(s["TypingTest_Title"], string.Empty, "section.typingTest");
        // The Mac back button "‹ Mistyping" above the title.
        var backButton = new Button { Style = Style("ChipButtonStyle"), Margin = new Thickness(0, 0, 0, 10) };
        var backContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        backContent.Children.Add(new FontIcon { Glyph = "", FontSize = 10, FontFamily = Res<FontFamily>("SymbolThemeFontFamily"), VerticalAlignment = VerticalAlignment.Center });
        backContent.Children.Add(new TextBlock { Text = s["Section_Typing"], VerticalAlignment = VerticalAlignment.Center });
        backButton.Content = backContent;
        AutomationProperties.SetName(backButton, s["Section_Typing"]);
        AutomationProperties.SetAutomationId(backButton, "typingTest.back");
        backButton.Click += (_, _) => back();

        // Title and subtitle on the left, the language picker on the right (Mac PageScaffold accessory).
        var title = (TextBlock)column.Children[0];
        column.Children.Clear();
        column.Children.Add(backButton);
        var heading = new Grid();
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(title);
        subtitle.Margin = new Thickness(0, 4, 0, 14);
        titles.Children.Add(subtitle);
        heading.Children.Add(titles);
        languages.SetItems(s["TypingTest_Language"], [s["TypingTest_English"], s["TypingTest_Ukrainian"]]);
        languages.SelectedIndex = 0;
        languages.VerticalAlignment = VerticalAlignment.Top;
        languages.Margin = new Thickness(0, 4, 0, 0);
        languages.SelectionChanged += index =>
        {
            session.Reset(index == 1 ? TypingTestLanguage.Ukrainian : TypingTestLanguage.English);
            input.Text = string.Empty;
            Refresh();
            input.Focus(FocusState.Programmatic);
        };
        Grid.SetColumn(languages, 1);
        heading.Children.Add(languages);
        column.Children.Add(heading);

        column.Children.Add(Metrics());
        column.Children.Add(ReferencePanel());
        column.Children.Add(InputPanel());
        column.Children.Add(Footer());
        Content = root;

        timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(0.25);
        timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            timer.Start();
            Restyle();
            input.Focus(FocusState.Programmatic);
        };
        Unloaded += (_, _) => timer.Stop();
        ActualThemeChanged += (_, _) =>
        {
            Restyle();
            Refresh();
        };
        Refresh();
    }

    private Grid Metrics()
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        for (var i = 0; i < 3; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition());
        (string Key, string Glyph)[] items =
        [
            ("TypingTest_NetSpeed", ""), ("TypingTest_Accuracy", ""), ("TypingTest_Elapsed", ""),
            ("TypingTest_FixTime", ""), ("TypingTest_Errors", ""), ("TypingTest_Edits", ""),
        ];
        for (var i = 0; i < items.Length; i++)
        {
            var tile = Tile(items[i].Key, items[i].Glyph);
            Grid.SetRow(tile, i / 3);
            Grid.SetColumn(tile, i % 3);
            grid.Children.Add(tile);
        }

        return grid;
    }

    private Border Tile(string key, string glyph)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var iconBox = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
        var icon = new FontIcon { Glyph = glyph, FontSize = 13, FontFamily = Res<FontFamily>("IconFontFamily") };
        iconBox.Child = icon;
        var text = new StackPanel { Spacing = 2 };
        var value = new TextBlock { FontSize = 22, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
        text.Children.Add(value);
        text.Children.Add(new TextBlock { Text = s[key], FontSize = Res<double>("CaptionFontSize"), Style = Style("MetaTextStyle") });
        row.Children.Add(iconBox);
        row.Children.Add(text);
        var card = Card(row, new Thickness(16));
        void Paint()
        {
            icon.Foreground = ThemeBrushes.Get(card, "AccentBrush");
            iconBox.Background = ThemeBrushes.Get(card, "TintBrush");
            value.Foreground = ThemeBrushes.Get(card, "TextBrush");
        }

        card.Loaded += (_, _) => Paint();
        card.ActualThemeChanged += (_, _) => Paint();
        tiles[key] = value;
        AutomationProperties.SetName(card, s[key]);
        return card;
    }

    private StackPanel ReferencePanel()
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };
        panel.Children.Add(HeaderRow(s["TypingTest_Reference"], completion));
        var box = Card(reference, new Thickness(14));
        box.CornerRadius = new CornerRadius(8);
        AutomationProperties.SetName(reference, s["TypingTest_Reference"]);
        panel.Children.Add(box);
        panel.Children.Add(extra);
        panel.Children.Add(progress);
        return panel;
    }

    private StackPanel InputPanel()
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };
        panel.Children.Add(HeaderRow(s["TypingTest_Input"], inputState));
        input.PlaceholderText = s["TypingTest_Placeholder"];
        input.Padding = new Thickness(10, 8, 10, 8);
        input.BorderThickness = new Thickness(1);
        input.CornerRadius = new CornerRadius(8);
        input.IsSpellCheckEnabled = false;
        input.IsTextPredictionEnabled = false;
        ScrollViewer.SetVerticalScrollBarVisibility(input, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(input, s["TypingTest_Input"]);
        AutomationProperties.SetAutomationId(input, "typingTest.input");
        input.TextChanged += (_, _) =>
        {
            // TextBox writes "\r" for Enter; the reference has no line breaks, so a typed break counts as a wrong character.
            session.Update(input.Text, DateTimeOffset.Now);
            Refresh();
        };
        panel.Children.Add(input);
        return panel;
    }

    private Grid Footer()
    {
        var grid = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 16, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var reset = new Button { Style = Style("ChipButtonStyle"), Content = IconLabel("", s["TypingTest_Reset"]) };
        AutomationProperties.SetName(reset, s["TypingTest_Reset"]);
        reset.Click += (_, _) =>
        {
            session.Reset();
            input.Text = string.Empty;
            Refresh();
            input.Focus(FocusState.Programmatic);
        };
        grid.Children.Add(reset);
        Grid.SetColumn(footer, 1);
        grid.Children.Add(footer);
        save.Content = IconLabel("", s["TypingTest_Save"]);
        AutomationProperties.SetName(save, s["TypingTest_Save"]);
        AutomationProperties.SetAutomationId(save, "typingTest.save");
        save.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = Windows.System.VirtualKey.Enter, Modifiers = Windows.System.VirtualKeyModifiers.Control });
        save.Click += (_, _) => Save();
        Grid.SetColumn(save, 2);
        grid.Children.Add(save);
        return grid;
    }

    private void Save()
    {
        var now = DateTimeOffset.Now;
        if (!session.CanSave(now))
        {
            return;
        }

        services.Typing.TypingSpeedWordsPerMinute = session.Save(now);
        Core.Logging.Log.App.Info($"typing test baseline saved wpm={services.Typing.TypingSpeedWordsPerMinute}");
        Refresh();
    }

    private void Refresh()
    {
        var now = DateTimeOffset.Now;
        var m = session.Measurement(now);
        var culture = CultureInfo.CurrentCulture;
        subtitle.Text = s.Format("TypingTest_SavedBaseline", services.Typing.TypingSpeedWordsPerMinute.ToString("0", culture));
        tiles["TypingTest_NetSpeed"].Text = s.Format("Typing_Wpm", m.NetWordsPerMinute.ToString("0", culture));
        tiles["TypingTest_Accuracy"].Text = (m.Accuracy * 100).ToString("0", culture) + "%";
        tiles["TypingTest_Elapsed"].Text = Elapsed(session.ElapsedSeconds(now));
        tiles["TypingTest_FixTime"].Text = Elapsed(session.DisplayedCorrectionTimeSeconds(now));
        tiles["TypingTest_Errors"].Text = session.IncorrectInsertionCount.ToString(culture);
        tiles["TypingTest_Edits"].Text = session.CorrectionCount.ToString(culture);
        completion.Text = s.Format("TypingTest_Complete", (m.Completion * 100).ToString("0", culture));
        progress.Value = m.Completion;

        var extraText = session.ExtraTypedText;
        extra.Text = s.Format("TypingTest_Extra", extraText);
        extra.Visibility = extraText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (session.DidSaveResult)
        {
            inputState.Text = "✓ " + s["TypingTest_Saved"];
            inputState.Foreground = ThemeBrushes.Get(this, "SecondaryTextBrush");
        }
        else if (m.ActiveMistakeCount > 0)
        {
            inputState.Text = s.Format("TypingTest_Active", m.ActiveMistakeCount);
            inputState.Foreground = ThemeBrushes.Get(this, "SystemRedBrush");
        }
        else
        {
            inputState.Text = string.Empty;
        }

        footer.Text = s[session.Footer(now) switch
        {
            TypingTestFooter.ExactMatch => "TypingTest_FooterExact",
            TypingTestFooter.FixHighlighted => "TypingTest_FooterFix",
            _ => "TypingTest_FooterAccuracy",
        }];
        save.IsEnabled = session.CanSave(now);
        input.BorderBrush = session.TypedText.Length == 0 ? ThemeBrushes.Get(this, "LineBrush")
            : session.IsExactComplete ? ThemeBrushes.Get(this, "SystemGreenBrush")
            : m.ActiveMistakeCount > 0 ? ThemeBrushes.Get(this, "SystemRedBrush")
            : ThemeBrushes.Get(this, "AccentBrush");
        Annotate();
    }

    /// <summary>The reference per character: correct green, wrong red, the next one tinted, the rest secondary.</summary>
    private void Annotate()
    {
        var characters = session.Annotated();
        reference.TextHighlighters.Clear();
        reference.Inlines.Clear();
        var green = ThemeBrushes.Get(this, "SystemGreenBrush");
        var red = ThemeBrushes.Get(this, "SystemRedBrush");
        var text = ThemeBrushes.Get(this, "TextBrush");
        var secondary = ThemeBrushes.Get(this, "SecondaryTextBrush");
        var greenBack = Soft(green, 0.16);
        var redBack = Soft(red, 0.16);
        var nextBack = Soft(ThemeBrushes.Get(this, "AccentBrush"), 0.14);
        var index = 0;
        foreach (var group in Groups(characters))
        {
            var run = new Run
            {
                Text = group.Text,
                Foreground = group.State switch
                {
                    TypingTestCharacterState.Correct => green,
                    TypingTestCharacterState.Wrong => red,
                    TypingTestCharacterState.Next => text,
                    _ => secondary,
                },
            };
            reference.Inlines.Add(run);
            var background = group.State switch
            {
                TypingTestCharacterState.Correct => greenBack,
                TypingTestCharacterState.Wrong => redBack,
                TypingTestCharacterState.Next => nextBack,
                _ => null,
            };
            if (background is not null)
            {
                var highlighter = new TextHighlighter { Background = background, Foreground = run.Foreground };
                highlighter.Ranges.Add(new TextRange { StartIndex = index, Length = group.Text.Length });
                reference.TextHighlighters.Add(highlighter);
            }

            index += group.Text.Length;
        }
    }

    private static IEnumerable<(string Text, TypingTestCharacterState State)> Groups(IReadOnlyList<(string Character, TypingTestCharacterState State)> characters)
    {
        var start = 0;
        for (var i = 1; i <= characters.Count; i++)
        {
            if (i == characters.Count || characters[i].State != characters[start].State)
            {
                yield return (string.Concat(characters.Skip(start).Take(i - start).Select(c => c.Character)), characters[start].State);
                start = i;
            }
        }
    }

    private static SolidColorBrush Soft(Brush brush, double opacity)
    {
        var color = brush is SolidColorBrush solid ? solid.Color : Microsoft.UI.Colors.Gray;
        return new SolidColorBrush(Windows.UI.Color.FromArgb((byte)(255 * opacity), color.R, color.G, color.B));
    }

    private void Restyle()
    {
        extra.Foreground = ThemeBrushes.Get(this, "SystemRedBrush");
        progress.Foreground = ThemeBrushes.Get(this, "AccentFillBrush");
        input.Background = ThemeBrushes.Get(this, "CardBrush");
    }

    private static string Elapsed(double seconds)
    {
        var total = (int)Math.Round(seconds, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{total / 60}:{total % 60:00}");
    }

    private static StackPanel IconLabel(string glyph, string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12, FontFamily = Res<FontFamily>("IconFontFamily"), VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private static Grid HeaderRow(string title, TextBlock trailing)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Style = Style("MetaTextStyle") });
        Grid.SetColumn(trailing, 1);
        grid.Children.Add(trailing);
        return grid;
    }

    private static Border Card(UIElement child, Thickness padding)
    {
        var card = new Border { Child = child, Padding = padding, CornerRadius = Res<CornerRadius>("CardRadius"), BorderThickness = new Thickness(1) };
        void Paint()
        {
            card.Background = ThemeBrushes.Get(card, "CardBrush");
            card.BorderBrush = ThemeBrushes.Get(card, "CardBorderBrush");
        }

        card.Loaded += (_, _) => Paint();
        card.ActualThemeChanged += (_, _) => Paint();
        return card;
    }
}
