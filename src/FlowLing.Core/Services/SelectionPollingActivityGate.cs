namespace FlowLing.Core.Services;

public readonly record struct SelectionPollingDecision(bool ShouldRunFast, bool ShouldScheduleDeep);

public sealed class SelectionPollingActivityGate
{
    private readonly double _activeWindowMs;
    private readonly double _quietPeriodMs;
    private readonly double _fastCadenceMs;
    private bool _hasObservation;
    private uint _lastInputTick;
    private IntPtr _lastForegroundWindow;
    private long _lastActivityMs;
    private bool _deepPending;
    private long _lastFastMs;
    private long _currentGeneration;

    public long CurrentGeneration => _currentGeneration;

    public SelectionPollingActivityGate(
        TimeSpan activeWindow,
        TimeSpan quietPeriod,
        TimeSpan fastCadence)
    {
        _activeWindowMs = activeWindow.TotalMilliseconds;
        _quietPeriodMs = quietPeriod.TotalMilliseconds;
        _fastCadenceMs = fastCadence.TotalMilliseconds;
    }

    public SelectionPollingDecision Observe(uint inputTick, IntPtr foregroundWindow, long nowMs)
    {
        if (!_hasObservation)
        {
            _hasObservation = true;
            _lastInputTick = inputTick;
            _lastForegroundWindow = foregroundWindow;
            BeginActivity(nowMs);
            return new SelectionPollingDecision(false, false);
        }

        var foregroundWindowChanged = foregroundWindow != _lastForegroundWindow;
        var activityChanged = inputTick != _lastInputTick || foregroundWindowChanged;
        _lastInputTick = inputTick;
        _lastForegroundWindow = foregroundWindow;

        if (activityChanged)
        {
            BeginActivity(nowMs);
            return new SelectionPollingDecision(false, false);
        }

        if (!IsActive(nowMs))
            return new SelectionPollingDecision(false, false);

        if (_deepPending)
        {
            if (nowMs - _lastActivityMs < _quietPeriodMs)
                return new SelectionPollingDecision(false, false);

            _deepPending = false;
            _lastFastMs = nowMs;
            return new SelectionPollingDecision(true, true);
        }

        if (nowMs - _lastFastMs >= _fastCadenceMs)
        {
            _lastFastMs = nowMs;
            return new SelectionPollingDecision(true, false);
        }

        return new SelectionPollingDecision(false, false);
    }

    public void Activate(long nowMs)
    {
        BeginActivity(nowMs);
    }

    public void Invalidate()
    {
        _currentGeneration = unchecked(_currentGeneration + 1);
        _deepPending = false;
        _lastActivityMs = long.MinValue / 2;
    }

    private bool IsActive(long nowMs) => nowMs - _lastActivityMs < _activeWindowMs;

    private void BeginActivity(long nowMs)
    {
        _currentGeneration = unchecked(_currentGeneration + 1);
        _lastActivityMs = nowMs;
        _deepPending = true;
    }
}
