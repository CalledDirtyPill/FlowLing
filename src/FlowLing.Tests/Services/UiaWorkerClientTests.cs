using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class UiaWorkerClientTests
{
    [Fact]
    public async Task CaptureAsync_SendsRouteHintsToWorker()
    {
        const string script = "$line=[Console]::In.ReadLine(); " +
            "$id=[regex]::Match($line,'[0-9a-f]{32}').Value; " +
            "$text=[regex]::Match($line,'app.exe\\|Window\\|Document').Value; " +
            "$o=@{Id=$id;Success=$true;Text=$text}|ConvertTo-Json -Compress; " +
            "[Console]::Out.WriteLine($o); Start-Sleep -Seconds 10";
        using var client = new UiaWorkerClient(
            "powershell.exe",
            $"-NoProfile -Command \"{script}\"");

        var result = await client.CaptureAsync(
            new IntPtr(1234),
            useDeepSearch: true,
            timeoutMs: 3000,
            [new UiaRouteHintData { Identity = "app.exe|Window|Document" }]);

        Assert.True(result.Success, result.Error);
        Assert.Equal("app.exe|Window|Document", result.Text);
    }

    [Fact]
    public async Task CaptureAsync_ErrorIncludesWorkerRole()
    {
        using var client = new UiaWorkerClient(
            executablePath: "powershell.exe",
            arguments: "-NoProfile -Command \"Start-Sleep -Seconds 10\"",
            role: "Fast");

        var result = await client.CaptureAsync(new IntPtr(1234), useDeepSearch: false, timeoutMs: 50);

        Assert.Contains("Fast UIA worker", result.Error);
    }

    [Fact]
    public async Task CaptureAsync_WhenWorkerRequestsRetirement_RestartsAfterReturningResponse()
    {
        const string script = "$line=[Console]::In.ReadLine(); $id=[regex]::Match($line,'[0-9a-f]{32}').Value; " +
            "$o=@{Id=$id;Success=$true;Text='ok';RetireAfterResponse=$true}|ConvertTo-Json -Compress; " +
            "[Console]::Out.WriteLine($o); Start-Sleep -Seconds 10";
        using var client = new UiaWorkerClient(
            "powershell.exe",
            $"-NoProfile -Command \"{script}\"",
            idleLifetime: TimeSpan.FromSeconds(5));

        var first = await client.CaptureAsync(new IntPtr(1234), useDeepSearch: true, timeoutMs: 3000);
        var second = await client.CaptureAsync(new IntPtr(1234), useDeepSearch: true, timeoutMs: 3000);

        Assert.True(first.Success, first.Error);
        Assert.True(second.Success, second.Error);
        Assert.Equal("ok", first.Text);
        Assert.Equal(2, client.ProcessStartCount);
    }

    [Fact]
    public async Task CaptureAsync_WhenRequestIsSent_IncrementsRequestCount()
    {
        using var client = new UiaWorkerClient(
            "powershell.exe",
            "-NoProfile -Command \"Start-Sleep -Seconds 10\"",
            idleLifetime: TimeSpan.FromSeconds(5));

        var result = await client.CaptureAsync(new IntPtr(1234), useDeepSearch: false, timeoutMs: 100);

        Assert.Contains("timed out", result.Error);
        Assert.Equal(1, client.RequestCount);
    }

    [Fact]
    public async Task CaptureAsync_WhenWorkerDoesNotRespond_ReturnsTimeout()
    {
        using var client = new UiaWorkerClient(
            "powershell.exe",
            "-NoProfile -Command \"Start-Sleep -Seconds 10\"",
            idleLifetime: TimeSpan.FromSeconds(5));

        var result = await client.CaptureAsync(new IntPtr(1234), useDeepSearch: false, timeoutMs: 100);

        Assert.False(result.Success);
        Assert.Contains("timed out", result.Error);
    }

    [Fact]
    public async Task WarmUpAsync_WhenWorkerTimesOut_DoesNotPutCaptureInCooldown()
    {
        using var client = new UiaWorkerClient(
            executablePath: "powershell.exe",
            arguments: "-NoProfile -Command \"Start-Sleep -Seconds 10\"",
            timeoutCooldown: TimeSpan.FromSeconds(5));

        var warmup = await client.WarmUpAsync(timeoutMs: 50);
        var capture = await client.CaptureAsync(new IntPtr(1234), useDeepSearch: false, timeoutMs: 50);

        Assert.Contains("timed out", warmup.Error);
        Assert.Contains("timed out", capture.Error);
        Assert.Equal(0, client.CooldownSkipCount);
        Assert.Equal(2, client.RequestCount);
    }

    [Fact]
    public async Task CaptureAsync_AfterTimeoutForSameWindow_UsesCooldownInsteadOfRestartingWorker()
    {
        using var client = new UiaWorkerClient(
            "powershell.exe",
            "-NoProfile -Command \"Start-Sleep -Seconds 10\"",
            idleLifetime: TimeSpan.FromSeconds(5),
            timeoutCooldown: TimeSpan.FromSeconds(5));

        var first = await client.CaptureAsync(new IntPtr(1234), useDeepSearch: true, timeoutMs: 100);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var second = await client.CaptureAsync(new IntPtr(1234), useDeepSearch: true, timeoutMs: 100);
        stopwatch.Stop();

        Assert.False(first.Success);
        Assert.False(second.Success);
        Assert.Contains("cooldown", second.Error, StringComparison.OrdinalIgnoreCase);
        Assert.True(stopwatch.ElapsedMilliseconds < 50);
        Assert.Equal(1, client.ProcessStartCount);
        Assert.Equal(1, client.TimeoutCount);
        Assert.Equal(1, client.CooldownSkipCount);
        Assert.Equal(1, client.RequestCount);
    }

    [Fact]
    public async Task CaptureAsync_RepeatedTimeoutsForSameWindow_ExtendCooldown()
    {
        using var client = new UiaWorkerClient(
            "powershell.exe",
            "-NoProfile -Command \"Start-Sleep -Seconds 10\"",
            idleLifetime: TimeSpan.FromSeconds(5),
            timeoutCooldown: TimeSpan.FromMilliseconds(100),
            maxTimeoutCooldown: TimeSpan.FromSeconds(5));

        await client.CaptureAsync(new IntPtr(1234), useDeepSearch: true, timeoutMs: 50);
        await Task.Delay(150);
        await client.CaptureAsync(new IntPtr(1234), useDeepSearch: true, timeoutMs: 50);
        await Task.Delay(150);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var third = await client.CaptureAsync(new IntPtr(1234), useDeepSearch: true, timeoutMs: 50);
        stopwatch.Stop();

        Assert.False(third.Success);
        Assert.Contains("cooldown", third.Error, StringComparison.OrdinalIgnoreCase);
        Assert.True(stopwatch.ElapsedMilliseconds < 50);
        Assert.Equal(2, client.ProcessStartCount);
        Assert.Equal(2, client.TimeoutCount);
        Assert.Equal(1, client.CooldownSkipCount);
    }

    [Fact]
    public async Task CaptureAsync_RepeatedTimeoutsAcrossChangingWindows_ExtendCooldown()
    {
        using var client = new UiaWorkerClient(
            "powershell.exe",
            "-NoProfile -Command \"Start-Sleep -Seconds 10\"",
            idleLifetime: TimeSpan.FromSeconds(5),
            timeoutCooldown: TimeSpan.FromMilliseconds(100),
            maxTimeoutCooldown: TimeSpan.FromSeconds(5));

        await client.CaptureAsync(new IntPtr(1234), useDeepSearch: true, timeoutMs: 50);
        await Task.Delay(150);
        await client.CaptureAsync(new IntPtr(5678), useDeepSearch: true, timeoutMs: 50);
        await Task.Delay(150);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var third = await client.CaptureAsync(new IntPtr(9012), useDeepSearch: true, timeoutMs: 50);
        stopwatch.Stop();

        Assert.False(third.Success);
        Assert.Contains("cooldown", third.Error, StringComparison.OrdinalIgnoreCase);
        Assert.True(stopwatch.ElapsedMilliseconds < 50);
        Assert.Equal(2, client.ProcessStartCount);
        Assert.Equal(2, client.TimeoutCount);
        Assert.Equal(1, client.CooldownSkipCount);
    }

    [Fact]
    public async Task TotalProcessorTimeMs_DoesNotDropWhenTimedOutWorkerExits()
    {
        using var client = new UiaWorkerClient(
            "powershell.exe",
            "-NoProfile -Command \"while ($true) { 1..200000 | ForEach-Object { [Math]::Sqrt($_) > $null } }\"",
            idleLifetime: TimeSpan.FromSeconds(5));

        await client.CaptureAsync(new IntPtr(1234), useDeepSearch: true, timeoutMs: 200);

        var afterTimeout = client.TotalProcessorTimeMs;
        await Task.Delay(50);
        var afterWorkerStopped = client.TotalProcessorTimeMs;

        Assert.True(afterTimeout >= 0);
        Assert.True(afterWorkerStopped >= afterTimeout);
    }
}
