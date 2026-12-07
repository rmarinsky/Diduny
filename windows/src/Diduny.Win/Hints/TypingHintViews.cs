using Diduny.Win.Core.Typing.Papuga;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;

namespace Diduny.Win.Hints;

// Port of: TypingHintContent (Diduny/Features/TypingHints/TypingHintPresenter.swift)
/// <summary>What one hint window draws, with the actions its buttons call (on the UI thread).</summary>
internal abstract record TypingHintContent
{
    /// <summary>The hint after a fix. <paramref name="OnClick"/> null: it cannot be undone (the receipt, click-through).</summary>
    public sealed record Undo(Action? OnClick) : TypingHintContent;

    /// <summary>After Convert swapped a selection.</summary>
    public sealed record Swapped : TypingHintContent;

    public sealed record Recovery(TypingRecoveryHint Hint, Action OnClick) : TypingHintContent;

    public sealed record Chip(string Original, string Candidate, TimeSpan TimeToLive, Action OnApply, Action OnDismiss) : TypingHintContent;

    public sealed record Proposal(TypingProposalHint Hint, Action OnReplace, Action OnDismiss, Action OnNeverReplace) : TypingHintContent;

    /// <summary>The logo hints sit right of the changed text; the rest at the pointer.</summary>
    public bool PlacesAtText => this is Undo or Swapped;

    public bool TakesClicks => this is not (Undo { OnClick: null } or Swapped);

    /// <summary>Between the point and the hint's top edge, epx (Papuga: 6, proposal 8).</summary>
    public double Gap => this is Proposal ? 8 : 6;

    /// <summary>Port of: TypingHintContent.widthRange, epx.</summary>
    public (double Min, double Max) WidthRange => this switch
    {
        Chip => (170, 360),
        Proposal => (260, 560),
        _ => (0, 320),
    };
}

// Port of: TypingHintView, HintPill, LogoHint, DeferredChip, ProposalHint and the TypingProposalHint and
// TypingRecoveryHint titles (Diduny/Features/TypingHints/TypingHintViews.swift, TypingHintPanel.swift).
/// <summary>Builds the hint contents in code on the theme tokens. Strings are EN and UK (Hint_ keys).</summary>
internal static class TypingHintViews
{
    /// <summary>The words follow while the logo lands (Mac LogoHint.landing).</summary>
    public static readonly TimeSpan Landing = TimeSpan.FromSeconds(0.2);

    /// <summary>How long "Oops, fixed" stays before "Undo fix" (Mac LogoHint.firstWords).</summary>
    public static readonly TimeSpan FirstWords = TimeSpan.FromSeconds(0.6);

    private static Style Style(string key) => (Style)Application.Current.Resources[key];

    private static T Res<T>(string key) => (T)Application.Current.Resources[key];

    public static string Title(TypingHintContent content, Localizer s) => content switch
    {
        TypingHintContent.Undo { OnClick: null } => s["Hint_OopsFixed"],
        TypingHintContent.Undo => s["Hint_UndoFix"],
        TypingHintContent.Swapped => s["Hint_Swapped"],
        TypingHintContent.Recovery r => RecoveryTitle(r.Hint, s),
        TypingHintContent.Chip => s["Hint_ApplyDeferred"],
        TypingHintContent.Proposal p => ProposalTitle(p.Hint, s),
        _ => string.Empty,
    };

    /// <summary>What a screen reader hears when the hint appears (Mac TypingHintContent.announcement).</summary>
    public static string Announcement(TypingHintContent content, Localizer s) => content switch
    {
        TypingHintContent.Chip c => $"{Title(content, s)}: {c.Original} → {c.Candidate}",
        TypingHintContent.Proposal p => s.Format("Hint_ReceiptLabel", p.Hint.Original, p.Hint.Candidate),
        _ => Title(content, s),
    };

    public static string RecoveryTitle(TypingRecoveryHint hint, Localizer s) =>
        hint == TypingRecoveryHint.ApplyAgain ? s["Hint_ApplyAgain"] : s["Hint_BringBack"];

