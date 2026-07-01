using FlowLing.Core.Models;
using Xunit;

namespace FlowLing.Tests.Services;

public class TextCaptureSourceTests
{
    [Fact]
    public void Capture_result_can_distinguish_clipboard_from_uia()
    {
        var uia = new TextCaptureResult("source", TextCaptureSource.UiAutomation);
        var clipboard = new TextCaptureResult("source", TextCaptureSource.Clipboard);

        Assert.False(uia.UsedClipboardFallback);
        Assert.True(clipboard.UsedClipboardFallback);
    }
}
