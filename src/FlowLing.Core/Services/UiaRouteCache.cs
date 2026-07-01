namespace FlowLing.Core.Services;

internal enum UiaRouteMode
{
    FocusedTextPattern,
    ParentTextPattern,
    BoundedLeafPathSample
}

internal enum UiaRouteAnchor
{
    FocusedElement,
    WindowRoot
}

internal sealed record UiaRouteDescriptor
{
    private UiaRouteDescriptor(UiaRouteMode mode, UiaRouteAnchor anchor, int[] childPath, int parentDepth = 0)
    {
        Mode = mode;
        Anchor = anchor;
        ChildPath = childPath;
        ParentDepth = parentDepth;
    }

    public UiaRouteMode Mode { get; }
    public UiaRouteAnchor Anchor { get; }
    public int[] ChildPath { get; }
    public int ParentDepth { get; }

    public static UiaRouteDescriptor FocusedTextPattern { get; } =
        new(UiaRouteMode.FocusedTextPattern, UiaRouteAnchor.FocusedElement, []);

    public static UiaRouteDescriptor ParentTextPattern { get; } =
        ParentTextPatternAtDepth(1);

    public static UiaRouteDescriptor ParentTextPatternAtDepth(int depth)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(depth, 1);
        return new UiaRouteDescriptor(
            UiaRouteMode.ParentTextPattern,
            UiaRouteAnchor.FocusedElement,
            [],
            depth);
    }

    public static UiaRouteDescriptor BoundedLeafPathSample(UiaRouteAnchor anchor, int[] childPath)
    {
        return new UiaRouteDescriptor(
            UiaRouteMode.BoundedLeafPathSample,
            anchor,
            childPath.Length == 0 ? [] : (int[])childPath.Clone());
    }

    public UiaRouteDescriptor Copy()
    {
        return new UiaRouteDescriptor(
            Mode,
            Anchor,
            ChildPath.Length == 0 ? [] : (int[])ChildPath.Clone(),
            ParentDepth);
    }
}

internal sealed record UiaBoundedSearchHint(UiaRouteAnchor Anchor)
{
    public UiaBoundedSearchHint Copy() => new(Anchor);
}

internal sealed record UiaStableContainerHint(UiaRouteAnchor Anchor, int[] ContainerPath)
{
    public UiaStableContainerHint Copy() =>
        new(Anchor, ContainerPath.Length == 0 ? [] : (int[])ContainerPath.Clone());
}

internal sealed class UiaRouteCache
{
    private const int MaxRoutes = 128;
    private static readonly TimeSpan FailureDisableWindow = TimeSpan.FromSeconds(15);

    private readonly Dictionary<string, UiaRouteEntry> _directRoutes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UiaBoundedSearchHint> _boundedHints = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UiaRouteDescriptor> _lastBoundedSamples = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UiaStableContainerHint> _stableContainerHints = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _insertionOrder = new();

    public UiaRouteHintData? RouteUpdate { get; private set; }
    public string? FailedHintIdentity { get; private set; }

    public static UiaRouteCache FromHints(IEnumerable<UiaRouteHintData> hints)
    {
        var cache = new UiaRouteCache();
        foreach (var hint in hints)
            cache.ImportHint(hint);
        return cache;
    }

    public bool TryGetDirectRoute(string routeKey, out UiaRouteDescriptor route)
    {
        route = UiaRouteDescriptor.FocusedTextPattern;
        if (string.IsNullOrWhiteSpace(routeKey))
            return false;

        if (!_directRoutes.TryGetValue(routeKey, out var entry))
            return false;

        if (DateTimeOffset.UtcNow < entry.DisabledUntil)
            return false;

        route = entry.Route.Copy();
        return true;
    }

