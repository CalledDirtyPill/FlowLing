using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class DeferredSelectionVerificationGateTests
{
    [Fact]
    public void SignalActivity_InvalidatesPreviousGeneration()
    {
        var gate = new DeferredSelectionVerificationGate();

        var first = gate.SignalActivity();
        var second = gate.SignalActivity();

        Assert.False(gate.IsCurrent(first));
        Assert.True(gate.IsCurrent(second));
        Assert.True(gate.HasPendingVerification);
    }

    [Fact]
    public void TryComplete_CurrentGenerationClearsPending()
    {
        var gate = new DeferredSelectionVerificationGate();
        var generation = gate.SignalActivity();

        var completed = gate.TryComplete(generation);

        Assert.True(completed);
        Assert.False(gate.HasPendingVerification);
        Assert.False(gate.IsCurrent(generation));
    }

    [Fact]
    public void TryComplete_StaleGenerationDoesNotClearNewPending()
    {
        var gate = new DeferredSelectionVerificationGate();
        var stale = gate.SignalActivity();
        var current = gate.SignalActivity();

        var completed = gate.TryComplete(stale);

        Assert.False(completed);
        Assert.True(gate.HasPendingVerification);
        Assert.True(gate.IsCurrent(current));
    }

    [Fact]
    public void Cancel_InvalidatesCurrentGenerationAndClearsPending()
    {
        var gate = new DeferredSelectionVerificationGate();
        var generation = gate.SignalActivity();

        gate.Cancel();

        Assert.False(gate.IsCurrent(generation));
        Assert.False(gate.HasPendingVerification);
    }
}
