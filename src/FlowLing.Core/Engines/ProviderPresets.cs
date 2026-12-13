using FlowLing.Core.Models;

namespace FlowLing.Core.Engines;

/// <summary>
/// A data-only description of an OpenAI-compatible (or Ollama) provider.
/// Vendor differences live here instead of in engine code branches.
/// </summary>
public sealed record ProviderPreset(
    string Id,
    string DisplayName,
    string Endpoint,
    string DefaultModel,
    bool IsLocal = false,
    bool RequiresApiKey = true,
    string? ExtraBody = null,
    int? MinOutputTokens = null,
    string[]? HostSuffixes = null);

public static class ProviderPresets
{
    public const string CustomId = "custom";

    private const string DisableThinking = """{"thinking":{"type":"disabled"}}""";

    public static IReadOnlyList<ProviderPreset> All { get; } = new[]
    {
        new ProviderPreset("openai", "OpenAI", "https://api.openai.com/v1", "gpt-4o-mini",
            HostSuffixes: new[] { "api.openai.com" }),
        new ProviderPreset("deepseek", "DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat",
            ExtraBody: DisableThinking,
            HostSuffixes: new[] { "api.deepseek.com" }),
        new ProviderPreset("zhipu", "Zhipu GLM", "https://open.bigmodel.cn/api/paas/v4", "",
            ExtraBody: DisableThinking,
            MinOutputTokens: 1024,
            HostSuffixes: new[] { "bigmodel.cn" }),
        new ProviderPreset("qwen", "Qwen (DashScope)", "https://dashscope.aliyuncs.com/compatible-mode/v1", "",
            ExtraBody: """{"enable_thinking":false}""",
            HostSuffixes: new[] { "dashscope.aliyuncs.com", "dashscope-intl.aliyuncs.com" }),
        new ProviderPreset("moonshot", "Moonshot Kimi", "https://api.moonshot.cn/v1", "",
            HostSuffixes: new[] { "api.moonshot.cn", "api.moonshot.ai" }),
        new ProviderPreset("gemini", "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", "",
            HostSuffixes: new[] { "generativelanguage.googleapis.com" }),
        new ProviderPreset("openrouter", "OpenRouter", "https://openrouter.ai/api/v1", "",
            HostSuffixes: new[] { "openrouter.ai" }),
        new ProviderPreset("siliconflow", "SiliconFlow", "https://api.siliconflow.cn/v1", "",
            ExtraBody: """{"enable_thinking":false}""",
            HostSuffixes: new[] { "api.siliconflow.cn", "api.siliconflow.com" }),
        new ProviderPreset("ollama", "Ollama", "http://localhost:11434/v1", "qwen2.5:7b",
            RequiresApiKey: false),
        new ProviderPreset("lmstudio", "LM Studio", "http://localhost:1234/v1", "",
            RequiresApiKey: false),
    };

    public static ProviderPreset? Find(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Resolves the preset for a config: explicit preset id first, "custom" means none,
    /// otherwise detect from the endpoint host (keeps configs created before presets existed working).
    /// </summary>
    public static ProviderPreset? Resolve(EngineConfig config)
    {
        if (string.Equals(config.ProviderPreset, CustomId, StringComparison.OrdinalIgnoreCase))
            return null;

        var explicitPreset = Find(config.ProviderPreset);
        if (explicitPreset is not null)
            return explicitPreset;

        if (Uri.TryCreate(config.Endpoint, UriKind.Absolute, out var endpoint))
        {
            var host = endpoint.Host;
            var byHost = All.FirstOrDefault(p => p.HostSuffixes?.Any(suffix =>
                host.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase)) == true);
            if (byHost is not null)
                return byHost;
        }

        // Built-in ids such as "deepseek" keep their vendor defaults even behind a proxy endpoint.
        return Find(config.Id);
    }

    public static bool IsLoopbackEndpoint(string? endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.IsLoopback;

    /// <summary>
    /// A server on this machine or the local network (llama.cpp, Ollama, LM Studio, vLLM on a LAN box),
    /// as opposed to a cloud vendor: loopback, private IPv4 ranges, link-local, or a single-label / .local
    /// host name.
    /// </summary>
    public static bool IsSelfHostedEndpoint(string? endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
            return false;
        if (uri.IsLoopback)
            return true;

        if (System.Net.IPAddress.TryParse(uri.Host, out var ip))
        {
            if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal;
            var b = ip.GetAddressBytes();
            return b[0] == 10 ||
                   (b[0] == 172 && b[1] is >= 16 and <= 31) ||
                   (b[0] == 192 && b[1] == 168) ||
                   (b[0] == 169 && b[1] == 254);
        }

        return !uri.Host.Contains('.') || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Request defaults for self-hosted servers, merged before the preset and the user's own extra body.
    /// Hybrid reasoning models (Qwen3/4, GLM, ...) served by llama.cpp or vLLM think by default; for
    /// translation that multiplied latency (Qwen4-35B-A3B on llama.cpp: 5.7s thinking vs 1.5s without)
    /// for no gain. chat_template_kwargs is how those servers pass the switch to the chat template; servers
    /// that do not know it ignore it, and one that rejects it has it removed by the adaptive retry.
    /// </summary>
    public const string SelfHostedExtraBody = """{"chat_template_kwargs":{"enable_thinking":false}}""";
}
