using Diduny.Win.Main.Controls;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>P9 S3: small pieces the composer, the inspectors and the rows share (the detail column's type scale).</summary>
internal static class BatchUi
{
    // Segoe Fluent Icons (OPEN-QUESTION as spec 05 section 3.2: the system icon font has the nearest glyphs).
    public const string GlyphClose = "";
    public const string GlyphAdd = "";
    public const string GlyphDocumentAdd = "";
    public const string GlyphDocument = "";
    public const string GlyphVideo = "";
    public const string GlyphWaveform = "";
    public const string GlyphStack = "";
    public const string GlyphStop = "";
    public const string GlyphRefresh = "";
    public const string GlyphCopy = "";
    public const string GlyphLink = "";
    public const string GlyphChevronRight = "";
    public const string GlyphChevronDown = "";
    public const string GlyphRemove = "";
    public const string GlyphCheckAll = "";
    public const string GlyphCheckSome = "";
    public const string GlyphCheckNone = "";

    public static FontFamily IconFont => (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"];

    public static Brush Brush(FrameworkElement owner, string key) => ThemeBrushes.Get(owner, key);

    public static FontIcon Icon(string glyph, double size, Brush? foreground = null)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = size, FontFamily = IconFont };
        if (foreground is not null)
        {
            icon.Foreground = foreground;
        }

        return icon;
    }

    public static TextBlock Text(string text, double size, Brush foreground, bool semibold = false, int maxLines = 0) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = foreground,
        TextWrapping = maxLines == 1 ? TextWrapping.NoWrap : TextWrapping.Wrap,
        TextTrimming = maxLines > 0 ? TextTrimming.CharacterEllipsis : TextTrimming.None,
        MaxLines = maxLines,
        FontWeight = semibold ? FontWeights.SemiBold : FontWeights.Normal,
    };

    /// <summary>Section caption: the Mac <c>.caption.weight(.semibold)</c>, secondary; the strings are upper case.</summary>
    public static TextBlock Caption(FrameworkElement owner, string text) => Text(text, 11, Brush(owner, "SecondaryTextBrush"), semibold: true);

    public static Button Button(string text, string id, Action action, string style = "ChipButtonStyle")
    {
        var button = new Button { Style = (Style)Application.Current.Resources[style], Content = text, FontSize = 12 };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => action();
        return button;
    }

    public static Button Accent(string text, string id, Action action) => Button(text, id, action, "BrandAccentButtonStyle");

    /// <summary>A small button with a glyph and a label.</summary>
    public static Button IconText(string glyph, string text, string id, Action action)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(Icon(glyph, 12));
        content.Children.Add(new TextBlock { Text = text, FontSize = 12 });
        var button = new Button { Style = (Style)Application.Current.Resources["ChipButtonStyle"], Content = content };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>A borderless glyph button with a name and a tooltip.</summary>
    public static Button IconButton(string glyph, string name, string id, Action action, double size = 24)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["CircleIconButtonStyle"],
            Width = size,
            Height = size,
            Content = Icon(glyph, 10),
        };
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    public static HyperlinkButton Link(FrameworkElement owner, string text, string id, Action action)
    {
        var link = new HyperlinkButton { Content = text, FontSize = 12, Padding = new Thickness(0), MinHeight = 0, Foreground = Brush(owner, "AccentTextBrush") };
        AutomationProperties.SetAutomationId(link, id);
        link.Click += (_, _) => action();
        return link;
    }

    /// <summary>The Mac <c>quaternaryLabelColor.opacity(0.08)</c> box: radius 8, padding 10.</summary>
    public static Border Box(FrameworkElement owner, UIElement child, double padding = 10) => new()
    {
        Background = Brush(owner, "BoxBrush"),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(padding),
        Child = child,
    };

    public static Border Divider(FrameworkElement owner) => new() { Height = 1, Background = Brush(owner, "SeparatorBrush") };

    public static TextBox Field(string placeholder, string id, bool multiline = false, int minLines = 2, int maxLines = 4)
    {
        var box = new TextBox { PlaceholderText = placeholder, FontSize = 13 };
        AutomationProperties.SetName(box, placeholder);
        AutomationProperties.SetAutomationId(box, id);
        if (multiline)
        {
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.MinHeight = 12 + (minLines * 19);
            box.MaxHeight = 12 + (maxLines * 19);
            ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        }

        return box;
    }

    public static string Format(string format, params object[] values) => string.Format(System.Globalization.CultureInfo.CurrentCulture, format, values);
}
