namespace FlowLing.Core.Services;

public enum SelectionCaptureOutcome
{
    Stale,
    Selected,
    AuthoritativeEmpty,
    Indeterminate
}

public sealed record SelectionCaptureDecision(
    SelectionCaptureOutcome Outcome,
    UiaWorkerResponse? Response = null);

public sealed class SelectionCaptureCoordinator
{
    private readonly TimeSpan _hedgeDelay;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly SemaphoreSlim _deepGate = new(1, 1);

    public SelectionCaptureCoordinator(
        TimeSpan hedgeDelay,
        Func<TimeSpan, Task>? delay = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(hedgeDelay, TimeSpan.Zero);
        _hedgeDelay = hedgeDelay;
        _delay = delay ?? Task.Delay;
    }

    public async Task<SelectionCaptureDecision> CaptureAsync(
        long generation,
        Func<long, bool> isCurrent,
        Func<Task<UiaWorkerResponse>> captureFast,
        Func<Task<UiaWorkerResponse>> captureDeep,
        bool allowDeep = true)
    {
        ArgumentNullException.ThrowIfNull(isCurrent);
        ArgumentNullException.ThrowIfNull(captureFast);
        ArgumentNullException.ThrowIfNull(captureDeep);

        if (!isCurrent(generation))
            return new SelectionCaptureDecision(SelectionCaptureOutcome.Stale);

        var fastTask = CaptureSafely(captureFast);
        if (!allowDeep)
        {
            var fastOnlyDecision = ToDecision(await fastTask.ConfigureAwait(false));
            return isCurrent(generation)
                ? fastOnlyDecision
                : new SelectionCaptureDecision(SelectionCaptureOutcome.Stale);
        }

        var hedgeTask = _delay(_hedgeDelay);
        var first = await Task.WhenAny(fastTask, hedgeTask).ConfigureAwait(false);

        if (first == fastTask)
        {
            var fastDecision = ToDecision(await fastTask.ConfigureAwait(false));
            if (!isCurrent(generation))
                return new SelectionCaptureDecision(SelectionCaptureOutcome.Stale);
            if (IsTerminal(fastDecision))
                return fastDecision;

            var deepResponse = await CaptureDeepAsync(
                    generation,
                    isCurrent,
                    captureDeep)
                .ConfigureAwait(false);
            return FinishDeep(generation, isCurrent, deepResponse);
        }

        var deepTask = CaptureDeepAsync(generation, isCurrent, captureDeep);
        var winner = await Task.WhenAny((Task)fastTask, deepTask).ConfigureAwait(false);

        if (winner == fastTask)
        {
            var fastDecision = ToDecision(await fastTask.ConfigureAwait(false));
            if (!isCurrent(generation))
                return new SelectionCaptureDecision(SelectionCaptureOutcome.Stale);
            if (IsTerminal(fastDecision))
                return fastDecision;
        }

        var deepResult = await deepTask.ConfigureAwait(false);
        var deepDecision = FinishDeep(generation, isCurrent, deepResult);
        if (IsTerminal(deepDecision) || deepDecision.Outcome == SelectionCaptureOutcome.Stale)
            return deepDecision;

        var remainingFastDecision = ToDecision(await fastTask.ConfigureAwait(false));
        return isCurrent(generation)
            ? remainingFastDecision
            : new SelectionCaptureDecision(SelectionCaptureOutcome.Stale);
    }

    private async Task<UiaWorkerResponse?> CaptureDeepAsync(
        long generation,
        Func<long, bool> isCurrent,
        Func<Task<UiaWorkerResponse>> captureDeep)
    {
        await _deepGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!isCurrent(generation))
                return null;

            return await CaptureSafely(captureDeep).ConfigureAwait(false);
        }
        finally
        {
            _deepGate.Release();
        }
    }

    private static async Task<UiaWorkerResponse> CaptureSafely(
        Func<Task<UiaWorkerResponse>> capture)
    {
        try
        {
            return await capture().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new UiaWorkerResponse { Error = ex.Message };
        }
    }

    private static SelectionCaptureDecision FinishDeep(
        long generation,
        Func<long, bool> isCurrent,
        UiaWorkerResponse? response)
    {
        if (response is null || !isCurrent(generation))
            return new SelectionCaptureDecision(SelectionCaptureOutcome.Stale);

        return ToDecision(response);
    }

    private static SelectionCaptureDecision ToDecision(UiaWorkerResponse response)
    {
        if (!string.IsNullOrWhiteSpace(response.Error))
            return new SelectionCaptureDecision(SelectionCaptureOutcome.Indeterminate, response);

        return response.SelectionState switch
        {
            UiaSelectionState.Selected =>
                new SelectionCaptureDecision(SelectionCaptureOutcome.Selected, response),
            UiaSelectionState.AuthoritativeEmpty =>
                new SelectionCaptureDecision(SelectionCaptureOutcome.AuthoritativeEmpty, response),
            _ when response.Success && !string.IsNullOrWhiteSpace(response.Text) =>
                new SelectionCaptureDecision(SelectionCaptureOutcome.Selected, response),
            _ => new SelectionCaptureDecision(SelectionCaptureOutcome.Indeterminate, response)
        };
    }

    private static bool IsTerminal(SelectionCaptureDecision decision)
    {
        return decision.Outcome is SelectionCaptureOutcome.Selected
            or SelectionCaptureOutcome.AuthoritativeEmpty;
    }
}
