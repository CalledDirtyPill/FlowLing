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
