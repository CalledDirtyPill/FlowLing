namespace FlowLing.Core.Services;

public sealed class DeferredSelectionVerificationGate
{
    private long _generation;

    public long CurrentGeneration => _generation;
    public bool HasPendingVerification { get; private set; }

    public long SignalActivity()
    {
        _generation = unchecked(_generation + 1);
        HasPendingVerification = true;
        return _generation;
    }

    public bool IsCurrent(long generation)
    {
        return HasPendingVerification && generation == _generation;
    }

    public bool TryComplete(long generation)
    {
        if (!IsCurrent(generation))
            return false;

        HasPendingVerification = false;
        return true;
    }

    public void Cancel()
    {
        _generation = unchecked(_generation + 1);
        HasPendingVerification = false;
    }
}
