namespace FlowLing.Core.Engines;

using FlowLing.Core.Services;

public interface ITranslateEngine : IDisposable
{
    string Name { get; }
    string ProviderId { get; }
    string ModelId { get; }
    bool IsLocal { get; }
    bool IsConfigured { get; }

    /// <summary>Translate using a request with an explicit target and attempt context.</summary>
    Task<TranslationEngineResponse> Translate(TranslationRequest request, CancellationToken ct);
}

/// <summary>An engine that can deliver its answer while it is being generated.</summary>
public interface IStreamingTranslateEngine
{
    IAsyncEnumerable<string> StreamContentAsync(TranslationRequest request, CancellationToken ct);
}
