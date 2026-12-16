using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class TranslationTokenBudgetTests
{
    [Fact]
    public void Calculate_ShortText_UsesSafeMinimum()
    {
        Assert.Equal(128, TranslationTokenBudget.Calculate("hello"));
    }

    [Fact]
    public void Calculate_LongText_GrowsWithTheText()
    {
        Assert.InRange(TranslationTokenBudget.Calculate(new string('a', 3000)), 1500, 2000);
        Assert.True(TranslationTokenBudget.Calculate(new string('中', 20000)) > 40000);
    }

    [Fact]
    public void Calculate_CjkText_ProvidesExpansionRoom()
    {
        var budget = TranslationTokenBudget.Calculate(new string('中', 100));

        Assert.True(budget >= 200);
    }
}
