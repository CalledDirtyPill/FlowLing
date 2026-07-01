using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class UiaRouteHintSessionTests
{
    [Fact]
    public void Dispose_FlushesValidatedStableHintsAndNextSessionLoadsThem()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "uia-route-cache.json");
        var now = DateTimeOffset.UtcNow;
        try
        {
            using (var session = new UiaRouteHintSession(
                       new UiaRouteHintCache(),
                       new UiaRouteHintStore(path),
                       TimeSpan.FromHours(1)))
            {
                session.ApplyResponse(10, Response(Leaf([2, 4, 1])), now);
                session.ApplyResponse(10, Response(Leaf([2, 4, 3])), now.AddSeconds(1));
                session.ApplyResponse(10, Response(Leaf([2, 4, 5])), now.AddSeconds(2));
            }

            using var loaded = new UiaRouteHintSession(
                new UiaRouteHintCache(),
                new UiaRouteHintStore(path),
                TimeSpan.FromHours(1),
                now.AddSeconds(3));
            var hint = Assert.Single(loaded.GetHints("app.exe", new IntPtr(99), true));

            Assert.Equal(UiaRouteHintKind.StableContainer, hint.Kind);
            Assert.Equal(new[] { 2, 4 }, hint.ChildPath);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ApplyResponse_RemovesFailedHintAfterFailureThreshold()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "uia-route-cache.json");
        try
        {
            using var session = new UiaRouteHintSession(
                new UiaRouteHintCache(),
                new UiaRouteHintStore(path),
                TimeSpan.FromHours(1));
            session.ApplyResponse(10, Response(Stable([2, 4])));

            var failure = new UiaWorkerResponse { FailedHintIdentity = "app.exe|Window|Document" };
            session.ApplyResponse(10, failure);
            Assert.NotEmpty(session.GetHints("app.exe", new IntPtr(10), true));
            session.ApplyResponse(10, failure);

            Assert.Empty(session.GetHints("app.exe", new IntPtr(10), true));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static UiaWorkerResponse Response(UiaRouteHintData update) => new() { RouteUpdate = update };

    private static UiaRouteHintData Leaf(int[] path) => new()
    {
        Identity = "app.exe|Window|Document",
        Kind = UiaRouteHintKind.BoundedLeafSample,
        Anchor = UiaRouteAnchorData.WindowRoot,
        ChildPath = path
    };

    private static UiaRouteHintData Stable(int[] path) => new()
    {
        Identity = "app.exe|Window|Document",
        Kind = UiaRouteHintKind.StableContainer,
        Anchor = UiaRouteAnchorData.WindowRoot,
        ChildPath = path
    };
}
