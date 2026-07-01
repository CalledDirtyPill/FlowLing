using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class UiaRouteCacheTests
{
    [Fact]
    public void FromHints_ImportsValidStableAndDirectHints()
    {
        var cache = UiaRouteCache.FromHints(
        [
            new UiaRouteHintData
            {
                Identity = "app.exe|Window|Edit",
                Kind = UiaRouteHintKind.ParentTextPattern,
                ParentDepth = 2
            },
            new UiaRouteHintData
            {
                Identity = "app.exe|Window|Document",
                Kind = UiaRouteHintKind.StableContainer,
                Anchor = UiaRouteAnchorData.WindowRoot,
                ChildPath = [2, 4]
            }
        ]);

        Assert.True(cache.TryGetDirectRoute("app.exe|Window|Edit", out var direct));
        Assert.Equal(2, direct.ParentDepth);
        Assert.True(cache.TryGetStableContainerHint("app.exe|Window|Document", out var stable));
        Assert.Equal(new[] { 2, 4 }, stable.ContainerPath);
    }

    [Fact]
    public void FromHints_IgnoresInvalidHints()
    {
        var cache = UiaRouteCache.FromHints(
        [
            new UiaRouteHintData { Identity = "", Kind = UiaRouteHintKind.FocusedTextPattern },
            new UiaRouteHintData
            {
                Identity = "app.exe|Window|Edit",
                Kind = UiaRouteHintKind.ParentTextPattern,
                ParentDepth = 0
            },
            new UiaRouteHintData
            {
                Identity = "app.exe|Window|Document",
                Kind = UiaRouteHintKind.StableContainer,
                ChildPath = [-1]
            }
        ]);

        Assert.False(cache.TryGetDirectRoute("app.exe|Window|Edit", out _));
        Assert.False(cache.TryGetStableContainerHint("app.exe|Window|Document", out _));
    }

    [Fact]
    public void RecordSuccess_ExposesSerializableRouteUpdate()
    {
        var cache = new UiaRouteCache();

        cache.RecordDirectSuccess(
            "app.exe|Window|Edit",
            UiaRouteDescriptor.ParentTextPatternAtDepth(3));

        Assert.NotNull(cache.RouteUpdate);
        Assert.Equal("app.exe|Window|Edit", cache.RouteUpdate.Identity);
        Assert.Equal(UiaRouteHintKind.ParentTextPattern, cache.RouteUpdate.Kind);
        Assert.Equal(3, cache.RouteUpdate.ParentDepth);
    }

    [Fact]
    public void RecordFailure_ExposesFailedHintIdentity()
    {
        var cache = UiaRouteCache.FromHints(
        [
            new UiaRouteHintData
            {
                Identity = "app.exe|Window|Edit",
                Kind = UiaRouteHintKind.FocusedTextPattern
            }
        ]);

        cache.RecordHintFailure("app.exe|Window|Edit");

        Assert.Equal("app.exe|Window|Edit", cache.FailedHintIdentity);
    }

    [Fact]
    public void TryGet_ReturnsRecordedSuccessfulRoute()
    {
        var cache = new UiaRouteCache();

        cache.RecordDirectSuccess("chrome.exe|Chrome_WidgetWin_1|Pane", UiaRouteDescriptor.FocusedTextPattern);

        Assert.True(cache.TryGetDirectRoute("chrome.exe|Chrome_WidgetWin_1|Pane", out var route));
        Assert.Equal(UiaRouteMode.FocusedTextPattern, route.Mode);
    }

    [Fact]
    public void ParentRoute_PreservesExactDepthAcrossCacheCopy()
    {
        var cache = new UiaRouteCache();

        cache.RecordDirectSuccess(
            "app.exe|Window|Edit",
            UiaRouteDescriptor.ParentTextPatternAtDepth(2));

        Assert.True(cache.TryGetDirectRoute("app.exe|Window|Edit", out var route));
        Assert.Equal(UiaRouteMode.ParentTextPattern, route.Mode);
        Assert.Equal(2, route.ParentDepth);
    }

    [Fact]
    public void RecordFailure_DisablesOnlyExistingRoute()
    {
        var cache = new UiaRouteCache();

        cache.RecordDirectSuccess("app.exe|Window|Edit", UiaRouteDescriptor.ParentTextPattern);
        cache.RecordDirectFailure("app.exe|Window|Edit");

        Assert.False(cache.TryGetDirectRoute("app.exe|Window|Edit", out _));
        Assert.False(cache.TryGetDirectRoute("other.exe|Window|Edit", out _));
    }

    [Fact]
    public void RecordFailure_DoesNotCreateFailureRoute()
    {
        var cache = new UiaRouteCache();

        cache.RecordDirectFailure("app.exe|Window|Edit");

        Assert.False(cache.TryGetDirectRoute("app.exe|Window|Edit", out _));
    }

    [Fact]
    public void DirectRoute_DoesNotStoreBoundedLeafPathSamples()
    {
        var cache = new UiaRouteCache();

        cache.RecordDirectSuccess(
            "app.exe|Window|Document",
            UiaRouteDescriptor.BoundedLeafPathSample(UiaRouteAnchor.FocusedElement, [2, 0, 5]));

        Assert.False(cache.TryGetDirectRoute("app.exe|Window|Document", out _));
    }

    [Fact]
    public void BoundedSample_ReturnsStableContainerPathCopy()
    {
        var cache = new UiaRouteCache();

        cache.RecordBoundedSample(
            "app.exe|Window|Document",
            UiaRouteDescriptor.BoundedLeafPathSample(UiaRouteAnchor.FocusedElement, [2, 0, 5]));
        cache.RecordBoundedSample(
            "app.exe|Window|Document",
            UiaRouteDescriptor.BoundedLeafPathSample(UiaRouteAnchor.FocusedElement, [2, 0, 6]));

        Assert.True(cache.TryGetStableContainerHint("app.exe|Window|Document", out var hint));
        Assert.Equal(new[] { 2, 0 }, hint.ContainerPath);

        hint.ContainerPath[0] = 99;

        Assert.True(cache.TryGetStableContainerHint("app.exe|Window|Document", out var secondRead));
        Assert.Equal(new[] { 2, 0 }, secondRead.ContainerPath);
    }

    [Fact]
    public void BoundedHint_IsIndependentFromDirectRouteFailure()
    {
        var cache = new UiaRouteCache();

        cache.RecordDirectSuccess("app.exe|Window|Document", UiaRouteDescriptor.ParentTextPattern);
        cache.RecordBoundedHintSuccess("app.exe|Window|Document", UiaRouteAnchor.WindowRoot);
        cache.RecordDirectFailure("app.exe|Window|Document");

        Assert.False(cache.TryGetDirectRoute("app.exe|Window|Document", out _));
        Assert.True(cache.TryGetBoundedHint("app.exe|Window|Document", out var hint));
        Assert.Equal(UiaRouteAnchor.WindowRoot, hint.Anchor);
    }

    [Fact]
    public void BoundedSamples_LearnStableContainerFromCommonAncestorPath()
    {
        var cache = new UiaRouteCache();

        cache.RecordBoundedSample(
            "app.exe|Window|Document",
            UiaRouteDescriptor.BoundedLeafPathSample(UiaRouteAnchor.WindowRoot, [2, 4, 1, 0]));
        cache.RecordBoundedSample(
            "app.exe|Window|Document",
            UiaRouteDescriptor.BoundedLeafPathSample(UiaRouteAnchor.WindowRoot, [2, 4, 3, 6]));

        Assert.True(cache.TryGetStableContainerHint("app.exe|Window|Document", out var hint));
        Assert.Equal(UiaRouteAnchor.WindowRoot, hint.Anchor);
        Assert.Equal(new[] { 2, 4 }, hint.ContainerPath);

        hint.ContainerPath[0] = 99;

        Assert.True(cache.TryGetStableContainerHint("app.exe|Window|Document", out var secondRead));
        Assert.Equal(new[] { 2, 4 }, secondRead.ContainerPath);
    }

    [Fact]
    public void BoundedSamples_DoNotLearnStableContainerAcrossDifferentAnchors()
    {
        var cache = new UiaRouteCache();

        cache.RecordBoundedSample(
            "app.exe|Window|Document",
            UiaRouteDescriptor.BoundedLeafPathSample(UiaRouteAnchor.FocusedElement, [2, 4, 1]));
        cache.RecordBoundedSample(
            "app.exe|Window|Document",
            UiaRouteDescriptor.BoundedLeafPathSample(UiaRouteAnchor.WindowRoot, [2, 4, 3]));

        Assert.False(cache.TryGetStableContainerHint("app.exe|Window|Document", out _));
    }

    [Fact]
    public void BoundedSamples_LearnParentContainerWhenSameLeafPathRepeats()
    {
        var cache = new UiaRouteCache();

        cache.RecordBoundedSample(
            "app.exe|Window|Document",
            UiaRouteDescriptor.BoundedLeafPathSample(UiaRouteAnchor.FocusedElement, [3, 2, 8]));
        cache.RecordBoundedSample(
            "app.exe|Window|Document",
            UiaRouteDescriptor.BoundedLeafPathSample(UiaRouteAnchor.FocusedElement, [3, 2, 8]));

        Assert.True(cache.TryGetStableContainerHint("app.exe|Window|Document", out var hint));
        Assert.Equal(new[] { 3, 2 }, hint.ContainerPath);
    }
}
