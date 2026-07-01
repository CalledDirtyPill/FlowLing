namespace FlowLing.Core.Services;

public sealed class UiaWorkerRetirementPolicy
{
    private readonly long _maxPrivateMemoryBytes;
    private readonly int _maxDeepRequests;
    private int _deepRequestCount;

    public UiaWorkerRetirementPolicy(long maxPrivateMemoryBytes, int maxDeepRequests)
    {
        if (maxPrivateMemoryBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxPrivateMemoryBytes));
        if (maxDeepRequests <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxDeepRequests));

        _maxPrivateMemoryBytes = maxPrivateMemoryBytes;
        _maxDeepRequests = maxDeepRequests;
    }

    public bool ShouldRetire(bool useDeepSearch, long privateMemoryBytes)
    {
        if (useDeepSearch)
            _deepRequestCount++;

        return privateMemoryBytes >= _maxPrivateMemoryBytes ||
               _deepRequestCount >= _maxDeepRequests;
    }
}
