using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class RecentTranslationCacheTests
{
    [Fact]
    public void DisabledCache_ClearsAndDoesNotReadOrWrite()
    {
        var cache = new RecentTranslationCache(2);
        cache.Add("first", "一");

        cache.Enabled = false;
        cache.Add("second", "二");

        Assert.Equal(0, cache.Count);
        Assert.False(cache.TryGet("first", out _));
        Assert.False(cache.TryGet("second", out _));
    }

    [Fact]
    public void ReEnabledCache_StartsEmptyAndAcceptsNewEntries()
    {
        var cache = new RecentTranslationCache(2);
        cache.Add("first", "一");
        cache.Enabled = false;
        cache.Enabled = true;

        cache.Add("second", "二");

        Assert.False(cache.TryGet("first", out _));
        Assert.True(cache.TryGet("second", out var value));
        Assert.Equal("二", value);
    }

    [Fact]
    public void Remove_DeletesOnlyRequestedEntry()
    {
        var cache = new RecentTranslationCache(2);
        cache.Add("first", "一");
        cache.Add("second", "二");

        cache.Remove("first");

        Assert.False(cache.TryGet("first", out _));
        Assert.True(cache.TryGet("second", out _));
    }

    [Fact]
    public void Capacity_EvictsLeastRecentlyUsedEntry()
    {
        var cache = new RecentTranslationCache(2);
        cache.Add("first", "一");
        cache.Add("second", "二");
        cache.TryGet("first", out _);

        cache.Add("third", "三");

        Assert.True(cache.TryGet("first", out _));
        Assert.False(cache.TryGet("second", out _));
        Assert.True(cache.TryGet("third", out _));
    }
}