    public static string ProposalTitle(TypingProposalHint hint, Localizer s) =>
        hint.Kind == TypingProposalKind.Correction ? s["Hint_PossibleFix"] : s["Hint_PossibleReplacement"];

    /// <summary>The view, and a callback that runs the timed parts (logo words, chip drain) once it is on screen.</summary>
    public static (FrameworkElement View, Action OnShown) Build(TypingHintContent content, Localizer s, bool reduceMotion) => content switch
    {
        TypingHintContent.Undo u => LogoHint(s["Hint_OopsFixed"], u.OnClick is null ? null : s["Hint_UndoFix"], u.OnClick, reduceMotion),
        TypingHintContent.Swapped => LogoHint(s["Hint_Swapped"], null, null, reduceMotion),
        TypingHintContent.Recovery r => (RecoveryPill(RecoveryTitle(r.Hint, s), r.OnClick), () => { }),
        TypingHintContent.Chip c => DeferredChip(c, s),
        TypingHintContent.Proposal p => (ProposalView(p, s), () => { }),
        _ => (new Grid(), () => { }),
    };

    // MARK: Logo hint

    private static (FrameworkElement, Action) LogoHint(string title, string? then, Action? onClick, bool reduceMotion)
    {
        var text = new TextBlock
        {
            Text = title,
            FontSize = Res<double>("HeadlineFontSize"),
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            Opacity = reduceMotion ? 1 : 0,
        };
        // The hidden longer words give the hint the width of both, so the change never clips (Mac LogoHint.pills).
        var sizer = new Grid();
        sizer.Children.Add(text);
        if (then is not null)
        {
            sizer.Children.Add(new TextBlock { Text = then, FontSize = text.FontSize, FontWeight = FontWeights.SemiBold, Opacity = 0, IsHitTestVisible = false });
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Padding = new Thickness(4, 0, 12, 0), Height = 40 };
        row.Children.Add(LogoDisc());
        row.Children.Add(sizer);
        var surface = Surface(row);
        AutomationProperties.SetName(surface, then ?? title);

        void OnShown()
        {
            if (!reduceMotion)
            {
                Fade(text, 0, 1, TimeSpan.FromSeconds(0.2), Landing);
            }

            if (then is not null)
            {
                _ = SwapWordsLaterAsync(text, then, (reduceMotion ? TimeSpan.Zero : Landing) + FirstWords);
            }
        }

        return (onClick is null ? surface : Clickable(surface, onClick, then ?? title), OnShown);
    }

    private static async Task SwapWordsLaterAsync(TextBlock text, string then, TimeSpan delay)
    {
        await Task.Delay(delay);
        text.Text = then;
    }

