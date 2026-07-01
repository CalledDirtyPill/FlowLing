using FlowLing.App;
using Xunit;

namespace FlowLing.Tests.Services;

public class HoverTranslationSessionTests
{
    [Fact]
    public void Cancel_InvalidatesCurrentRequestAndCancelsItsToken()
    {
        using var session = new HoverTranslationSession();
        var request = session.Begin();

        session.Cancel();

        Assert.True(request.CancellationToken.IsCancellationRequested);
        Assert.False(session.IsCurrent(request));
    }

    [Fact]
    public void Begin_InvalidatesPreviousRequestAndKeepsNewRequestCurrent()
    {
        using var session = new HoverTranslationSession();
        var first = session.Begin();

        var second = session.Begin();

        Assert.True(first.CancellationToken.IsCancellationRequested);
        Assert.False(session.IsCurrent(first));
        Assert.True(session.IsCurrent(second));
        Assert.False(second.CancellationToken.IsCancellationRequested);
    }
}
