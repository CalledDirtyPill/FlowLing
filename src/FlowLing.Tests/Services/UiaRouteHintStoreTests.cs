using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class UiaRouteHintStoreTests
{
    [Fact]
    public void SaveAndLoad_RoundTripsStableHintsWithoutTransientData()
    {
        var path = TempPath();
        var now = DateTimeOffset.UtcNow;
        var store = new UiaRouteHintStore(path);

        store.Save([Item("app.exe|Window|Document", [2, 4], now)], now);

        var json = File.ReadAllText(path);
        var loaded = Assert.Single(store.Load(now));
        Assert.Equal(new[] { 2, 4 }, loaded.Hint.ChildPath);
        Assert.DoesNotContain("Hwnd", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("WindowTitle", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AutomationId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"Text\":", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("selected text", json, StringComparison.OrdinalIgnoreCase);
        Assert.True(new FileInfo(path).Length <= UiaRouteHintStore.MaxFileBytes);
    }

    [Fact]
    public void Load_DropsExpiredAndInvalidEntries()
    {
        var path = TempPath();
        var now = DateTimeOffset.UtcNow;
        var store = new UiaRouteHintStore(path);
        store.Save(
        [
            Item("expired.exe|Window|Document", [1], now.AddDays(-31)),
            Item("valid.exe|Window|Document", [2], now),
            new PersistedUiaRouteHint(
                new UiaRouteHintData
                {
                    Identity = "bad.exe|Window|Document",
                    Kind = UiaRouteHintKind.StableContainer,
                    ChildPath = [-1]
                },
                2,
                now)
        ], now);

        var loaded = store.Load(now);

        var item = Assert.Single(loaded);
        Assert.StartsWith("valid.exe", item.Hint.Identity);
    }

    [Fact]
    public void Save_CapsEntryCount()
    {
        var path = TempPath();
        var now = DateTimeOffset.UtcNow;
        var store = new UiaRouteHintStore(path);
        var items = Enumerable.Range(0, 300)
            .Select(index => Item($"app{index}.exe|Window|Document", [index % 10], now.AddMinutes(index)))
            .ToArray();

        store.Save(items, now.AddMinutes(300));

        Assert.Equal(UiaRouteHintStore.MaxEntries, store.Load(now.AddMinutes(300)).Count);
        Assert.True(new FileInfo(path).Length <= UiaRouteHintStore.MaxFileBytes);
    }

    [Fact]
    public void Load_CorruptJsonMovesFileAsideAndReturnsEmpty()
    {
        var path = TempPath();
        File.WriteAllText(path, "{ invalid json");
        var store = new UiaRouteHintStore(path);

        var loaded = store.Load(DateTimeOffset.UtcNow);

        Assert.Empty(loaded);
        Assert.False(File.Exists(path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, "uia-route-cache.invalid-*"));
    }

    [Fact]
    public void Load_OversizedFileReturnsEmpty()
    {
        var path = TempPath();
        File.WriteAllBytes(path, new byte[UiaRouteHintStore.MaxFileBytes + 1]);
        var store = new UiaRouteHintStore(path);

        var loaded = store.Load(DateTimeOffset.UtcNow);

        Assert.Empty(loaded);
    }

    private static PersistedUiaRouteHint Item(
        string identity,
        int[] path,
        DateTimeOffset lastSuccess) => new(
        new UiaRouteHintData
        {
            Identity = identity,
            Kind = UiaRouteHintKind.StableContainer,
            Anchor = UiaRouteAnchorData.WindowRoot,
            ChildPath = path
        },
        2,
        lastSuccess);

    private static string TempPath()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FlowLing.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "uia-route-cache.json");
    }
}
