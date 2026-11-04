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

    /// <summary>
    /// Keeps the stable container as the common ancestor of the selections seen for a route:
    /// a sample inside the current container validates it; a sample outside shrinks it to the shared ancestor
    /// and starts counting again; without a container, the first one comes from the last two samples.
    /// Validation used to count any new prefix (the key holds one container per route), so containers that kept
    /// changing were "validated" and persisted.
    /// </summary>
    private void LearnStableContainer(UiaRouteHintData sample, DateTimeOffset now)
    {
        var stableKey = BuildKey(0, new UiaRouteHintData { Identity = sample.Identity, Kind = UiaRouteHintKind.StableContainer });
        int[] container;
        int validationCount;

        if (_entries.TryGetValue(stableKey, out var existing) && existing.Hint.Anchor == sample.Anchor)
        {
            if (sample.ChildPath.AsSpan().StartsWith(existing.Hint.ChildPath))
            {
                _entries[stableKey] = existing with
                {
                    ValidationCount = existing.ValidationCount + 1,
                    LastSuccessUtc = now
                };
                PersistentVersion++;
                return;
            }

            container = CommonPrefix(existing.Hint.ChildPath, sample.ChildPath);
            validationCount = 1;
        }
        else
        {
            var previous = _entries.Values
                .Where(entry => entry.Hint.Kind == UiaRouteHintKind.BoundedLeafSample)
                .Where(entry => entry.Hint.Identity.Equals(sample.Identity, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry => entry.LastSuccessUtc)
                .FirstOrDefault();
            if (previous is null || previous.Hint.Anchor != sample.Anchor)
                return;

            container = CommonPrefix(previous.Hint.ChildPath, sample.ChildPath);
            validationCount = 1;
        }

        if (container.Length < MinimumStableDepth(sample.Anchor))
            return;

        var stable = new UiaRouteHintData
        {
            Identity = sample.Identity,
            Kind = UiaRouteHintKind.StableContainer,
            Anchor = sample.Anchor,
            ChildPath = container
        };
        _entries[stableKey] = new CacheEntry(stable, 0, validationCount, 0, now);
        PersistentVersion++;
    }

    /// <summary>
    /// A container one level below the window root (e.g. "root's 17th child") barely narrows the search, so
    /// root-anchored containers need at least two levels; one level below the focused element is already specific.
    /// </summary>
    internal static int MinimumStableDepth(UiaRouteAnchorData anchor) =>
        anchor == UiaRouteAnchorData.WindowRoot ? 2 : 1;

    // ── Effectiveness: a stable container must actually reduce the nodes a bounded search visits ──────────

    private const int MinimumHintedSamples = 3;
    private const int MinimumBaselineSamples = 2;
    private const double RequiredVisitedRatio = 0.8;
    private const int MaxCostSamples = 20;

    private readonly Dictionary<string, SearchCost> _costs = new(StringComparer.OrdinalIgnoreCase);

    public int DemotedStableHints { get; private set; }

    /// <summary>
    /// Records how many nodes a successful bounded search visited, with or without a stable container hint.
    /// Once enough samples exist, a hint that does not cut the visited nodes by at least 20% is dropped.
    /// </summary>
    public void RecordSearchCost(string identity, bool usedStableHint, int visitedNodes)
    {
        if (string.IsNullOrWhiteSpace(identity) || visitedNodes <= 0)
            return;

        lock (_sync)
        {
            var cost = _costs.TryGetValue(identity, out var existing) ? existing : new SearchCost();
            cost = usedStableHint
                ? cost with { Hinted = cost.Hinted.Add(visitedNodes) }
                : cost with { Baseline = cost.Baseline.Add(visitedNodes) };
            _costs[identity] = cost;

            if (cost.Hinted.Count < MinimumHintedSamples || cost.Baseline.Count < MinimumBaselineSamples)
                return;
            if (cost.Hinted.Average <= cost.Baseline.Average * RequiredVisitedRatio)
                return;

            var removed = _entries
                .Where(pair => pair.Value.Hint.Kind == UiaRouteHintKind.StableContainer &&
                               pair.Value.Hint.Identity.Equals(identity, StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Key)
                .ToArray();
            foreach (var key in removed)
                _entries.Remove(key);

            _costs[identity] = cost with { Hinted = default };
            if (removed.Length > 0)
            {
                DemotedStableHints++;
                PersistentVersion++;
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_sync)
                return _entries.Count;
        }
    }

    public int StableContainerCount
    {
        get
        {
            lock (_sync)
                return _entries.Values.Count(entry => entry.Hint.Kind == UiaRouteHintKind.StableContainer);
        }
    }

    private readonly record struct RunningAverage(int Count, double Sum)
    {
        public double Average => Count == 0 ? 0 : Sum / Count;

        /// <summary>Keeps roughly the last <see cref="MaxCostSamples"/> samples by halving old weight.</summary>
        public RunningAverage Add(int value) => Count >= MaxCostSamples
            ? new RunningAverage(Count / 2 + 1, Sum / 2 + value)
            : new RunningAverage(Count + 1, Sum + value);
    }

    private sealed record SearchCost
    {
        public RunningAverage Hinted { get; init; }
        public RunningAverage Baseline { get; init; }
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
