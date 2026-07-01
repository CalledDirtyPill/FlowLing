using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class SelectionCaptureCoordinatorTests
{
    [Fact]
    public async Task FastTerminalBeforeHedge_DoesNotStartDeep()
    {
        var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deepStarts = 0;
        var coordinator = new SelectionCaptureCoordinator(
            TimeSpan.FromMilliseconds(50),
            _ => delay.Task);

        var decision = await coordinator.CaptureAsync(
            7,
            generation => generation == 7,
            () => Task.FromResult(Selected("text")),
            () =>
            {
                deepStarts++;
                return Task.FromResult(Selected("deep"));
            });

        Assert.Equal(SelectionCaptureOutcome.Selected, decision.Outcome);
        Assert.Equal("text", decision.Response?.Text);
        Assert.Equal(0, deepStarts);
    }

    [Fact]
    public async Task FastOnlyCapture_NeverStartsDeep()
    {
        var deepStarts = 0;
        var coordinator = new SelectionCaptureCoordinator(
            TimeSpan.Zero,
            _ => Task.CompletedTask);

        var decision = await coordinator.CaptureAsync(
            4,
            generation => generation == 4,
            () => Task.FromResult(new UiaWorkerResponse()),
            () =>
            {
                deepStarts++;
                return Task.FromResult(Selected("deep"));
            },
            allowDeep: false);

        Assert.Equal(SelectionCaptureOutcome.Indeterminate, decision.Outcome);
        Assert.Equal(0, deepStarts);
    }

    [Fact]
    public async Task HedgeElapsed_StartsDeepAndAcceptsItsTerminalResult()
    {
        var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fast = new TaskCompletionSource<UiaWorkerResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deepStarts = 0;
        var coordinator = new SelectionCaptureCoordinator(
            TimeSpan.FromMilliseconds(50),
            _ => delay.Task);

        var capture = coordinator.CaptureAsync(
            3,
            generation => generation == 3,
            () => fast.Task,
            () =>
            {
                deepStarts++;
                return Task.FromResult(AuthoritativeEmpty());
            });

        delay.SetResult();
        var decision = await capture;

        Assert.Equal(SelectionCaptureOutcome.AuthoritativeEmpty, decision.Outcome);
        Assert.Equal(1, deepStarts);
    }

    [Fact]
    public async Task FastIndeterminate_AwaitsHedgedDeepOnlyOnce()
    {
        var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fast = new TaskCompletionSource<UiaWorkerResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deep = new TaskCompletionSource<UiaWorkerResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deepStarts = 0;
        var coordinator = new SelectionCaptureCoordinator(
            TimeSpan.FromMilliseconds(50),
            _ => delay.Task);

        var capture = coordinator.CaptureAsync(
            5,
            generation => generation == 5,
            () => fast.Task,
            () =>
            {
                deepStarts++;
                return deep.Task;
            });

        delay.SetResult();
        fast.SetResult(new UiaWorkerResponse());
        deep.SetResult(Selected("deep text"));
        var decision = await capture;

        Assert.Equal(SelectionCaptureOutcome.Selected, decision.Outcome);
        Assert.Equal("deep text", decision.Response?.Text);
        Assert.Equal(1, deepStarts);
    }

    [Fact]
    public async Task ResultFromOldGeneration_IsStale()
    {
        var currentGeneration = 9L;
        var coordinator = new SelectionCaptureCoordinator(
            TimeSpan.FromMilliseconds(50),
            _ => Task.CompletedTask);

        var decision = await coordinator.CaptureAsync(
            8,
            generation => generation == currentGeneration,
            () => Task.FromResult(Selected("old")),
            () => Task.FromResult(Selected("deep")));

        Assert.Equal(SelectionCaptureOutcome.Stale, decision.Outcome);
    }

    [Fact]
    public async Task ConcurrentHedges_RunAtMostOneDeepCapture()
    {
        var deep = new TaskCompletionSource<UiaWorkerResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deepStarts = 0;
        var coordinator = new SelectionCaptureCoordinator(
            TimeSpan.Zero,
            _ => Task.CompletedTask);

        var first = coordinator.CaptureAsync(
            1,
            _ => true,
            () => new TaskCompletionSource<UiaWorkerResponse>().Task,
            () =>
            {
                Interlocked.Increment(ref deepStarts);
                return deep.Task;
            });
        var second = coordinator.CaptureAsync(
            2,
            _ => true,
            () => new TaskCompletionSource<UiaWorkerResponse>().Task,
            () =>
            {
                Interlocked.Increment(ref deepStarts);
                return deep.Task;
            });

        await Task.Delay(50);
        Assert.Equal(1, Volatile.Read(ref deepStarts));

        deep.SetResult(AuthoritativeEmpty());
        await Task.WhenAll(first, second);
        Assert.Equal(2, Volatile.Read(ref deepStarts));
    }

    private static UiaWorkerResponse Selected(string text) => new()
    {
        Success = true,
        Text = text,
        SelectionState = UiaSelectionState.Selected
    };

    private static UiaWorkerResponse AuthoritativeEmpty() => new()
    {
        SelectionState = UiaSelectionState.AuthoritativeEmpty
    };
}
