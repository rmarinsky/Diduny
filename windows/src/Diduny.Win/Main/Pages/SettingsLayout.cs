using Diduny.Win.Main.Controls;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Diduny.Win.Main.Pages;

/// <summary>Small builders the code-only settings pages (Modes and shortcuts, Languages) share, on the theme tokens.</summary>
internal static class SettingsLayout
{
    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    public static T Res<T>(string key) => (T)Application.Current.Resources[key];

    /// <summary>The page frame of GeneralPage: padding 24, column max width 888, title and subtitle.</summary>
    public static (ScrollViewer Root, StackPanel Column) Page(string title, string subtitle, string automationId)
    {
        var column = new StackPanel { Padding = new Thickness(24, 18, 24, 24), MaxWidth = 888, HorizontalAlignment = HorizontalAlignment.Stretch };
        var heading = new TextBlock { Text = title, Style = Style("PageTitleTextStyle") };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        column.Children.Add(heading);
        column.Children.Add(new TextBlock { Text = subtitle, Style = Style("PageSubtitleTextStyle"), Margin = new Thickness(0, 4, 0, 14) });
        var root = new ScrollViewer { Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };
        AutomationProperties.SetAutomationId(root, automationId);
        return (root, column);
    }

    public static TextBlock GroupHeading(string text, bool first = false)
    {
        var heading = new TextBlock { Text = text, Style = Style("GroupHeadingTextStyle") };
        if (first)
        {
            heading.Margin = new Thickness(0, 0, 0, 8);
        }

        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        return heading;
    }

    public static TextBlock Meta(string text, bool wrap = true) => new()
    {
        Text = text,
        Style = Style("MetaTextStyle"),
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    public static TextBlock Body(string text, bool strong = false) => new()
    {
        Text = text,
        Style = Style("BodyTextStyle"),
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>A 1 epx line in LineBrush (the Mac hairline).</summary>
    public static Border Line()
    {
        var line = new Border { Height = 1, HorizontalAlignment = HorizontalAlignment.Stretch };
        line.Loaded += (_, _) => line.Background = ThemeBrushes.Get(line, "LineBrush");
        line.ActualThemeChanged += (_, _) => line.Background = ThemeBrushes.Get(line, "LineBrush");
        return line;
    }

    public static ToggleSwitch Switch(string name, Action<bool> changed, Func<bool> loading)
    {
        var toggle = new ToggleSwitch { OnContent = string.Empty, OffContent = string.Empty, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(toggle, name);
        toggle.Toggled += (_, _) =>
        {
            if (!loading())
            {
                changed(toggle.IsOn);
            }
        };
        return toggle;
    }

    /// <summary>
    /// Port of: PickerField (Diduny/Features/DesignSystem/PickerField.swift): a tinted field with an optional label,
    /// the value in accent text, and a chevron; the menu opens under it. Without a menu it is the static grey field.
    /// </summary>
    public static Button PickerField(string? label, string value, MenuFlyout? menu, string automationName)
    {
        var content = new Grid { ColumnSpacing = 6 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var labelText = new TextBlock { Text = label ?? string.Empty, FontSize = Res<double>("MetaFontSize"), VerticalAlignment = VerticalAlignment.Center };
        var valueText = new TextBlock { Text = value, FontWeight = FontWeights.SemiBold, FontSize = Res<double>("ContentFontSize"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var chevron = new FontIcon { Glyph = "", FontSize = 10, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(valueText, 1);
        Grid.SetColumn(chevron, 2);
        content.Children.Add(labelText);
        content.Children.Add(valueText);
        if (menu is not null)
        {
            content.Children.Add(chevron);
            valueText.HorizontalAlignment = label is null ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        }

        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 5, 10, 6),
            MinHeight = 30,
            BorderThickness = new Thickness(0),
            CornerRadius = Res<CornerRadius>("FieldRadius"),
            Flyout = menu,
            IsTabStop = menu is not null,
        };
        AutomationProperties.SetName(button, automationName);
        AutomationProperties.SetItemStatus(button, value);
        void Restyle()
        {
            button.Background = ThemeBrushes.Get(button, menu is null ? "BoxBrush" : "TintBrush");
            valueText.Foreground = ThemeBrushes.Get(button, menu is null ? "TextBrush" : "AccentTextBrush");
            labelText.Foreground = ThemeBrushes.Get(button, "SecondaryTextBrush");
            chevron.Foreground = ThemeBrushes.Get(button, "AccentTextBrush");
        }

        button.Loaded += (_, _) => Restyle();
        button.ActualThemeChanged += (_, _) => Restyle();
        return button;
    }

    /// <summary>A menu item with a tick on the chosen value (the Mac PickerMenu row).</summary>
    public static ToggleMenuFlyoutItem MenuItem(string text, bool chosen, Action pick)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = chosen };
        item.Click += (_, _) => pick();
        return item;
    }
}
