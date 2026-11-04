using FlowLing.Core.Models;

namespace FlowLing.Core.Engines;

public static class EngineFactory
{
    private static readonly Lazy<IEngineCompatibilityStore> DefaultStore =
        new(FileEngineCompatibilityStore.CreateDefault);

    /// <summary>Shared, file-backed store of adjustments learned from provider errors.</summary>
    public static IEngineCompatibilityStore CompatibilityStore => DefaultStore.Value;

    public static ITranslateEngine Create(EngineConfig config) =>
        config.IsLocal
            ? new OllamaEngine(config)
            : new OpenAIEngine(config, CompatibilityStore);
}
