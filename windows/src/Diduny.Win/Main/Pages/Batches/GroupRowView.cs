using Diduny.Win.Core.Presentation;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// Port of: RecordingGroupRowView (Diduny/Features/RecordingsLibrary/RecordingGroupRowView.swift). Padding 16 x 11:
/// [chevron 16] [tri-state check while several are selected] [name / "%d parts, %@ in total"] [duration / day, 76].
/// The chevron turns in 180 ms ease-out (spec 06), at once with reduced motion.
/// </summary>
public sealed partial class GroupRowView : Grid
{
    private static readonly Windows.UI.ViewManagement.UISettings UiSettings = new();

    private readonly Button chevron = new() { Width = 16, Height = 16, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
    private readonly FontIcon chevronGlyph = BatchUi.Icon(BatchUi.GlyphChevronRight, 10);
    private readonly RotateTransform turn = new() { CenterX = 5, CenterY = 5 };
    private readonly Button check = new() { Width = 24, Height = 24, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
    private readonly FontIcon checkGlyph = BatchUi.Icon(BatchUi.GlyphCheckNone, 16);
    private readonly TextBlock name = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
    private readonly TextBlock summary = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
    private readonly TextBlock duration = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly TextBlock day = new() { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Border divider = new() { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, -11) };

    private RecordingsPage? page;
    private GroupListRow? row;
    private bool? shownExpanded;

    public GroupRowView()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        ColumnSpacing = 12;
        Padding = new Thickness(16, 11, 16, 11);
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        AutomationProperties.SetAutomationId(this, "recordings.group.row");

        chevronGlyph.RenderTransform = turn;
        chevron.Content = chevronGlyph;
        chevron.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(chevron, "recordings.group.disclosure");
        chevron.Click += (_, _) =>
        {
            if (row is not null)
            {
                page?.ToggleGroupExpanded(row.Group.Id);
            }
        };
        Children.Add(chevron);

        check.Content = checkGlyph;
        check.VerticalAlignment = VerticalAlignment.Center;
        check.Click += (_, _) =>
        {
            if (row is not null)
            {
                page?.ToggleSelection([.. row.Parts.Select(p => p.Id)]);
            }
        };
        SetColumn(check, 1);
        Children.Add(check);

        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(name);
        text.Children.Add(summary);
        SetColumn(text, 2);
        Children.Add(text);

        var meta = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(duration);
        meta.Children.Add(day);
        SetColumn(meta, 3);
        Children.Add(meta);

        SetColumnSpan(divider, 4);
        Children.Add(divider);
        ActualThemeChanged += (_, _) => Render();
    }

    public void Bind(RecordingsPage owner, GroupListRow group, bool isLast)
    {
        page = owner;
        if (row?.Group.Id != group.Group.Id)
        {
            shownExpanded = null;
        }

        row = group;
        divider.Visibility = isLast ? Visibility.Collapsed : Visibility.Visible;
        Render();
    }

    public void Render()
    {
        if (page is null || row is null)
        {
            return;
        }

        var s = page.Strings;
        var total = RecordingRowRules.DurationText(row.Parts.Sum(p => p.Source?.EffectiveDurationSeconds ?? p.DurationSeconds));
        name.Text = row.Group.Name;
        name.Foreground = BatchUi.Brush(this, "TextBrush");
        summary.Text = BatchUi.Format(s["Group_PartsSummary"], row.Parts.Count, total);
        summary.Foreground = BatchUi.Brush(this, "SecondaryTextBrush");
        duration.Text = total;
        duration.Foreground = BatchUi.Brush(this, "TextBrush");
        day.Text = row.Parts.Count > 0 ? page.DayText(row.Parts[0].CreatedAt) : string.Empty;
        day.Foreground = BatchUi.Brush(this, "SecondaryTextBrush");
        divider.Background = BatchUi.Brush(this, "SeparatorBrush");
        Background = page.IsGroupOpen(row.Group.Id) ? BatchUi.Brush(this, "TintBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        var disclosure = s[row.Expanded ? "Group_HideParts" : "Group_ShowParts"];
        AutomationProperties.SetName(chevron, disclosure);
        ToolTipService.SetToolTip(chevron, disclosure);
        chevronGlyph.Foreground = BatchUi.Brush(this, "SecondaryTextBrush");
        Turn(row.Expanded);

        // The tri-state check shows while several recordings are selected (the Mac selection mode).
        var selected = page.SelectedCount(row.Parts.Select(p => p.Id));
        check.Visibility = page.SelectionActive ? Visibility.Visible : Visibility.Collapsed;
        var all = selected == row.Parts.Count && selected > 0;
        checkGlyph.Glyph = all ? BatchUi.GlyphCheckAll : selected > 0 ? BatchUi.GlyphCheckSome : BatchUi.GlyphCheckNone;
        checkGlyph.Foreground = BatchUi.Brush(this, selected > 0 ? "AccentBrush" : "SecondaryTextBrush");
        var checkName = s[all ? "Group_DeselectAllParts" : "Group_SelectAllParts"];
        AutomationProperties.SetName(check, checkName);
        ToolTipService.SetToolTip(check, checkName);
        AutomationProperties.SetName(this, name.Text);
    }

    private void Turn(bool expanded)
    {
        var angle = expanded ? 90 : 0;
        if (shownExpanded == expanded)
        {
            return;
        }

        var animate = shownExpanded is not null && UiSettings.AnimationsEnabled;
        shownExpanded = expanded;
        if (!animate)
        {
            turn.Angle = angle;
            return;
        }

        var animation = new DoubleAnimation
        {
            To = angle,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, turn);
        Storyboard.SetTargetProperty(animation, nameof(RotateTransform.Angle));
        var story = new Storyboard();
        story.Children.Add(animation);
        story.Begin();
    }
}
