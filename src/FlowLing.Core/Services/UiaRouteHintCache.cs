namespace FlowLing.Core.Services;

internal sealed record PersistedUiaRouteHint(
    UiaRouteHintData Hint,
    int ValidationCount,
    DateTimeOffset LastSuccessUtc);

internal sealed class UiaRouteHintCache
{
    private readonly int _capacity;
    private readonly object _sync = new();
    private readonly Dictionary<string, CacheEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public UiaRouteHintCache(int capacity = 256)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    public long PersistentVersion { get; private set; }

    public IReadOnlyList<UiaRouteHintData> GetHints(
        string processName,
        IntPtr hwnd,
        bool useDeepSearch)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return [];

        lock (_sync)
        {
            return _entries.Values
                .Where(entry => MatchesProcess(entry.Hint.Identity, processName))
                .Where(entry => entry.Hint.Kind switch
                {
                    UiaRouteHintKind.FocusedTextPattern or UiaRouteHintKind.ParentTextPattern =>
                        entry.Hwnd == hwnd.ToInt64(),
                    UiaRouteHintKind.BoundedAnchor or UiaRouteHintKind.StableContainer => useDeepSearch,
                    _ => false
                })
                .OrderByDescending(entry => entry.LastSuccessUtc)
                .Select(entry => Clone(entry.Hint))
                .ToArray();
        }
    }

    public void RecordSuccess(
        long hwnd,
        UiaRouteHintData update,
        DateTimeOffset? now = null)
    {
        if (!IsValid(update))
            return;

        var timestamp = now ?? DateTimeOffset.UtcNow;
        lock (_sync)
        {
            if (update.Kind == UiaRouteHintKind.BoundedLeafSample)
                LearnStableContainer(update, timestamp);

            var key = BuildKey(hwnd, update);
            if (_entries.TryGetValue(key, out var existing))
            {
                var changedPersistent = update.Kind == UiaRouteHintKind.StableContainer;
                _entries[key] = existing with
                {
                    Hint = Clone(update),
                    ValidationCount = existing.ValidationCount + 1,
                    FailureCount = 0,
                    LastSuccessUtc = timestamp
                };
                if (changedPersistent)
                    PersistentVersion++;
            }
            else
            {
                _entries[key] = new CacheEntry(
                    Clone(update),
                    IsDirect(update.Kind) ? hwnd : 0,
                    ValidationCount: 1,
                    FailureCount: 0,
                    timestamp);
                if (update.Kind == UiaRouteHintKind.StableContainer)
                    PersistentVersion++;
            }

            EvictOverflow();
        }
    }

    public void RecordFailure(string identity, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(identity))
            return;

        lock (_sync)
        {
            foreach (var key in _entries
                         .Where(pair => pair.Value.Hint.Identity.Equals(identity, StringComparison.OrdinalIgnoreCase))
                         .Select(pair => pair.Key)
                         .ToArray())
            {
                var entry = _entries[key];
                var failures = entry.FailureCount + 1;
                var threshold = entry.Hint.Kind == UiaRouteHintKind.StableContainer ? 2 : 3;
                if (failures >= threshold)
                {
                    _entries.Remove(key);
                    if (entry.Hint.Kind == UiaRouteHintKind.StableContainer)
                        PersistentVersion++;
                }
                else
                {
                    _entries[key] = entry with { FailureCount = failures };
                }
            }
        }
    }

    public IReadOnlyList<PersistedUiaRouteHint> CreatePersistentSnapshot(DateTimeOffset now)
    {
        lock (_sync)
        {
            return _entries.Values
                .Where(entry => entry.Hint.Kind == UiaRouteHintKind.StableContainer)
                .Where(entry => entry.ValidationCount >= 2)
                .OrderByDescending(entry => entry.LastSuccessUtc)
                .Select(entry => new PersistedUiaRouteHint(
                    Clone(entry.Hint),
                    entry.ValidationCount,
                    entry.LastSuccessUtc))
                .ToArray();
        }
    }

    public void ImportPersistent(
        IEnumerable<PersistedUiaRouteHint> hints,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(hints);

        lock (_sync)
        {
            foreach (var item in hints)
            {
                if (item.Hint.Kind != UiaRouteHintKind.StableContainer ||
                    item.ValidationCount < 2 ||
                    !IsValid(item.Hint))
                {
                    continue;
                }

                _entries[BuildKey(0, item.Hint)] = new CacheEntry(
                    Clone(item.Hint),
                    Hwnd: 0,
                    item.ValidationCount,
                    FailureCount: 0,
                    item.LastSuccessUtc);
            }

            EvictOverflow();
        }
    }

    private void LearnStableContainer(UiaRouteHintData sample, DateTimeOffset now)
    {
        var previous = _entries.Values
            .Where(entry => entry.Hint.Kind == UiaRouteHintKind.BoundedLeafSample)
            .Where(entry => entry.Hint.Identity.Equals(sample.Identity, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(entry => entry.LastSuccessUtc)
            .FirstOrDefault();
        if (previous is null || previous.Hint.Anchor != sample.Anchor)
            return;

        var prefix = CommonPrefix(previous.Hint.ChildPath, sample.ChildPath);
        if (prefix.Length == 0)
            return;

        var stable = new UiaRouteHintData
        {
            Identity = sample.Identity,
            Kind = UiaRouteHintKind.StableContainer,
            Anchor = sample.Anchor,
            ChildPath = prefix
        };
        var key = BuildKey(0, stable);
        var validationCount = _entries.TryGetValue(key, out var existing)
            ? existing.ValidationCount + 1
            : 1;
        _entries[key] = new CacheEntry(stable, 0, validationCount, 0, now);
        PersistentVersion++;
    }

    private void EvictOverflow()
    {
        while (_entries.Count > _capacity)
        {
            var oldest = _entries.MinBy(pair => pair.Value.LastSuccessUtc);
            if (oldest.Key is null)
                return;
            _entries.Remove(oldest.Key);
            if (oldest.Value.Hint.Kind == UiaRouteHintKind.StableContainer)
                PersistentVersion++;
        }
    }

    private static int[] CommonPrefix(IReadOnlyList<int> left, IReadOnlyList<int> right)
    {
        var count = Math.Min(left.Count, right.Count);
        var length = 0;
        while (length < count && left[length] == right[length])
            length++;
        if (length == left.Count && length == right.Count)
            length--;
        return length <= 0 ? [] : left.Take(length).ToArray();
    }

    private static string BuildKey(long hwnd, UiaRouteHintData hint)
    {
        return IsDirect(hint.Kind)
            ? $"D|{hwnd:X}|{hint.Identity}|{hint.Kind}"
            : $"R|{hint.Identity}|{hint.Kind}";
    }

    private static bool MatchesProcess(string identity, string processName)
    {
        return identity.StartsWith(processName + "|", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDirect(UiaRouteHintKind kind)
    {
        return kind is UiaRouteHintKind.FocusedTextPattern or UiaRouteHintKind.ParentTextPattern;
    }

    private static bool IsValid(UiaRouteHintData hint)
    {
        if (string.IsNullOrWhiteSpace(hint.Identity))
            return false;
        if (hint.ParentDepth < 0 || hint.ParentDepth > 32)
            return false;
        return hint.ChildPath is { Length: <= 32 } &&
            hint.ChildPath.All(index => index is >= 0 and <= 4096);
    }

    internal static UiaRouteHintData Clone(UiaRouteHintData hint) => new()
    {
        Identity = hint.Identity,
        Kind = hint.Kind,
        Anchor = hint.Anchor,
        ParentDepth = hint.ParentDepth,
        ChildPath = hint.ChildPath.Length == 0 ? [] : (int[])hint.ChildPath.Clone()
    };

    private sealed record CacheEntry(
        UiaRouteHintData Hint,
        long Hwnd,
        int ValidationCount,
        int FailureCount,
        DateTimeOffset LastSuccessUtc);
}
