using System.Diagnostics;
using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class UiaWorkerPoolTests
{
    [Fact]
    public async Task CaptureAsync_RoutesFastAndDeepToIndependentClients()
    {
        using var fast = CreateEchoClient("Fast", "fast");
        using var deep = CreateEchoClient("Deep", "deep");
        using var pool = new UiaWorkerPool(fast, deep, ownsClients: false);

        var fastResult = await pool.CaptureAsync(new IntPtr(10), useDeepSearch: false, timeoutMs: 3000);
        var deepResult = await pool.CaptureAsync(new IntPtr(10), useDeepSearch: true, timeoutMs: 3000);

        Assert.Equal("fast", fastResult.Text);
        Assert.Equal("deep", deepResult.Text);
        Assert.Equal(1, pool.FastRequestCount);
        Assert.Equal(1, pool.DeepRequestCount);
        Assert.Equal(2, pool.RequestCount);
    }

    [Fact]
    public async Task FastCapture_DoesNotWaitForRunningDeepCapture()
    {
        using var fast = CreateEchoClient("Fast", "fast");
        using var deep = CreateEchoClient("Deep", "deep", delayMs: 700);
        using var pool = new UiaWorkerPool(fast, deep, ownsClients: false);

        // Warm-up: the echo worker is a real PowerShell process whose cold start can exceed a second on a
        // busy machine. Only the captures after it are timed.
        Assert.Equal("fast", (await pool.CaptureAsync(new IntPtr(10), false, 5000)).Text);
        var deepTask = pool.CaptureAsync(new IntPtr(10), useDeepSearch: true, timeoutMs: 2000);
        await Task.Delay(100);

        var stopwatch = Stopwatch.StartNew();
        var fastResult = await pool.CaptureAsync(new IntPtr(10), useDeepSearch: false, timeoutMs: 1000);
        stopwatch.Stop();

        Assert.Equal("fast", fastResult.Text);
        Assert.True(stopwatch.ElapsedMilliseconds < 300, $"Fast capture took {stopwatch.ElapsedMilliseconds}ms.");
        Assert.Equal("deep", (await deepTask).Text);
    }

    [Fact]
    public async Task FastTimeoutCooldown_DoesNotAffectDeepClient()
    {
        using var fast = new UiaWorkerClient(
            executablePath: "powershell.exe",
            arguments: "-NoProfile -Command \"Start-Sleep -Seconds 10\"",
            timeoutCooldown: TimeSpan.FromSeconds(5),
            role: "Fast");
        using var deep = CreateEchoClient("Deep", "deep");
        using var pool = new UiaWorkerPool(fast, deep, ownsClients: false);

        var fastResult = await pool.CaptureAsync(new IntPtr(10), useDeepSearch: false, timeoutMs: 50);
        // The deep worker starts cold here (PowerShell), so give it room; the assertion is about isolation.
        var deepResult = await pool.CaptureAsync(new IntPtr(10), useDeepSearch: true, timeoutMs: 5000);

        Assert.Contains("timed out", fastResult.Error);
        Assert.Equal("deep", deepResult.Text);
        Assert.Equal(1, pool.DeepRequestCount);
    }

    [Fact]
    public void Dispose_StopsBothOwnedClients()
    {
        using var fast = CreateEchoClient("Fast", "fast");
        using var deep = CreateEchoClient("Deep", "deep");
        var pool = new UiaWorkerPool(fast, deep, ownsClients: true);
        pool.StartFast();
        pool.StartDeep();

        pool.Dispose();

        Assert.False(fast.IsRunning);
        Assert.False(deep.IsRunning);
    }

    private static UiaWorkerClient CreateEchoClient(string role, string text, int delayMs = 0)
    {
        var delay = delayMs > 0 ? $"Start-Sleep -Milliseconds {delayMs}; " : "";
        var script = "while (($line=[Console]::In.ReadLine()) -ne $null) { " +
            "$id=[regex]::Match($line,'[0-9a-f]{32}').Value; " +
            delay +
            $"$o=@{{Id=$id;Success=$true;Text='{text}'}}|ConvertTo-Json -Compress; " +
            "[Console]::Out.WriteLine($o) }";
        return new UiaWorkerClient(
            executablePath: "powershell.exe",
            arguments: $"-NoProfile -Command \"{script}\"",
            idleLifetime: TimeSpan.FromSeconds(5),
            role: role);
    }
}
