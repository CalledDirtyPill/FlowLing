namespace FlowLing.Core.Engines;

using FlowLing.Core.Services;

public interface ITranslateEngine : IDisposable
{
    string Name { get; }
    string ProviderId { get; }
    string ModelId { get; }
    bool IsLocal { get; }
    bool IsConfigured { get; }
    /// <summary>The user's limit for one answer of this model; null for the default.</summary>
    int? OutputTokenLimit => null;

    /// <summary>Translate using a request with an explicit target and attempt context.</summary>
    Task<TranslationEngineResponse> Translate(TranslationRequest request, CancellationToken ct);
}

/// <summary>An engine that can deliver its answer while it is being generated.</summary>
public interface IStreamingTranslateEngine
{
    /// <summary>
    /// Like <see cref="ITranslateEngine.Translate"/>, calling <paramref name="onDelta"/> with each piece of the
    /// content as it arrives. A server that answers in one piece reports it as a single delta.
    /// </summary>
    Task<TranslationEngineResponse> TranslateStreaming(
        TranslationRequest request,
        Action<string> onDelta,
        CancellationToken ct);
}
