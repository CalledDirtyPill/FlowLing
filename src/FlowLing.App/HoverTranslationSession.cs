namespace FlowLing.App;

public sealed class HoverTranslationRequestEventArgs(
    long generation,
    CancellationToken cancellationToken) : EventArgs
{
    public long Generation { get; } = generation;
    public CancellationToken CancellationToken { get; } = cancellationToken;
}

internal sealed class HoverTranslationSession : IDisposable
{
    private CancellationTokenSource? _currentCancellation;
    private long _generation;

    public HoverTranslationRequestEventArgs Begin()
    {
        CancelCurrent();
        var cancellation = new CancellationTokenSource();
        _currentCancellation = cancellation;
        return new HoverTranslationRequestEventArgs(++_generation, cancellation.Token);
    }

    public void Cancel()
    {
        _generation++;
        CancelCurrent();
    }

    public bool IsCurrent(HoverTranslationRequestEventArgs request) =>
        request.Generation == _generation &&
        !request.CancellationToken.IsCancellationRequested;

    private void CancelCurrent()
    {
        var cancellation = _currentCancellation;
        _currentCancellation = null;
        if (cancellation is null)
            return;

        cancellation.Cancel();
        cancellation.Dispose();
    }

    public void Dispose() => Cancel();
}
