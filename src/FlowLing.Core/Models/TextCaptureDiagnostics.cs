using System.Text;

namespace FlowLing.Core.Models;

public sealed class TextCaptureDiagnostics
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public string ForegroundWindowTitle { get; init; } = "";
    public string ForegroundProcessName { get; init; } = "";
    public string ForegroundProcessPath { get; init; } = "";
    public string ForegroundElevation { get; init; } = "Unknown";
    public bool CurrentProcessElevated { get; init; }
    public FocusedElementDiagnostics FocusedElement { get; init; } = new();
    public CaptureProbeResult FastUia { get; init; } = new();
    public CaptureProbeResult DeepUia { get; init; } = new();
    public CaptureProbeResult ClipboardFallback { get; init; } = new();
    public List<string> FailureHints { get; init; } = new();
    public string UiaRouteCacheSummary { get; init; } = "";

    public string ToReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("FlowLing Text Capture Diagnostics");
        sb.AppendLine($"Time: {Timestamp:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"CurrentProcessElevated: {CurrentProcessElevated.ToString().ToLowerInvariant()}");
        sb.AppendLine();
        sb.AppendLine("Foreground:");
        sb.AppendLine($"Process: {ValueOrEmpty(ForegroundProcessName)}");
        sb.AppendLine($"Path: {ValueOrEmpty(ForegroundProcessPath)}");
        sb.AppendLine($"Title: {ValueOrEmpty(ForegroundWindowTitle)}");
        sb.AppendLine($"Elevation: {ForegroundElevation}");
        sb.AppendLine();
        sb.AppendLine("Focused Element:");
        sb.AppendLine($"Hwnd: {FocusedElement.Hwnd}");
        sb.AppendLine($"ClassName: {ValueOrEmpty(FocusedElement.ClassName)}");
        sb.AppendLine($"Name: {ValueOrEmpty(FocusedElement.Name)}");
        sb.AppendLine($"ControlType: {ValueOrEmpty(FocusedElement.ControlType)}");
        sb.AppendLine($"HasTextPattern: {FocusedElement.HasTextPattern.ToString().ToLowerInvariant()}");
        sb.AppendLine($"Error: {ValueOrEmpty(FocusedElement.Error)}");
        sb.AppendLine();
        AppendProbe(sb, "UIA Fast", FastUia);
        AppendProbe(sb, "UIA Deep", DeepUia);
        AppendProbe(sb, "Clipboard Fallback", ClipboardFallback);
        sb.AppendLine("UIA Route Cache (this session):");
        sb.AppendLine(ValueOrEmpty(UiaRouteCacheSummary));
        sb.AppendLine();
        sb.AppendLine("Hints:");
        if (FailureHints.Count == 0)
            sb.AppendLine("- <none>");
        else
            foreach (var hint in FailureHints)
                sb.AppendLine($"- {hint}");

        return sb.ToString();
    }

    private static void AppendProbe(StringBuilder sb, string title, CaptureProbeResult result)
    {
        sb.AppendLine($"{title}:");
        sb.AppendLine($"Success: {result.Success.ToString().ToLowerInvariant()}");
        sb.AppendLine($"Elapsed: {result.ElapsedMs}ms");
        sb.AppendLine($"Source: {ValueOrEmpty(result.Source)}");
        sb.AppendLine($"VisitedNodes: {result.VisitedNodeCount}");
        sb.AppendLine($"RouteKey: {ValueOrEmpty(result.RouteKey)}");
        sb.AppendLine($"RouteStatus: {ValueOrEmpty(result.RouteStatus)}");
        sb.AppendLine($"RouteMode: {ValueOrEmpty(result.RouteMode)}");
        sb.AppendLine($"Text: {FormatText(result.Text)}");
        sb.AppendLine($"Error: {ValueOrEmpty(result.Error)}");
        if (result.Timings.Count > 0)
        {
            sb.AppendLine("Timing:");
            foreach (var timing in result.Timings)
                sb.AppendLine($"  {timing.Key}: {timing.Value}ms");
        }
        sb.AppendLine();
    }

    private static string FormatText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return "<empty>";

        var normalized = text.Replace("\r", "\\r").Replace("\n", "\\n");
        return normalized.Length <= 500 ? normalized : normalized[..500] + "...";
    }

    private static string ValueOrEmpty(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? "<empty>" : value;
    }
}

public sealed class CaptureProbeResult
{
    public bool Success { get; init; }
    public long ElapsedMs { get; init; }
    public string Source { get; init; } = "";
    public int VisitedNodeCount { get; init; }
    public string RouteKey { get; init; } = "";
    public string RouteStatus { get; init; } = "";
    public string RouteMode { get; init; } = "";
    public string Text { get; init; } = "";
    public string Error { get; init; } = "";
    public Dictionary<string, long> Timings { get; init; } = new();
}

public sealed class FocusedElementDiagnostics
{
    public string Hwnd { get; init; } = "<empty>";
    public string ClassName { get; init; } = "";
    public string Name { get; init; } = "";
    public string ControlType { get; init; } = "";
    public bool HasTextPattern { get; init; }
    public string Error { get; init; } = "";
}
