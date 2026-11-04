using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

/// <summary>Route key normalization, container validation and effectiveness checks for the UIA route cache.</summary>
public class UiaRouteCacheQualityTests
{
    private const string Route = "app.exe|Window|Document";

    [Theory]
    [InlineData("fixed top-1/2 left-1/2 z-[1000] rounded-[1.25rem]", "Chrome", "web:Chrome")]
    [InlineData("markdown prose", "Gecko", "web:Gecko")]
    [InlineData("Chrome_RenderWidgetHostHWND", "Chrome", "web:Chrome")]
    [InlineData("a b", "", "web")]
    [InlineData("Edit", "Win32", "Edit")]
    [InlineData("RichEditD2DPT", "Win32", "RichEditD2DPT")]
    [InlineData("TextBox", "WPF", "TextBox")]
    public void Web_content_classes_collapse_to_the_framework(string className, string frameworkId, string expected)
    {
        Assert.Equal(expected, UiaRouteKey.NormalizeTargetClass(className, frameworkId));
    }

    [Fact]
    public void Different_components_on_a_web_page_share_one_route_key()
    {
        var first = UiaRouteKey.Build("chrome.exe", "Chrome_WidgetWin_1", "fixed top-1/2 animate-modal-content-in", "Chrome", "ControlType.Window");
        var second = UiaRouteKey.Build("chrome.exe", "Chrome_WidgetWin_1", "fixed top-1/2 animate-modal-content-out", "Chrome", "ControlType.Window");

        Assert.Equal("chrome.exe|Chrome_WidgetWin_1|web:Chrome|ControlType.Window", first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Sample_inside_the_container_validates_it()
    {
        var cache = new UiaRouteHintCache();
        var now = DateTimeOffset.UtcNow;
        cache.RecordSuccess(10, Leaf([2, 4, 1, 0]), now);
        cache.RecordSuccess(10, Leaf([2, 4, 3]), now.AddSeconds(1));        // container [2,4]
        cache.RecordSuccess(10, Leaf([2, 4, 1, 7, 2]), now.AddSeconds(2));  // inside → validated

        var item = Assert.Single(cache.CreatePersistentSnapshot(now.AddSeconds(2)));
        Assert.Equal(new[] { 2, 4 }, item.Hint.ChildPath);
        Assert.Equal(2, item.ValidationCount);
    }

    [Fact]
    public void Sample_outside_the_container_shrinks_it_and_restarts_validation()
    {
        // Regression: any new prefix used to increment the count, so a container that kept moving got persisted.
        var cache = new UiaRouteHintCache();
        var now = DateTimeOffset.UtcNow;
        cache.RecordSuccess(10, Leaf([2, 4, 1, 0]), now);
        cache.RecordSuccess(10, Leaf([2, 4, 1, 5]), now.AddSeconds(1));     // container [2,4,1]
        cache.RecordSuccess(10, Leaf([2, 4, 6]), now.AddSeconds(2));        // outside → [2,4], count 1

        Assert.Empty(cache.CreatePersistentSnapshot(now.AddSeconds(2)));
        var stable = Assert.Single(cache.GetHints("app.exe", new IntPtr(10), useDeepSearch: true),
            hint => hint.Kind == UiaRouteHintKind.StableContainer);
        Assert.Equal(new[] { 2, 4 }, stable.ChildPath);
    }

    [Fact]
    public void Root_containers_one_level_deep_are_not_learned()
    {
        var cache = new UiaRouteHintCache();
        cache.RecordSuccess(10, Leaf([17, 0, 3]));
        cache.RecordSuccess(10, Leaf([17, 2]));

        Assert.DoesNotContain(cache.GetHints("app.exe", new IntPtr(10), useDeepSearch: true),
            hint => hint.Kind == UiaRouteHintKind.StableContainer);
    }

    [Fact]
    public void Focused_element_containers_one_level_deep_are_learned()
    {
        var cache = new UiaRouteHintCache();
        cache.RecordSuccess(10, Leaf([3, 0], UiaRouteAnchorData.FocusedElement));
        cache.RecordSuccess(10, Leaf([3, 4], UiaRouteAnchorData.FocusedElement));

        Assert.Contains(cache.GetHints("app.exe", new IntPtr(10), useDeepSearch: true),
            hint => hint.Kind == UiaRouteHintKind.StableContainer);
    }

    [Fact]
    public void Stable_hint_that_does_not_reduce_visited_nodes_is_demoted()
    {
        var cache = LearnedCache();
        cache.RecordSearchCost(Route, usedStableHint: false, 40);
        cache.RecordSearchCost(Route, usedStableHint: false, 42);
        for (var i = 0; i < 3; i++)
            cache.RecordSearchCost(Route, usedStableHint: true, 38);

        Assert.Equal(1, cache.DemotedStableHints);
        Assert.Equal(0, cache.StableContainerCount);
    }

    [Fact]
    public void Stable_hint_that_reduces_visited_nodes_is_kept()
    {
        var cache = LearnedCache();
        cache.RecordSearchCost(Route, usedStableHint: false, 40);
        cache.RecordSearchCost(Route, usedStableHint: false, 42);
        for (var i = 0; i < 5; i++)
            cache.RecordSearchCost(Route, usedStableHint: true, 9);

        Assert.Equal(0, cache.DemotedStableHints);
        Assert.Equal(1, cache.StableContainerCount);
    }

    [Fact]
    public void Store_ignores_files_written_with_the_old_route_key_format()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "uia-route-cache.json");
        Directory.CreateDirectory(directory);
        try
        {
            var now = DateTimeOffset.UtcNow;
            File.WriteAllText(path, $$"""
                {"SchemaVersion":1,"Entries":[{"Hint":{"Identity":"chrome.exe|Chrome_WidgetWin_1|fixed top-1/2|ControlType.Window","Kind":4,"Anchor":0,"ParentDepth":0,"ChildPath":[17]},"ValidationCount":4,"LastSuccessUtc":"{{now:O}}"}]}
                """);

            Assert.Empty(new UiaRouteHintStore(path).Load(now));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Session_summary_counts_how_captures_were_served()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            using var session = new UiaRouteHintSession(
                new UiaRouteHintCache(),
                new UiaRouteHintStore(Path.Combine(directory, "uia-route-cache.json")),
                TimeSpan.FromHours(1));
            session.ApplyResponse(10, new UiaWorkerResponse { Success = true, RouteKey = Route, RouteStatus = "DirectHit", RouteMode = "FocusedTextPattern", VisitedNodeCount = 1 });
            session.ApplyResponse(10, new UiaWorkerResponse { Success = true, RouteKey = Route, RouteStatus = "HintLearned", RouteMode = "BoundedSearchHint", VisitedNodeCount = 40 });
            session.ApplyResponse(10, new UiaWorkerResponse { Success = true, RouteKey = Route, RouteStatus = "StableHintUsed", RouteMode = "StableContainerHint", VisitedNodeCount = 8 });
            session.ApplyResponse(10, new UiaWorkerResponse { Success = false, RouteKey = Route });

            var summary = session.Describe();

            Assert.Contains("captures=4", summary);
            Assert.Contains("directHits=1", summary);
            Assert.Contains("stableHintHits=1 (avg visited 8)", summary);
            Assert.Contains("boundedSearches=1 (avg visited 40)", summary);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static UiaRouteHintCache LearnedCache()
    {
        var cache = new UiaRouteHintCache();
        cache.RecordSuccess(10, Leaf([2, 4, 1]));
        cache.RecordSuccess(10, Leaf([2, 4, 3]));
        Assert.Equal(1, cache.StableContainerCount);
        return cache;
    }

    private static UiaRouteHintData Leaf(int[] path, UiaRouteAnchorData anchor = UiaRouteAnchorData.WindowRoot) => new()
    {
        Identity = Route,
        Kind = UiaRouteHintKind.BoundedLeafSample,
        Anchor = anchor,
        ChildPath = path
    };
}
