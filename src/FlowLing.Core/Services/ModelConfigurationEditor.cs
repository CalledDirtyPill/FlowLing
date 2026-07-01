using FlowLing.Core.Models;

namespace FlowLing.Core.Services;

public static class ModelConfigurationEditor
{
    public static bool TryDeleteEngine(AppConfig config, EngineConfig engine)
    {
        if (config.Engines.Count <= 1 || !config.Engines.Remove(engine))
            return false;

        if (!config.Engines.Any(candidate => candidate.Id == config.DefaultEngine))
            config.DefaultEngine = config.Engines[0].Id;

        return true;
    }
}
