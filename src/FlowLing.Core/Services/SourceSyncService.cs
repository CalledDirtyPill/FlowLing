namespace FlowLing.Core.Services;

/// <summary>Updates a source text after the user edited its translation, one changed piece at a time.</summary>
public static class SourceSyncService
{
    private const int MaxParallelRequests = 3;

    /// <returns>The updated source. Nothing is returned partially: if any piece fails, the call throws.</returns>
    public static async Task<SourceSyncResult> SyncAsync(
        TranslateService translateService,
        PromptManager promptManager,
        string source,
        string previousTranslation,
        string editedTranslation,
        string translationTarget,
        string? engineId,
        CancellationToken ct)
    {
        var plan = SourceSyncPlan.Create(source, previousTranslation, editedTranslation);
        if (plan.IsLocalOnly)
            return plan.Apply([]);

        var sourceLanguage = promptManager.ResolveSourceLanguage(source, translationTarget);
        using var throttle = new SemaphoreSlim(MaxParallelRequests);
        var results = await Task.WhenAll(plan.Segments.Select(async segment =>
        {
            if (string.IsNullOrWhiteSpace(segment.EditedTranslation))
                return "";

            await throttle.WaitAsync(ct);
            try
            {
                var request = promptManager.CreateSourceSyncRequest(segment, sourceLanguage);
                return (await translateService.TranslateWithOutcome(request, ct, engineId)).Text;
            }
            finally
            {
                throttle.Release();
            }
        }));

        return plan.Apply(results);
    }
}
