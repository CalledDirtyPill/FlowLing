using FlowLing.Core.Models;

namespace FlowLing.App.Localization;

public static class EngineDisplayName
{
    private static readonly HashSet<string> LegacyOllamaNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Ollama",
        "Ollama (本地)",
        "Ollama（本地）",
        "Ollama (Local)"
    };

    public static string Get(EngineConfig engine, Func<string, string> strings)
    {
        if (engine.Id.Equals("ollama", StringComparison.OrdinalIgnoreCase) &&
            LegacyOllamaNames.Contains(engine.Name))
        {
            return strings("Models.BuiltIn.OllamaLocal");
        }

        return engine.Name;
    }

    public static string ReplaceBuiltInNames(string text, string localizedOllamaName)
    {
        foreach (var legacyName in LegacyOllamaNames.Where(name => name.Length > "Ollama".Length))
            text = text.Replace(legacyName, localizedOllamaName, StringComparison.OrdinalIgnoreCase);
        return text;
    }
}
