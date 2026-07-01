using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class UiaWorkerRetirementPolicyTests
{
    private const long MemoryLimit = 192L * 1024 * 1024;

    [Fact]
    public void ShouldRetire_WhenPrivateMemoryReachesLimit_ReturnsTrue()
    {
        var policy = new UiaWorkerRetirementPolicy(MemoryLimit, maxDeepRequests: 500);

        Assert.True(policy.ShouldRetire(useDeepSearch: false, MemoryLimit));
    }

    [Fact]
    public void ShouldRetire_WhenDeepRequestCountReachesLimit_ReturnsTrue()
    {
        var policy = new UiaWorkerRetirementPolicy(MemoryLimit, maxDeepRequests: 2);

        Assert.False(policy.ShouldRetire(useDeepSearch: true, privateMemoryBytes: 1));
        Assert.True(policy.ShouldRetire(useDeepSearch: true, privateMemoryBytes: 1));
    }

    [Fact]
    public void ShouldRetire_FastRequestsDoNotConsumeDeepRequestBudget()
    {
        var policy = new UiaWorkerRetirementPolicy(MemoryLimit, maxDeepRequests: 1);

        Assert.False(policy.ShouldRetire(useDeepSearch: false, privateMemoryBytes: 1));
        Assert.True(policy.ShouldRetire(useDeepSearch: true, privateMemoryBytes: 1));
    }
}
