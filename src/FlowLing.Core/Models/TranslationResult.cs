namespace FlowLing.Core.Models;

public class TranslationResult
{
    public string OriginalText { get; set; } = "";
    public string TranslatedMarkdown { get; set; } = "";
    public string EngineId { get; set; } = "";
    public string? Context { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
