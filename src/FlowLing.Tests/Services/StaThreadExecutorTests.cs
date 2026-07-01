using System.Reflection;
using Xunit;

namespace FlowLing.Tests.Services;

public class StaThreadExecutorTests
{
    [Fact]
    public void Dispose_DoesNotCrashExecutorThread()
    {
        var executorType = typeof(FlowLing.Core.Services.TextCaptureService)
            .GetNestedType("StaThreadExecutor", BindingFlags.NonPublic);
        Assert.NotNull(executorType);

        using var executor = (IDisposable)Activator.CreateInstance(
            executorType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: ["FlowLing test STA"],
            culture: null)!;

        executor.Dispose();
        Thread.Sleep(100);
    }
}
