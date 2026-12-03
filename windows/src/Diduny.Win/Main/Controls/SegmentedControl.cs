using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Diduny.Win.Main.Controls;

/// <summary>
/// A small segmented picker as on the Mac settings rows ("Normal | For chat"): chip track, radius segmentTrack, the
/// selected segment filled with accentFill and white text (M9 is an instant colour change here). Arrow keys move the
/// choice; each segment is a radio item for Narrator.
/// </summary>
public sealed partial class SegmentedControl : Grid
{
    private readonly StackPanel panel = new() { Orientation = Orientation.Horizontal };
    private readonly List<RadioButton> segments = [];
    private int selectedIndex = -1;

    public SegmentedControl()
    {
        Padding = new Thickness(2);
        CornerRadius = new CornerRadius(8);
        Children.Add(panel);
        Loaded += (_, _) => Restyle();
        ActualThemeChanged += (_, _) => Restyle();
    }

    public event Action<int>? SelectionChanged;

    public int SelectedIndex
    {
        get => selectedIndex;
        set
        {
            if (value == selectedIndex)
            {
                return;
            }

            selectedIndex = value;
            for (var i = 0; i < segments.Count; i++)
            {
                segments[i].IsChecked = i == value;
            }

            Restyle();
        }
    }

    public void SetItems(string groupName, IEnumerable<string> labels)
    {
        panel.Children.Clear();
        segments.Clear();
        AutomationProperties.SetName(this, groupName);
        var index = 0;
        foreach (var label in labels)
        {
            var i = index++;
            var segment = new RadioButton
            {
                GroupName = groupName + GetHashCode(),
                Content = label,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(12, 3, 12, 4),
                FontSize = 13,
                CornerRadius = new CornerRadius(6),
                Template = SegmentTemplate,
                IsChecked = i == selectedIndex,
            };
            AutomationProperties.SetName(segment, label);
            segment.Checked += (_, _) =>
            {
                if (selectedIndex == i)
                {
                    return;
                }

                selectedIndex = i;
                Restyle();
                SelectionChanged?.Invoke(i);
            };
            segments.Add(segment);
            panel.Children.Add(segment);
        }

        Restyle();
    }

    private void Restyle()
    {
        Background = ThemeBrushes.Get(this, "ChipBrush");
        var accent = ThemeBrushes.Get(this, "AccentFillBrush");
        var text = ThemeBrushes.Get(this, "TextBrush");
        for (var i = 0; i < segments.Count; i++)
        {
            var selected = i == selectedIndex;
            segments[i].Background = selected ? accent : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            segments[i].Foreground = selected ? new SolidColorBrush(Microsoft.UI.Colors.White) : text;
        }
    }

    private static ControlTemplate SegmentTemplate => (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
        """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="RadioButton">
            <Border Background="{TemplateBinding Background}" CornerRadius="{TemplateBinding CornerRadius}" Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" Foreground="{TemplateBinding Foreground}" Content="{TemplateBinding Content}" />
            </Border>
        </ControlTemplate>
        """);
}
