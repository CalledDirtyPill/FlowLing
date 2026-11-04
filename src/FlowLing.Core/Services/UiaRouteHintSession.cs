using System.IO;

namespace FlowLing.Core.Services;

internal sealed class UiaRouteHintSession : IDisposable
{
    private readonly UiaRouteHintCache _cache;
    private readonly UiaRouteHintStore _store;
    private readonly TimeSpan _flushDelay;
    private readonly object _sync = new();
    private System.Threading.Timer? _flushTimer;
    private long _savedVersion;
    private bool _disposed;

    public UiaRouteHintSession(
        UiaRouteHintCache cache,
        UiaRouteHintStore store,
        TimeSpan? flushDelay = null,
        DateTimeOffset? now = null)
    {
        _cache = cache;
        _store = store;
        _flushDelay = flushDelay ?? TimeSpan.FromSeconds(2);
        var timestamp = now ?? DateTimeOffset.UtcNow;
        _cache.ImportPersistent(_store.Load(timestamp), timestamp);
        _savedVersion = _cache.PersistentVersion;
    }

    public static UiaRouteHintSession CreateDefault()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var path = Path.Combine(appData, "FlowLing", "uia-route-cache.json");
        return new UiaRouteHintSession(new UiaRouteHintCache(), new UiaRouteHintStore(path));
    }

    public IReadOnlyList<UiaRouteHintData> GetHints(
        string processName,
        IntPtr hwnd,
        bool useDeepSearch) =>
        _cache.GetHints(processName, hwnd, useDeepSearch);

    public void ApplyResponse(
        long hwnd,
        UiaWorkerResponse response,
        DateTimeOffset? now = null)
    {
        if (_disposed)
            return;

        var timestamp = now ?? DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(response.FailedHintIdentity))
            _cache.RecordFailure(response.FailedHintIdentity, timestamp);
        if (response.RouteUpdate is not null)
            _cache.RecordSuccess(hwnd, response.RouteUpdate, timestamp);

        var usedStableHint = response.RouteMode == StableContainerMode;
        if (response.Success && (usedStableHint || response.RouteMode == BoundedSearchMode))
            _cache.RecordSearchCost(response.RouteKey, usedStableHint, response.VisitedNodeCount);
        _statistics.Record(response);

        if (_cache.PersistentVersion != _savedVersion)
            ScheduleFlush();
    }

    private const string StableContainerMode = "StableContainerHint";
    private const string BoundedSearchMode = "BoundedSearchHint";

    private readonly RouteStatistics _statistics = new();

    /// <summary>One-line summary for the capture diagnostics report.</summary>
    public string Describe() => _statistics.Describe(_cache);

    /// <summary>Counts how captures were served in this session, to judge whether the cache helps.</summary>
    private sealed class RouteStatistics
    {
        private readonly object _sync = new();
        private int _captures;
        private int _directHits;
        private int _stableHintHits;
        private int _boundedSearches;
        private long _stableHintVisited;
        private long _boundedVisited;

        public void Record(UiaWorkerResponse response)
        {
            lock (_sync)
            {
                _captures++;
                if (!response.Success)
                    return;

                if (response.RouteStatus == "DirectHit")
                {
                    _directHits++;
                }
                else if (response.RouteMode == StableContainerMode)
                {
                    _stableHintHits++;
                    _stableHintVisited += response.VisitedNodeCount;
                }
                else if (response.RouteMode == BoundedSearchMode)
                {
                    _boundedSearches++;
                    _boundedVisited += response.VisitedNodeCount;
                }
            }
        }

        public string Describe(UiaRouteHintCache cache)
        {
            lock (_sync)
            {
                static string Average(long visited, int count) => count == 0 ? "-" : (visited / (double)count).ToString("0.#");
                return $"captures={_captures} directHits={_directHits} " +
                       $"stableHintHits={_stableHintHits} (avg visited {Average(_stableHintVisited, _stableHintHits)}) " +
                       $"boundedSearches={_boundedSearches} (avg visited {Average(_boundedVisited, _boundedSearches)}) " +
                       $"entries={cache.Count} stableContainers={cache.StableContainerCount} demoted={cache.DemotedStableHints}";
            }
        }
    }

    internal void Flush(DateTimeOffset? now = null)
    {
        lock (_sync)
        {
            if (_cache.PersistentVersion == _savedVersion)
                return;

            var timestamp = now ?? DateTimeOffset.UtcNow;
            _store.Save(_cache.CreatePersistentSnapshot(timestamp), timestamp);
            _savedVersion = _cache.PersistentVersion;
        }
    }

    private void ScheduleFlush()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _flushTimer ??= new System.Threading.Timer(
                _ => Flush(),
                null,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);
            _flushTimer.Change(_flushDelay, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            _flushTimer?.Dispose();
            _flushTimer = null;
        }

        Flush();
    }
}
