namespace FlowLing.Core.Models;

public enum TextCaptureSource
{
    None,
    UiAutomation,
    Clipboard
}

public sealed record TextCaptureResult(string Text, TextCaptureSource Source)
{
    public bool UsedClipboardFallback => Source == TextCaptureSource.Clipboard;

    /// <summary>
    /// UIA worked and authoritatively reported that nothing is selected. An empty capture with this flag
    /// says nothing about whether the application supports UIA, so it must not count as a capture failure.
    /// </summary>
    public bool UiaReportedNoSelection { get; init; }

    public static TextCaptureResult Empty { get; } = new("", TextCaptureSource.None);
}