    /// <summary>The 32 px logo disc with its ring and the check badge (Mac LogoBadge, phase done).</summary>
    private static Grid LogoDisc()
    {
        const double Disc = 32;
        var grid = new Grid { Width = Disc, Height = Disc, VerticalAlignment = VerticalAlignment.Center };
        var logo = new Image
        {
            Source = new BitmapImage(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "logo-64.png"))),
            Width = Disc - 6,
            Height = Disc - 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var ring = new Ellipse { StrokeThickness = 2, Width = Disc, Height = Disc };
        var badge = new Grid { Width = 13, Height = 13, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -2) };
        var badgeFill = new Ellipse();
        badge.Children.Add(badgeFill);
        badge.Children.Add(new FontIcon { Glyph = "", FontSize = 8, FontFamily = Res<FontFamily>("IconFontFamily"), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) });
        grid.Children.Add(logo);
        grid.Children.Add(ring);
        grid.Children.Add(badge);
        void Restyle()
        {
            ring.Stroke = ThemeBrushes.Get(grid, "LogoRingBrush");
            badgeFill.Fill = ThemeBrushes.Get(grid, "AccentFillBrush");
        }

        grid.Loaded += (_, _) => Restyle();
        grid.ActualThemeChanged += (_, _) => Restyle();
        return grid;
    }

    // MARK: Recovery pill

    private static Button RecoveryPill(string title, Action onClick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Padding = new Thickness(12, 0, 12, 0), Height = 32 };
        var symbol = new FontIcon { Glyph = "", FontSize = 12, FontFamily = Res<FontFamily>("IconFontFamily"), VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(symbol);
        row.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = Res<double>("CalloutFontSize"),
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var surface = Surface(row);
        symbol.Loaded += (_, _) => symbol.Foreground = ThemeBrushes.Get(symbol, "SecondaryTextBrush");
        return Clickable(surface, onClick, title);
    }

    // MARK: Deferred chip

    private static (FrameworkElement, Action) DeferredChip(TypingHintContent.Chip chip, Localizer s)
    {
        var grid = new Grid { Height = 32, Padding = new Thickness(12, 0, 6, 0), ColumnSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var original = new TextBlock { Text = chip.Original, FontSize = Res<double>("CalloutFontSize"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 140 };
        var arrow = new FontIcon { Glyph = "", FontSize = 10, FontFamily = Res<FontFamily>("IconFontFamily") };
        var candidate = new TextBlock { Text = chip.Candidate, FontSize = Res<double>("CalloutFontSize"), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 140 };
        words.Children.Add(original);
        words.Children.Add(arrow);
        words.Children.Add(candidate);
        var apply = PlainButton(words);
        apply.HorizontalAlignment = HorizontalAlignment.Stretch;
        apply.HorizontalContentAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(apply, s["Hint_ApplyDeferred"]);
        AutomationProperties.SetItemStatus(apply, $"{chip.Original} → {chip.Candidate}");
        AutomationProperties.SetAutomationId(apply, "typingHint.chip.apply");
        apply.Click += (_, _) => chip.OnApply();
        grid.Children.Add(apply);

        var close = PlainButton(new FontIcon { Glyph = "", FontSize = 10, FontFamily = Res<FontFamily>("IconFontFamily") });
        close.Width = 20;
        close.Height = 20;
        AutomationProperties.SetName(close, s["Hint_Close"]);
        AutomationProperties.SetAutomationId(close, "typingHint.chip.dismiss");
        close.Click += (_, _) => chip.OnDismiss();
        Grid.SetColumn(close, 1);
        grid.Children.Add(close);

        // A transform, not an animated width: the countdown never changes the layout. Linear in every motion setting.
        var drain = new Rectangle { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, RenderTransform = new ScaleTransform(), RenderTransformOrigin = new Windows.Foundation.Point(0, 0.5), IsHitTestVisible = false };
        var host = new Grid();
        host.Children.Add(grid);
        host.Children.Add(drain);
        var surface = Surface(host);
        void Restyle()
        {
            original.Foreground = ThemeBrushes.Get(surface, "SecondaryTextBrush");
            arrow.Foreground = ThemeBrushes.Get(surface, "SecondaryTextBrush");
            candidate.Foreground = ThemeBrushes.Get(surface, "AccentTextBrush");
            close.Foreground = ThemeBrushes.Get(surface, "SecondaryTextBrush");
            drain.Fill = ThemeBrushes.Get(surface, "AccentFillBrush");
        }

        surface.Loaded += (_, _) => Restyle();
        surface.ActualThemeChanged += (_, _) => Restyle();

        void OnShown()
        {
            var animation = new DoubleAnimation { From = 1, To = 0, Duration = chip.TimeToLive, EnableDependentAnimation = false };
            Storyboard.SetTarget(animation, drain.RenderTransform);
            Storyboard.SetTargetProperty(animation, "ScaleX");
            var board = new Storyboard();
            board.Children.Add(animation);
            board.Begin();
        }

        return (surface, OnShown);
    }

    // MARK: Proposal

    private static Border ProposalView(TypingHintContent.Proposal proposal, Localizer s)
    {
        var hint = proposal.Hint;
        var stack = new StackPanel { Spacing = Res<double>("PanelBlockGap"), Padding = new Thickness(13) };

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock
        {
            Text = ProposalTitle(hint, s),
            FontSize = Res<double>("HeadlineFontSize"),
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        header.Children.Add(title);

        var escContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        escContent.Children.Add(new FontIcon { Glyph = "", FontSize = 9, FontFamily = Res<FontFamily>("IconFontFamily") });
        escContent.Children.Add(new TextBlock { Text = "Esc", FontSize = Res<double>("KeycapFontSize"), FontWeight = FontWeights.SemiBold });
        var esc = PlainButton(escContent);
        esc.Height = 22;
        esc.Padding = new Thickness(6, 0, 6, 0);
        esc.CornerRadius = Res<CornerRadius>("IconButtonRadius");
        ToolTipService.SetToolTip(esc, s["Hint_CloseTooltip"]);
        AutomationProperties.SetName(esc, s["Hint_Close"]);
        AutomationProperties.SetAutomationId(esc, "typingHint.proposal.dismiss");
        esc.Click += (_, _) => proposal.OnDismiss();
        Grid.SetColumn(esc, 1);
        header.Children.Add(esc);
        stack.Children.Add(header);

        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var source = Pill(hint.Original);
        var arrow = new FontIcon { Glyph = "", FontSize = 12, FontFamily = Res<FontFamily>("IconFontFamily"), VerticalAlignment = VerticalAlignment.Center };
        var target = Pill(hint.Candidate);
        pills.Children.Add(source.Border);
        pills.Children.Add(arrow);
        pills.Children.Add(target.Border);
        AutomationProperties.SetName(pills, s.Format("Hint_ReceiptLabel", hint.Original, hint.Candidate));
        stack.Children.Add(pills);

        var footer = new Grid { ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var neverText = new TextBlock
        {
            Text = s.Format(hint.Kind == TypingProposalKind.Correction ? "Hint_NeverFix" : "Hint_NeverReplace", hint.Original),
            FontSize = Res<double>("CaptionFontSize"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var never = PlainButton(neverText);
        never.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTipService.SetToolTip(never, s["Hint_NeverSuggest"]);
        AutomationProperties.SetName(never, neverText.Text);
        AutomationProperties.SetAutomationId(never, "typingHint.proposal.never");
        never.Click += (_, _) => proposal.OnNeverReplace();
        footer.Children.Add(never);

        var enterContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        enterContent.Children.Add(new FontIcon { Glyph = "", FontSize = 10, FontFamily = Res<FontFamily>("IconFontFamily"), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) });
        enterContent.Children.Add(new TextBlock { Text = "Enter", FontSize = Res<double>("KeycapFontSize"), FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) });
        var replace = PlainButton(enterContent);
        replace.Height = 24;
        replace.Padding = new Thickness(8, 0, 8, 0);
        replace.CornerRadius = Res<CornerRadius>("PanelButtonRadius");
        ToolTipService.SetToolTip(replace, s[hint.CreatesRuleOnAcceptance ? "Hint_ReplaceAndRule" : "Hint_FixThisCase"]);
        AutomationProperties.SetName(replace, s["Hint_Replace"]);
        AutomationProperties.SetAutomationId(replace, "typingHint.proposal.replace");
        replace.Click += (_, _) => proposal.OnReplace();
        Grid.SetColumn(replace, 1);
        footer.Children.Add(replace);
        stack.Children.Add(footer);

        var surface = new Border { Child = stack, BorderThickness = new Thickness(1), CornerRadius = Res<CornerRadius>("WindowCornerRadius") };
        AutomationProperties.SetName(surface, ProposalTitle(hint, s));
        void Restyle()
        {
            surface.Background = ThemeBrushes.Get(surface, "PanelBrush");
            surface.BorderBrush = ThemeBrushes.Get(surface, "LineBrush");
            title.Foreground = ThemeBrushes.Get(surface, "TextBrush");
            esc.Background = ThemeBrushes.Get(surface, "ChipBrush");
            esc.Foreground = ThemeBrushes.Get(surface, "SecondaryTextBrush");
            source.Border.Background = ThemeBrushes.Get(surface, "BoxBrush");
            source.Text.Foreground = ThemeBrushes.Get(surface, "TextBrush");
            target.Border.Background = ThemeBrushes.Get(surface, "TintBrush");
            target.Text.Foreground = ThemeBrushes.Get(surface, "AccentTextBrush");
            arrow.Foreground = ThemeBrushes.Get(surface, "SecondaryTextBrush");
            neverText.Foreground = ThemeBrushes.Get(surface, "SecondaryTextBrush");
            replace.Background = ThemeBrushes.Get(surface, "AccentFillBrush");
        }

        surface.Loaded += (_, _) => Restyle();
        surface.ActualThemeChanged += (_, _) => Restyle();
        return surface;
    }

    private static (Border Border, TextBlock Text) Pill(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 220,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return (new Border { Child = block, Height = 24, Padding = new Thickness(8, 0, 8, 0), CornerRadius = Res<CornerRadius>("FieldRadius") }, block);
    }

    // MARK: Building blocks

    /// <summary>The small toast shape (Mac HintPillSurface): panel fill, tint border, highlight on hover.</summary>
    private static Border Surface(UIElement child)
    {
        var border = new Border { Child = child, BorderThickness = new Thickness(1), CornerRadius = Res<CornerRadius>("WindowCornerRadius") };
        var hovered = false;
        void Restyle()
        {
            border.Background = ThemeBrushes.Get(border, "PanelBrush");
            border.BorderBrush = ThemeBrushes.Get(border, hovered ? "AccentTextBrush" : "TintBorderBrush");
            if (child is Panel panel)
            {
                foreach (var text in panel.Children.OfType<TextBlock>())
                {
                    text.Foreground = ThemeBrushes.Get(border, "TextBrush");
                }

                foreach (var grid in panel.Children.OfType<Grid>())
                {
                    foreach (var text in grid.Children.OfType<TextBlock>())
                    {
                        text.Foreground = ThemeBrushes.Get(border, "TextBrush");
                    }
                }
            }
        }

        border.Loaded += (_, _) => Restyle();
        border.ActualThemeChanged += (_, _) => Restyle();
        border.PointerEntered += (_, _) =>
        {
            hovered = true;
            Restyle();
        };
        border.PointerExited += (_, _) =>
        {
            hovered = false;
            Restyle();
        };
        return border;
    }

    private static Button Clickable(FrameworkElement surface, Action onClick, string name)
    {
        var button = PlainButton(surface);
        button.Padding = new Thickness(0);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>A button that draws only its content (the Mac <c>.plain</c> style), with a transparent hit area.</summary>
    private static Button PlainButton(UIElement content) => new()
    {
        Content = content,
        Template = PlainTemplate,
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        Padding = new Thickness(0),
        MinWidth = 0,
        MinHeight = 0,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    private static ControlTemplate PlainTemplate => (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
        """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
            <Border Background="{TemplateBinding Background}" CornerRadius="{TemplateBinding CornerRadius}" Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="{TemplateBinding VerticalContentAlignment}"
                                  Foreground="{TemplateBinding Foreground}" Content="{TemplateBinding Content}" />
            </Border>
        </ControlTemplate>
        """);

    public static void Fade(UIElement element, double from, double to, TimeSpan duration, TimeSpan delay, Action? completed = null)
    {
        var animation = new DoubleAnimation { From = from, To = to, Duration = duration, BeginTime = delay };
        Storyboard.SetTarget(animation, element);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var board = new Storyboard();
        board.Children.Add(animation);
        if (completed is not null)
        {
            board.Completed += (_, _) => completed();
        }

        board.Begin();
    }
}
