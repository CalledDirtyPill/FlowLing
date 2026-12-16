using System.Windows;
using System.Windows.Controls;

namespace FlowLing.App.Windows;

/// <summary>
/// Lays the comparison cards side by side at equal widths, filling the width. Cards that would get narrower
/// than <see cref="MinCardWidth"/> wrap into rows as even as possible: four cards become 2 + 2, never 3 + 1.
/// </summary>
public sealed class ComparisonCardsPanel : Panel
{
    public const double MinCardWidth = 280;
    public const double MinCardHeight = 150;
    public const double Gap = 12;

    public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register(
        nameof(ViewportHeight), typeof(double), typeof(ComparisonCardsPanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>The visible height the rows share; the panel only grows past it to respect the minimum height.</summary>
    public double ViewportHeight
    {
        get => (double)GetValue(ViewportHeightProperty);
        set => SetValue(ViewportHeightProperty, value);
    }

    public static int ColumnsFor(int cards, double width)
    {
        if (cards <= 1) return 1;
        var fitting = Math.Clamp((int)((width + Gap) / (MinCardWidth + Gap)), 1, cards);
        var rows = (cards + fitting - 1) / fitting;
        return (cards + rows - 1) / rows;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? MinCardWidth : availableSize.Width;
        var height = 0.0;
        foreach (var (card, bounds) in Place(width))
        {
            card.Measure(bounds.Size);
            height = bounds.Bottom;
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (card, bounds) in Place(finalSize.Width))
            card.Arrange(bounds);
        return finalSize;
    }

    private IEnumerable<(UIElement Card, Rect Bounds)> Place(double width)
    {
        var count = InternalChildren.Count;
        if (count == 0) yield break;

        var columns = ColumnsFor(count, width);
        var rows = (count + columns - 1) / columns;
        var rowHeight = Math.Max(MinCardHeight, (ViewportHeight - Gap * (rows - 1)) / rows);
        for (var i = 0; i < count; i++)
        {
            var row = i / columns;
            // A shorter last row shares the full width, so there is no hole in the grid.
            var inRow = Math.Min(columns, count - row * columns);
            var cardWidth = Math.Max(0, (width - Gap * (inRow - 1)) / inRow);
            yield return (InternalChildren[i],
                new Rect(i % columns * (cardWidth + Gap), row * (rowHeight + Gap), cardWidth, rowHeight));
        }
    }
}
