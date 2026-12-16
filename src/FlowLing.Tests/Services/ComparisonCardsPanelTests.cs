using FlowLing.App.Windows;
using Xunit;

namespace FlowLing.Tests.Services;

public class ComparisonCardsPanelTests
{
    [Theory]
    [InlineData(2, 688, 2)]
    [InlineData(2, 500, 1)]
    [InlineData(3, 688, 2)]
    [InlineData(3, 900, 3)]
    [InlineData(4, 688, 2)]
    [InlineData(4, 900, 2)] // three would fit, but 3 + 1 is lopsided
    [InlineData(4, 1200, 4)]
    [InlineData(5, 1200, 3)]
    [InlineData(6, 900, 3)]
    public void Cards_wrap_into_even_rows(int cards, double width, int columns) =>
        Assert.Equal(columns, ComparisonCardsPanel.ColumnsFor(cards, width));
}
