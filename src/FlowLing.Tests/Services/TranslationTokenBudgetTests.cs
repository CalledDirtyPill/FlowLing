using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class TranslationTokenBudgetTests
{
    [Fact]
    public void Calculate_ShortQuickText_UsesSafeMinimum()
    {
        Assert.Equal(128, TranslationTokenBudget.Calculate("hello", TranslationMode.Quick));
    }

    [Fact]
    public void Calculate_LongQuickText_DoesNotExceedQuickLimit()
    {
        var budget = TranslationTokenBudget.Calculate(new string('a', 10000), TranslationMode.Quick);

        Assert.Equal(512, budget);
    }

    [Fact]
    public void Calculate_LongMainPanelText_AllowsMoreThanQuick()
    {
        var text = new string('a', 3000);

        Assert.True(
            TranslationTokenBudget.Calculate(text, TranslationMode.MainPanel) >
            TranslationTokenBudget.Calculate(text, TranslationMode.Quick));
    }

    [Fact]
    public void Calculate_CjkText_ProvidesExpansionRoom()
    {
        var budget = TranslationTokenBudget.Calculate(new string('中', 100), TranslationMode.Quick);

        Assert.True(budget >= 200);
    }
}
