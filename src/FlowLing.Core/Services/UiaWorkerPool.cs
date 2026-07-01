namespace FlowLing.Core.Services;

public sealed class UiaWorkerPool : IDisposable
{
    private readonly UiaWorkerClient _fast;
    private readonly UiaWorkerClient _deep;
    private readonly bool _ownsClients;
    private bool _disposed;

    public UiaWorkerPool()
        : this(
            new UiaWorkerClient(role: "Fast"),
            new UiaWorkerClient(role: "Deep"),
            ownsClients: true)
    {
    }

    internal UiaWorkerPool(
        UiaWorkerClient fast,
        UiaWorkerClient deep,
        bool ownsClients = true)
    {
        _fast = fast;
        _deep = deep;
        _ownsClients = ownsClients;
    }

    public int ProcessStartCount => _fast.ProcessStartCount + _deep.ProcessStartCount;
    public int TimeoutCount => _fast.TimeoutCount + _deep.TimeoutCount;
    public int CooldownSkipCount => _fast.CooldownSkipCount + _deep.CooldownSkipCount;
    public long RequestCount => _fast.RequestCount + _deep.RequestCount;
    public long FastRequestCount => _fast.RequestCount;
    public long DeepRequestCount => _deep.RequestCount;
    public long TotalProcessorTimeMs => _fast.TotalProcessorTimeMs + _deep.TotalProcessorTimeMs;

    public Task<UiaWorkerResponse> CaptureAsync(
        IntPtr hwnd,
        bool useDeepSearch,
        int timeoutMs,
        IReadOnlyList<UiaRouteHintData>? routeHints = null)
    {
        ThrowIfDisposed();
        return (useDeepSearch ? _deep : _fast)
            .CaptureAsync(hwnd, useDeepSearch, timeoutMs, routeHints);
    }

    public void StartFast()
    {
        ThrowIfDisposed();
        _fast.Start();
    }

    public void StartDeep()
    {
        ThrowIfDisposed();
        _deep.Start();
    }

    public Task<UiaWorkerResponse> CaptureFastWarmupAsync(int timeoutMs)
    {
        ThrowIfDisposed();
        return _fast.WarmUpAsync(timeoutMs);
    }

    public Task<UiaWorkerResponse> CaptureDeepWarmupAsync(int timeoutMs)
    {
        ThrowIfDisposed();
        return _deep.WarmUpAsync(timeoutMs);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (!_ownsClients)
            return;

        _fast.Dispose();
        _deep.Dispose();
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
