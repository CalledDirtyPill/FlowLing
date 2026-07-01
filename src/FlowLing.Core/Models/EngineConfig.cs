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
}
