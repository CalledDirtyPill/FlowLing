using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class UiaRouteHintCacheTests
{
    [Fact]
    public void DirectHints_AreScopedToHwndAndFastRequests()
    {
        var cache = new UiaRouteHintCache();
        cache.RecordSuccess(10, Direct("app.exe|Window|Edit"));

        Assert.Single(cache.GetHints("app.exe", new IntPtr(10), useDeepSearch: false));
        Assert.Empty(cache.GetHints("app.exe", new IntPtr(11), useDeepSearch: false));
        Assert.Empty(cache.GetHints("other.exe", new IntPtr(10), useDeepSearch: false));
    }

    [Fact]
    public void TwoBoundedSamples_LearnStableContainer()
    {
        var cache = new UiaRouteHintCache();
        cache.RecordSuccess(10, Leaf("app.exe|Window|Document", [2, 4, 1]));
        cache.RecordSuccess(10, Leaf("app.exe|Window|Document", [2, 4, 3]));

        var hints = cache.GetHints("app.exe", new IntPtr(10), useDeepSearch: true);
        var stable = Assert.Single(hints, hint => hint.Kind == UiaRouteHintKind.StableContainer);

        Assert.Equal(new[] { 2, 4 }, stable.ChildPath);
    }

    [Fact]
    public void RepeatedBoundedSamples_ValidateLearnedStableContainerForPersistence()
    {
        var cache = new UiaRouteHintCache();
        var now = DateTimeOffset.UtcNow;
        cache.RecordSuccess(10, Leaf("app.exe|Window|Document", [2, 4, 1]), now);
        cache.RecordSuccess(10, Leaf("app.exe|Window|Document", [2, 4, 3]), now.AddSeconds(1));
        cache.RecordSuccess(10, Leaf("app.exe|Window|Document", [2, 4, 5]), now.AddSeconds(2));

        var item = Assert.Single(cache.CreatePersistentSnapshot(now.AddSeconds(2)));

        Assert.Equal(2, item.ValidationCount);
        Assert.Equal(new[] { 2, 4 }, item.Hint.ChildPath);
    }

    [Fact]
    public void PersistentSnapshot_OnlyIncludesTwiceValidatedStableHints()
    {
        var cache = new UiaRouteHintCache();
        var now = DateTimeOffset.UtcNow;
        cache.RecordSuccess(10, Direct("app.exe|Window|Edit"), now);
        cache.RecordSuccess(10, Stable("app.exe|Window|Document", [2, 4]), now);

        Assert.Empty(cache.CreatePersistentSnapshot(now));

        cache.RecordSuccess(10, Stable("app.exe|Window|Document", [2, 4]), now.AddSeconds(1));
        var item = Assert.Single(cache.CreatePersistentSnapshot(now.AddSeconds(1)));

        Assert.Equal(2, item.ValidationCount);
        Assert.Equal(UiaRouteHintKind.StableContainer, item.Hint.Kind);
    }

    [Fact]
    public void StableHint_IsRemovedAfterTwoFailures()
    {
        var cache = new UiaRouteHintCache();
        cache.RecordSuccess(10, Stable("app.exe|Window|Document", [2, 4]));

        cache.RecordFailure("app.exe|Window|Document");
        Assert.NotEmpty(cache.GetHints("app.exe", new IntPtr(10), true));

        cache.RecordFailure("app.exe|Window|Document");
        Assert.Empty(cache.GetHints("app.exe", new IntPtr(10), true));
    }

    [Fact]
    public void Capacity_EvictsLeastRecentlySuccessfulEntry()
    {
        var cache = new UiaRouteHintCache(capacity: 2);
        var now = DateTimeOffset.UtcNow;
        cache.RecordSuccess(1, Stable("one.exe|Window|Document", [1]), now);
        cache.RecordSuccess(2, Stable("two.exe|Window|Document", [2]), now.AddSeconds(1));
        cache.RecordSuccess(3, Stable("three.exe|Window|Document", [3]), now.AddSeconds(2));

        Assert.Empty(cache.GetHints("one.exe", new IntPtr(1), true));
        Assert.NotEmpty(cache.GetHints("two.exe", new IntPtr(2), true));
        Assert.NotEmpty(cache.GetHints("three.exe", new IntPtr(3), true));
    }

    [Fact]
    public void ReturnedPaths_AreDefensiveCopies()
    {
        var cache = new UiaRouteHintCache();
        cache.RecordSuccess(10, Stable("app.exe|Window|Document", [2, 4]));

        var first = Assert.Single(cache.GetHints("app.exe", new IntPtr(10), true));
        first.ChildPath[0] = 99;
        var second = Assert.Single(cache.GetHints("app.exe", new IntPtr(10), true));

        Assert.Equal(new[] { 2, 4 }, second.ChildPath);
    }

    private static UiaRouteHintData Direct(string identity) => new()
    {
        Identity = identity,
        Kind = UiaRouteHintKind.FocusedTextPattern
    };

    private static UiaRouteHintData Leaf(string identity, int[] path) => new()
    {
        Identity = identity,
        Kind = UiaRouteHintKind.BoundedLeafSample,
        Anchor = UiaRouteAnchorData.WindowRoot,
        ChildPath = path
    };

    private static UiaRouteHintData Stable(string identity, int[] path) => new()
    {
        Identity = identity,
        Kind = UiaRouteHintKind.StableContainer,
        Anchor = UiaRouteAnchorData.WindowRoot,
        ChildPath = path
    };
}