    public bool TryGetBoundedHint(string routeKey, out UiaBoundedSearchHint hint)
    {
        hint = new UiaBoundedSearchHint(UiaRouteAnchor.FocusedElement);
        if (string.IsNullOrWhiteSpace(routeKey))
            return false;

        if (!_boundedHints.TryGetValue(routeKey, out var entry))
            return false;

        hint = entry.Copy();
        return true;
    }

    public bool TryGetStableContainerHint(string routeKey, out UiaStableContainerHint hint)
    {
        hint = new UiaStableContainerHint(UiaRouteAnchor.FocusedElement, []);
        if (string.IsNullOrWhiteSpace(routeKey))
            return false;

        if (!_stableContainerHints.TryGetValue(routeKey, out var entry))
            return false;

        hint = entry.Copy();
        return true;
    }

    public void RecordDirectSuccess(string routeKey, UiaRouteDescriptor route)
    {
        if (string.IsNullOrWhiteSpace(routeKey) || !IsDirectRouteMode(route.Mode))
            return;

        EnsureCapacity(routeKey);

        _directRoutes[routeKey] = new UiaRouteEntry(route.Copy(), 0, DateTimeOffset.MinValue);
        RouteUpdate = ToHint(routeKey, route);
    }

    public void RecordBoundedHintSuccess(string routeKey, UiaRouteAnchor anchor)
    {
        if (string.IsNullOrWhiteSpace(routeKey))
            return;

        EnsureCapacity(routeKey);
        _boundedHints[routeKey] = new UiaBoundedSearchHint(anchor);
        RouteUpdate = new UiaRouteHintData
        {
            Identity = routeKey,
            Kind = UiaRouteHintKind.BoundedAnchor,
            Anchor = ToDataAnchor(anchor)
        };
    }

    public void RecordBoundedSample(string routeKey, UiaRouteDescriptor route)
    {
        if (string.IsNullOrWhiteSpace(routeKey) ||
            route.Mode != UiaRouteMode.BoundedLeafPathSample ||
            route.ChildPath.Length == 0)
        {
            return;
        }

        EnsureCapacity(routeKey);

        if (_lastBoundedSamples.TryGetValue(routeKey, out var previous) &&
            previous.Anchor == route.Anchor)
        {
            var commonPrefix = CommonPrefix(previous.ChildPath, route.ChildPath);
            if (commonPrefix.Length > 0)
                _stableContainerHints[routeKey] = new UiaStableContainerHint(route.Anchor, commonPrefix);
        }

        _lastBoundedSamples[routeKey] = route.Copy();
        RouteUpdate = ToHint(routeKey, route);
    }

    private static int[] CommonPrefix(IReadOnlyList<int> left, IReadOnlyList<int> right)
    {
        var length = Math.Min(left.Count, right.Count);
        var commonLength = 0;
        while (commonLength < length && left[commonLength] == right[commonLength])
            commonLength++;

        if (commonLength == left.Count && commonLength == right.Count)
            commonLength--;

        if (commonLength == 0)
            return [];

        var prefix = new int[commonLength];
        for (var i = 0; i < commonLength; i++)
            prefix[i] = left[i];
        return prefix;
    }

    private void EnsureCapacity(string routeKey)
    {
        if (!_directRoutes.ContainsKey(routeKey) &&
            !_boundedHints.ContainsKey(routeKey) &&
            !_lastBoundedSamples.ContainsKey(routeKey) &&
            !_stableContainerHints.ContainsKey(routeKey))
        {
            while (RouteCount >= MaxRoutes && _insertionOrder.TryDequeue(out var oldest))
            {
                _directRoutes.Remove(oldest);
                _boundedHints.Remove(oldest);
                _lastBoundedSamples.Remove(oldest);
                _stableContainerHints.Remove(oldest);
            }

            _insertionOrder.Enqueue(routeKey);
        }
    }

