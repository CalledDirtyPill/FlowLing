using FlowLing.Core.Models;
using Xunit;

namespace FlowLing.Tests.Services;

public class TextCaptureDiagnosticsTests
{
    [Fact]
    public void ToReport_IncludesProbeResultsAndHints()
    {
        var diagnostics = new TextCaptureDiagnostics
        {
            Timestamp = new DateTimeOffset(2026, 6, 8, 20, 10, 0, TimeSpan.FromHours(8)),
            ForegroundProcessName = "chrome.exe",
            ForegroundWindowTitle = "Example",
            ForegroundElevation = "Normal",
            CurrentProcessElevated = false,
            FastUia = new CaptureProbeResult { Success = false, ElapsedMs = 12 },
            DeepUia = new CaptureProbeResult
            {
                Success = true,
                ElapsedMs = 86,
                Text = "selected text",
                Source = "RouteCache",
                VisitedNodeCount = 12,
                RouteKey = "chrome.exe|Chrome_WidgetWin_1|Pane",
                RouteStatus = "DirectHit",
                RouteMode = "FocusedTextPattern"
            },
            ClipboardFallback = new CaptureProbeResult
            {
                Success = true,
                ElapsedMs = 210,
                Text = "selected text",
                Timings = new Dictionary<string, long>
                {
                    ["WaitForClipboard"] = 180
                }
            },
            FailureHints = ["UIA 深度识别可用。"]
        };

        var report = diagnostics.ToReport();

        Assert.Contains("FlowLing Text Capture Diagnostics", report);
        Assert.Contains("Process: chrome.exe", report);
        Assert.Contains("UIA Fast:", report);
        Assert.Contains("Success: false", report);
        Assert.Contains("UIA Deep:", report);
        Assert.Contains("Text: selected text", report);
        Assert.Contains("Source: RouteCache", report);
        Assert.Contains("VisitedNodes: 12", report);
        Assert.Contains("RouteKey: chrome.exe|Chrome_WidgetWin_1|Pane", report);
        Assert.Contains("RouteStatus: DirectHit", report);
        Assert.Contains("RouteMode: FocusedTextPattern", report);
        Assert.Contains("Timing:", report);
        Assert.Contains("WaitForClipboard: 180ms", report);
        Assert.Contains("UIA 深度识别可用。", report);
    }

    [Fact]
    public void RunDiagnostics_WithNoForegroundWindow_ReturnsEmptyUiaProbes()
    {
        var service = new FlowLing.Core.Services.TextCaptureService();

        var diagnostics = service.RunDiagnostics();

        Assert.False(diagnostics.FastUia.Success);
        Assert.False(diagnostics.DeepUia.Success);
    }

    [Fact]
    public void ToReport_IncludesClipboardStageError()
    {
        var diagnostics = new TextCaptureDiagnostics
        {
            ClipboardFallback = new CaptureProbeResult
            {
                Success = false,
                ElapsedMs = 1623,
                Error = "RestoreClipboard: 所请求的剪贴板操作失败。",
                Timings = new Dictionary<string, long>
                {
                    ["WaitForClipboard"] = 530,
                    ["RestoreClipboard"] = 1088
                }
            }
        };

        var report = diagnostics.ToReport();

        Assert.Contains("Error: RestoreClipboard: 所请求的剪贴板操作失败。", report);
        Assert.Contains("WaitForClipboard: 530ms", report);
        Assert.Contains("RestoreClipboard: 1088ms", report);
    }
}
