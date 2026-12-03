using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace Diduny.Win.Main.Controls;

/// <summary>
/// Port of: SettingsLineRow (Diduny/Features/DesignSystem/SettingsLineRow.swift). Title (body) and an optional
/// caption (meta, secondary) on the left, the controls on the right with 8 between them, 9 above and below, a 1 pt
/// hairline under the row. Min height <c>DS.Layout.settingRowMinHeight</c>.
/// </summary>
[ContentProperty(Name = nameof(Controls))]
public sealed partial class SettingsRow : Grid
{
    private readonly TextBlock title = new();
    private readonly TextBlock caption = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel controlsPanel = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border hairline = new() { Height = 1, VerticalAlignment = VerticalAlignment.Bottom };

    public SettingsRow()
    {
        MinHeight = (double)Application.Current.Resources["SettingRowMinHeight"];
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        title.Style = (Style)Application.Current.Resources["BodyTextStyle"];
        caption.Style = (Style)Application.Current.Resources["MetaTextStyle"];
        caption.Margin = new Thickness(0, 2, 0, 0);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 9, 16, 9) };
        text.Children.Add(title);
        text.Children.Add(caption);
        Children.Add(text);

        controlsPanel.Margin = new Thickness(0, 9, 0, 9);
        SetColumn(controlsPanel, 1);
        Children.Add(controlsPanel);

        hairline.SetValue(ColumnSpanProperty, 2);
        Children.Add(hairline);
        Loaded += (_, _) => hairline.Background = ThemeBrushes.Get(this, "LineBrush");
        ActualThemeChanged += (_, _) => hairline.Background = ThemeBrushes.Get(this, "LineBrush");
    }

    public string Title
    {
        get => title.Text;
        set
        {
            title.Text = value;
            AutomationProperties.SetName(this, value);
        }
    }

    public string? Caption
    {
        get => caption.Text;
        set
        {
            caption.Text = value ?? string.Empty;
            caption.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>Off for the last row of a group that has none under it (Mac <c>showsHairline: false</c>).</summary>
    public bool ShowsHairline
    {
        get => hairline.Visibility == Visibility.Visible;
        set => hairline.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The controls on the right, in order.</summary>
    public UIElementCollection Controls => controlsPanel.Children;

    /// <summary>The caption text block, to colour a state caption.</summary>
    public TextBlock CaptionText => caption;
}