    private int RouteCount =>
        _directRoutes.Keys
            .Concat(_boundedHints.Keys)
            .Concat(_lastBoundedSamples.Keys)
            .Concat(_stableContainerHints.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

    private static bool IsDirectRouteMode(UiaRouteMode mode) =>
        mode is UiaRouteMode.FocusedTextPattern or UiaRouteMode.ParentTextPattern;

    public void RecordDirectFailure(string routeKey)
    {
        if (string.IsNullOrWhiteSpace(routeKey))
            return;

        FailedHintIdentity = routeKey;

        if (!_directRoutes.TryGetValue(routeKey, out var entry))
            return;

        var failures = Math.Min(entry.FailureCount + 1, 8);
        _directRoutes[routeKey] = entry with
        {
            FailureCount = failures,
            DisabledUntil = DateTimeOffset.UtcNow + FailureDisableWindow
        };
    }

    public void RecordHintFailure(string routeKey)
    {
        if (!string.IsNullOrWhiteSpace(routeKey))
            FailedHintIdentity = routeKey;
    }

    private void ImportHint(UiaRouteHintData hint)
    {
        if (string.IsNullOrWhiteSpace(hint.Identity) ||
            hint.ChildPath is null ||
            hint.ChildPath.Length > 32 ||
            hint.ChildPath.Any(index => index is < 0 or > 4096))
        {
            return;
        }

        var anchor = FromDataAnchor(hint.Anchor);
        EnsureCapacity(hint.Identity);
        switch (hint.Kind)
        {
            case UiaRouteHintKind.FocusedTextPattern:
                _directRoutes[hint.Identity] = new UiaRouteEntry(
                    UiaRouteDescriptor.FocusedTextPattern, 0, DateTimeOffset.MinValue);
                break;
            case UiaRouteHintKind.ParentTextPattern when hint.ParentDepth is > 0 and <= 32:
                _directRoutes[hint.Identity] = new UiaRouteEntry(
                    UiaRouteDescriptor.ParentTextPatternAtDepth(hint.ParentDepth),
                    0,
                    DateTimeOffset.MinValue);
                break;
            case UiaRouteHintKind.BoundedAnchor:
                _boundedHints[hint.Identity] = new UiaBoundedSearchHint(anchor);
                break;
            case UiaRouteHintKind.BoundedLeafSample when hint.ChildPath.Length > 0:
                _lastBoundedSamples[hint.Identity] =
                    UiaRouteDescriptor.BoundedLeafPathSample(anchor, hint.ChildPath);
                break;
            case UiaRouteHintKind.StableContainer when hint.ChildPath.Length > 0:
                _stableContainerHints[hint.Identity] =
                    new UiaStableContainerHint(anchor, (int[])hint.ChildPath.Clone());
                break;
            default:
                return;
        }

    }

    private static UiaRouteHintData ToHint(string identity, UiaRouteDescriptor route) => new()
    {
        Identity = identity,
        Kind = route.Mode switch
        {
            UiaRouteMode.FocusedTextPattern => UiaRouteHintKind.FocusedTextPattern,
            UiaRouteMode.ParentTextPattern => UiaRouteHintKind.ParentTextPattern,
            _ => UiaRouteHintKind.BoundedLeafSample
        },
        Anchor = ToDataAnchor(route.Anchor),
        ParentDepth = route.ParentDepth,
        ChildPath = route.ChildPath.Length == 0 ? [] : (int[])route.ChildPath.Clone()
    };

    private static UiaRouteAnchor FromDataAnchor(UiaRouteAnchorData anchor) =>
        anchor == UiaRouteAnchorData.WindowRoot
            ? UiaRouteAnchor.WindowRoot
            : UiaRouteAnchor.FocusedElement;

    private static UiaRouteAnchorData ToDataAnchor(UiaRouteAnchor anchor) =>
        anchor == UiaRouteAnchor.WindowRoot
            ? UiaRouteAnchorData.WindowRoot
            : UiaRouteAnchorData.FocusedElement;

    private sealed record UiaRouteEntry(
        UiaRouteDescriptor Route,
        int FailureCount,
        DateTimeOffset DisabledUntil);
}
