using System.Windows;
using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class UiaSelectionBoundsFilterTests
{
    [Fact]
    public void Accepts_selection_when_any_range_intersects_foreground_window()
    {
        var windowBounds = new Rect(100, 100, 800, 600);
        var selectionBounds = new[]
        {
            new Rect(200, 220, 120, 20),
            new Rect(2500, 220, 120, 20)
        };

        Assert.True(UiaSelectionBoundsFilter.HasVisibleSelectionInWindow(selectionBounds, windowBounds));
    }

    [Fact]
    public void Rejects_selection_when_all_ranges_are_outside_foreground_window()
    {
        var windowBounds = new Rect(100, 100, 800, 600);
        var selectionBounds = new[]
        {
            new Rect(-1800, 220, 120, 20),
            new Rect(2500, 220, 120, 20)
        };

        Assert.False(UiaSelectionBoundsFilter.HasVisibleSelectionInWindow(selectionBounds, windowBounds));
    }

    [Fact]
    public void Rejects_selection_when_range_has_no_visible_bounds()
    {
        var windowBounds = new Rect(100, 100, 800, 600);

        Assert.False(UiaSelectionBoundsFilter.HasVisibleSelectionInWindow(Array.Empty<Rect>(), windowBounds));
        Assert.False(UiaSelectionBoundsFilter.HasVisibleSelectionInWindow([Rect.Empty], windowBounds));
        Assert.False(UiaSelectionBoundsFilter.HasVisibleSelectionInWindow([new Rect(200, 220, 0, 20)], windowBounds));
    }
}
