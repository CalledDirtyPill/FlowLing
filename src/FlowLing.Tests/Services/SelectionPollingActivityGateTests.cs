using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class SelectionPollingActivityGateTests
{
    private static readonly TimeSpan ActiveWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan FastCadence = TimeSpan.FromMilliseconds(300);
    private static readonly IntPtr WindowA = new(101);
    private static readonly IntPtr WindowB = new(202);

    [Fact]
    public void FirstObservation_WaitsForInputToSettle()
    {
        var gate = CreateGate();

        var decision = gate.Observe(10, WindowA, 0);

        Assert.Equal(new SelectionPollingDecision(false, false), decision);
    }

    [Fact]
    public void StableInput_RunsFastAndDeepOnceAfterQuietPeriod()
    {
        var gate = CreateGate();
        gate.Observe(10, WindowA, 0);

        var tooEarly = gate.Observe(10, WindowA, 79);
        var settled = gate.Observe(10, WindowA, 80);
        var repeated = gate.Observe(10, WindowA, 81);

        Assert.Equal(new SelectionPollingDecision(false, false), tooEarly);
        Assert.Equal(new SelectionPollingDecision(true, true), settled);
        Assert.Equal(new SelectionPollingDecision(false, false), repeated);
    }

    [Fact]
    public void StableInput_RunsFastOnlyAtFallbackCadence()
    {
        var gate = CreateGate();
        gate.Observe(10, WindowA, 0);
        gate.Observe(10, WindowA, 80);

        var tooEarly = gate.Observe(10, WindowA, 379);
        var fallback = gate.Observe(10, WindowA, 380);

        Assert.Equal(new SelectionPollingDecision(false, false), tooEarly);
        Assert.Equal(new SelectionPollingDecision(true, false), fallback);
    }

    [Fact]
    public void ObservationAtEndOfActiveWindow_RemainsIdle()
    {
        var gate = CreateGate();
        gate.Observe(10, WindowA, 0);

        var decision = gate.Observe(10, WindowA, 1_000);

        Assert.Equal(new SelectionPollingDecision(false, false), decision);
    }

    [Fact]
    public void NewInputAfterIdle_WaitsForQuietPeriodBeforeProbe()
    {
        var gate = CreateGate();
        gate.Observe(10, WindowA, 0);
        gate.Observe(10, WindowA, 1_000);

        var changed = gate.Observe(11, WindowA, 1_100);
        var settled = gate.Observe(11, WindowA, 1_180);

        Assert.Equal(new SelectionPollingDecision(false, false), changed);
        Assert.Equal(new SelectionPollingDecision(true, true), settled);
    }

    [Fact]
    public void ForegroundWindowChange_RunsFastAndSchedulesDeepOnce()
    {
        var gate = CreateGate();
        gate.Observe(10, WindowA, 0);

        var changed = gate.Observe(10, WindowB, 100);
        var settled = gate.Observe(10, WindowB, 180);

        Assert.Equal(new SelectionPollingDecision(false, false), changed);
        Assert.Equal(new SelectionPollingDecision(true, true), settled);
    }

    [Fact]
    public void ForegroundWindowChange_RestoresDeepQuotaDuringActiveWindow()
    {
        var gate = CreateGate();
        gate.Observe(10, WindowA, 0);
        gate.Observe(10, WindowA, 1);

        var changed = gate.Observe(10, WindowB, 100);
        var settled = gate.Observe(10, WindowB, 180);

        Assert.Equal(new SelectionPollingDecision(false, false), changed);
        Assert.Equal(new SelectionPollingDecision(true, true), settled);
    }

    [Fact]
    public void StableObservations_DoNotScheduleAdditionalDeepVerification()
    {
        var gate = CreateGate();
        gate.Observe(10, WindowA, 0);

        var firstStable = gate.Observe(10, WindowA, 80);
        var secondStable = gate.Observe(10, WindowA, 380);

        Assert.Equal(new SelectionPollingDecision(true, true), firstStable);
        Assert.Equal(new SelectionPollingDecision(true, false), secondStable);
    }

    [Fact]
    public void NewInputDuringActiveWindow_SchedulesDeepImmediately()
    {
        var gate = CreateGate();
        gate.Observe(10, WindowA, 0);
        gate.Observe(10, WindowA, 80);

        var changed = gate.Observe(11, WindowA, 900);
        var stable = gate.Observe(11, WindowA, 980);

        Assert.Equal(new SelectionPollingDecision(false, false), changed);
        Assert.Equal(new SelectionPollingDecision(true, true), stable);
    }

    [Fact]
    public void Activate_StartsNewBurstAndRestoresDeepQuota()
    {
        var gate = CreateGate();
        gate.Observe(10, WindowA, 0);
        gate.Observe(10, WindowA, 80);

        gate.Activate(2_000);
        var early = gate.Observe(10, WindowA, 2_079);
        var decision = gate.Observe(10, WindowA, 2_080);

        Assert.Equal(new SelectionPollingDecision(false, false), early);
        Assert.Equal(new SelectionPollingDecision(true, true), decision);
    }

    [Fact]
    public void InputTickWraparound_IsRecognizedAsNewInput()
    {
        var gate = CreateGate();
        gate.Observe(uint.MaxValue, WindowA, 0);

        var wrapped = gate.Observe(0, WindowA, 1_000);
        var settled = gate.Observe(0, WindowA, 1_080);

        Assert.Equal(new SelectionPollingDecision(false, false), wrapped);
        Assert.Equal(new SelectionPollingDecision(true, true), settled);
    }

    [Fact]
    public void InputActivity_IncrementsObservationGenerationImmediately()
    {
        var gate = CreateGate();
        gate.Observe(10, WindowA, 0);
        var firstGeneration = gate.CurrentGeneration;

        gate.Observe(11, WindowA, 40);

        Assert.True(gate.CurrentGeneration > firstGeneration);
    }

    [Fact]
    public void StableObservation_DoesNotIncrementGeneration()
    {
        var gate = CreateGate();
        gate.Observe(10, WindowA, 0);
        var generation = gate.CurrentGeneration;

        gate.Observe(10, WindowA, 80);

        Assert.Equal(generation, gate.CurrentGeneration);
    }

    [Fact]
    public void Invalidate_ExpiresCurrentGenerationAndStopsPendingProbe()
    {
        var gate = CreateGate();
        gate.Observe(10, WindowA, 0);
        var generation = gate.CurrentGeneration;

        gate.Invalidate();
        var decision = gate.Observe(10, WindowA, 80);

        Assert.True(gate.CurrentGeneration > generation);
        Assert.Equal(new SelectionPollingDecision(false, false), decision);
    }

    private static SelectionPollingActivityGate CreateGate()
        => new(ActiveWindow, QuietPeriod, FastCadence);
}
