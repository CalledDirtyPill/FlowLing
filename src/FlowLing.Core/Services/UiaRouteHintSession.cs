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

        if (_cache.PersistentVersion != _savedVersion)
            ScheduleFlush();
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
