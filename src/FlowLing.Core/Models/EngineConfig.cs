namespace FlowLing.Core.Models;

public class EngineConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Endpoint { get; set; }
    public string? ApiKey { get; set; }
    public string Model { get; set; } = "";
    public bool IsLocal { get; set; }
    public bool UseStructuredOutput { get; set; } = true;

    /// <summary>
    /// Provider preset id (see <c>ProviderPresets</c>). Null means "detect from endpoint";
    /// "custom" means no vendor-specific defaults are applied.
    /// </summary>
    public string? ProviderPreset { get; set; }

    /// <summary>
    /// Optional JSON object merged into the chat/completions request body after the preset defaults.
    /// A property set to null removes that field from the request.
    /// </summary>
    public string? ExtraBody { get; set; }
}
