using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class TranslationCacheKeyTests
{
    [Fact]
    public void Build_DifferentModels_ReturnsDifferentKeys()
    {
        var first = TranslationCacheKey.Build(
            "hello", "Chinese", "openai", "gpt-4o-mini", "flowling", "v1");
        var second = TranslationCacheKey.Build(
            "hello", "Chinese", "openai", "gpt-4.1-mini", "flowling", "v1");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Build_DifferentProtocolVersions_ReturnsDifferentKeys()
    {
        var first = TranslationCacheKey.Build(
            "hello", "Chinese", "openai", "gpt-4o-mini", "flowling", "v1");
        var second = TranslationCacheKey.Build(
            "hello", "Chinese", "openai", "gpt-4o-mini", "flowling", "v2");

        Assert.NotEqual(first, second);
    }
}
