using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Diduny.Win.Main.Controls;

/// <summary>
/// The row title line (spec 05 section 3.4): the title, then its badges. The title always keeps one line and
/// truncates with an ellipsis. When the badges and a readable title do not fit side by side (narrow list next to the
/// detail pane), the badges wrap under the title instead of pushing it out. The first child is the title; the
/// others are the badges (and the spinner).
/// </summary>
public sealed partial class TitleBadgeLine : Panel
{
    private const double Spacing = 6;
    private const double RowSpacing = 4;
    private const double MinTitleWidth = 80;

    private readonly List<Rect> slots = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        slots.Clear();
        if (Children.Count == 0)
        {
            return new Size(0, 0);
        }

        var available = availableSize.Width;
        var title = Children[0];
        title.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // Rounded up: a title measured at exactly its desired width can lose its last characters to layout rounding.
        var titleWanted = Math.Ceiling(title.DesiredSize.Width) + 1;

        var badgesWidth = 0.0;
        for (var i = 1; i < Children.Count; i++)
        {
            Children[i].Measure(new Size(available, double.PositiveInfinity));
            badgesWidth += Spacing + Children[i].DesiredSize.Width;
        }

        double titleWidth;
        bool wrap;
        if (double.IsInfinity(available) || titleWanted + badgesWidth <= available)
        {
            titleWidth = titleWanted;
            wrap = false;
        }
        else if (available - badgesWidth >= MinTitleWidth)
        {
            titleWidth = available - badgesWidth;
            wrap = false;
        }
        else
        {
            titleWidth = Math.Min(titleWanted, available);
            wrap = true;
        }

        title.Measure(new Size(titleWidth, double.PositiveInfinity));

        // Lay out rows: [title, badges...] or [title] / [badges, wrapping as needed].
        var rows = new List<List<int>> { new() { 0 } };
        var x = titleWidth;
        for (var i = 1; i < Children.Count; i++)
        {
            var w = Children[i].DesiredSize.Width;
            if ((wrap && i == 1) || x + Spacing + w > available)
            {
                rows.Add([i]);
                x = w;
            }
            else
            {
                rows[^1].Add(i);
                x += Spacing + w;
            }
        }

        var y = 0.0;
        var width = 0.0;
        for (var r = 0; r < rows.Count; r++)
        {
            var height = rows[r].Max(i => Children[i].DesiredSize.Height);
            var left = 0.0;
            foreach (var i in rows[r])
            {
                var size = Children[i].DesiredSize;
                var w = i == 0 ? titleWidth : Math.Min(size.Width, double.IsInfinity(available) ? size.Width : available - left);
                slots.Add(new Rect(left, y + ((height - size.Height) / 2), Math.Max(0, w), size.Height));
                left += w + Spacing;
            }

            width = Math.Max(width, left - Spacing);
            y += height + (r < rows.Count - 1 ? RowSpacing : 0);
        }

        return new Size(double.IsInfinity(available) ? width : Math.Min(width, available), y);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // slots follow the row order, which is the child order.
        for (var i = 0; i < Children.Count && i < slots.Count; i++)
        {
            Children[i].Arrange(slots[i]);
        }

        return finalSize;
    }
}
