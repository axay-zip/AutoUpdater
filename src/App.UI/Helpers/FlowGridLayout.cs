using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace AutoUpdater.UI.Helpers;

/// <summary>
/// Grid layout for ItemsRepeater whose rows size to their tallest card (UniformGridLayout forces every item to the
/// same height, which cut off cards with more lines). Columns = as many as fit <see cref="MinItemWidth"/>; items
/// stretch to fill the row width. Non-virtualizing: intended for small sets such as the System Info cards.
/// </summary>
public sealed partial class FlowGridLayout : NonVirtualizingLayout
{
    public double MinItemWidth { get; set; } = 320;

    public double ColumnSpacing { get; set; } = 12;

    public double RowSpacing { get; set; } = 12;

    protected override Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? MinItemWidth : availableSize.Width;
        var (columns, itemWidth) = Columns(width);
        double total = 0;
        var children = context.Children;
        for (var start = 0; start < children.Count; start += columns)
        {
            double rowHeight = 0;
            for (var i = start; i < Math.Min(start + columns, children.Count); i++)
            {
                children[i].Measure(new Size(itemWidth, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, children[i].DesiredSize.Height);
            }

            total += rowHeight + (start > 0 ? RowSpacing : 0);
        }

        return new Size(width, total);
    }

    protected override Size ArrangeOverride(NonVirtualizingLayoutContext context, Size finalSize)
    {
        var (columns, itemWidth) = Columns(finalSize.Width);
        double y = 0;
        var children = context.Children;
        for (var start = 0; start < children.Count; start += columns)
        {
            var end = Math.Min(start + columns, children.Count);
            double rowHeight = 0;
            for (var i = start; i < end; i++)
            {
                rowHeight = Math.Max(rowHeight, children[i].DesiredSize.Height);
            }

            for (var i = start; i < end; i++)
            {
                var x = (i - start) * (itemWidth + ColumnSpacing);
                children[i].Arrange(new Rect(x, y, itemWidth, rowHeight));
            }

            y += rowHeight + RowSpacing;
        }

        return finalSize;
    }

    private (int Columns, double ItemWidth) Columns(double width)
    {
        var columns = Math.Max(1, (int)((width + ColumnSpacing) / (MinItemWidth + ColumnSpacing)));
        var itemWidth = (width - ((columns - 1) * ColumnSpacing)) / columns;
        return (columns, Math.Max(0, itemWidth));
    }
}
