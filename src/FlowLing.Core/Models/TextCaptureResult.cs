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

    public static TextCaptureResult Empty { get; } = new("", TextCaptureSource.None);
}
