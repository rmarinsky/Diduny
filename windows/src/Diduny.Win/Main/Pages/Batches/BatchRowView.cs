using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// Port of: RecordingsLibraryView.batchesCard row (spec 14 section 8.4). Padding 16 x 12, spacing 12: [stack icon on an
/// accent tile 32] [name / description or "No description"] [“%d recordings” / status].
/// </summary>
public sealed partial class BatchRowView : Grid
{
    private readonly Border tile = new() { Width = 32, Height = 32, CornerRadius = new CornerRadius(8) };
    private readonly FontIcon glyph = BatchUi.Icon(BatchUi.GlyphStack, 15);
    private readonly TextBlock name = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
    private readonly TextBlock description = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
    private readonly TextBlock count = new() { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock status = new() { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Border divider = new() { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, -12) };
    private RecordingsPage? page;
    private BatchListRow? row;

    public BatchRowView()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnSpacing = 12;
        Padding = new Thickness(16, 12, 16, 12);
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        AutomationProperties.SetAutomationId(this, "recordings.batch.row");

        tile.Child = glyph;
        tile.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(tile);

        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(name);
        text.Children.Add(description);
        SetColumn(text, 1);
        Children.Add(text);

        var meta = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(count);
        meta.Children.Add(status);
        SetColumn(meta, 2);
        Children.Add(meta);

        SetColumnSpan(divider, 3);
        Children.Add(divider);
        ActualThemeChanged += (_, _) => Render();
    }

    public void Bind(RecordingsPage owner, BatchListRow batch, bool isLast)
    {
        page = owner;
        row = batch;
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
        tile.Background = BatchUi.Brush(this, "TintBrush");
        glyph.Foreground = BatchUi.Brush(this, "AccentBrush");
        name.Text = row.Batch.Name;
        name.Foreground = BatchUi.Brush(this, "TextBrush");
        description.Text = row.Batch.Description.Length == 0 ? s["Batch_NoDescription"] : row.Batch.Description;
        description.Foreground = BatchUi.Brush(this, "SecondaryTextBrush");
        count.Text = BatchUi.Format(s["Batch_RecordingsCount"], row.Batch.RecordingIds.Count);
        status.Text = row.Status;
        count.Foreground = status.Foreground = BatchUi.Brush(this, "SecondaryTextBrush");
        divider.Background = BatchUi.Brush(this, "SeparatorBrush");
        Background = page.IsBatchOpen(row.Batch.Id) ? BatchUi.Brush(this, "TintBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        AutomationProperties.SetName(this, name.Text);
    }
}
