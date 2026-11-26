using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FlowLing.Core.Services;

namespace FlowLing.App.Windows;

/// <summary>
/// Shades character ranges of a plain <see cref="TextBox"/> (which cannot style parts of its text): one
/// rounded rectangle per line of each range, computed from the box's own character geometry so wrapping,
/// scrolling and resizing stay correct. Drawn as a translucent wash over the text.
/// </summary>
internal sealed class TextRangeHighlightAdorner : Adorner
{
    private static readonly Brush ShadeBrush = CreateShadeBrush();
    private readonly TextBox _textBox;
    private IReadOnlyList<SourceSyncRange> _ranges = [];

    public TextRangeHighlightAdorner(TextBox textBox) : base(textBox)
    {
        _textBox = textBox;
        IsHitTestVisible = false;
        textBox.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => InvalidateVisual()));
        textBox.SizeChanged += (_, _) => InvalidateVisual();
    }

    public bool HasRanges => _ranges.Count > 0;

    public void SetRanges(IReadOnlyList<SourceSyncRange> ranges)
    {
        _ranges = ranges;
        InvalidateVisual();
    }

    public void Clear() => SetRanges([]);

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (_ranges.Count == 0)
            return;

        var text = _textBox.Text;
        var padding = _textBox.Padding;
        var border = _textBox.BorderThickness;
        var viewport = new Rect(
            border.Left + padding.Left - 2,
            border.Top,
            Math.Max(0, _textBox.ActualWidth - border.Left - border.Right - padding.Left - padding.Right + 4),
            Math.Max(0, _textBox.ActualHeight - border.Top - border.Bottom));
        drawingContext.PushClip(new RectangleGeometry(viewport));

        foreach (var range in _ranges)
        {
            var end = Math.Min(range.Start + range.Length, text.Length);
            Rect? line = null;
            for (var i = Math.Max(0, range.Start); i < end; i++)
            {
                if (text[i] is '\r' or '\n')
                    continue;

                var leading = _textBox.GetRectFromCharacterIndex(i);
                var trailing = _textBox.GetRectFromCharacterIndex(i, trailingEdge: true);
                if (leading.IsEmpty || trailing.IsEmpty)
                    continue;

                var glyph = new Rect(leading.TopLeft, new Point(trailing.Right, leading.Bottom));
                if (line is { } current && Math.Abs(current.Top - glyph.Top) < 0.5)
                {
                    current.Union(glyph);
                    line = current;
                }
                else
                {
                    DrawLine(drawingContext, line);
                    line = glyph;
                }
            }

            DrawLine(drawingContext, line);
        }

        drawingContext.Pop();
    }

    private static void DrawLine(DrawingContext drawingContext, Rect? line)
    {
        if (line is not { } rect || rect.Width <= 0)
            return;
        rect.Inflate(1.5, 0.5);
        drawingContext.DrawRoundedRectangle(ShadeBrush, null, rect, 3, 3);
    }

    private static Brush CreateShadeBrush()
    {
        var brush = new SolidColorBrush(Color.FromArgb(0x2A, 0x76, 0x76, 0x80));
        brush.Freeze();
        return brush;
    }
}
