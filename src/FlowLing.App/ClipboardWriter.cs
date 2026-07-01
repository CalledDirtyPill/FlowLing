using System.Runtime.InteropServices;
using System.Windows;

namespace FlowLing.App;

internal static class ClipboardWriter
{
    private const int RetryCount = 8;
    private const int RetryDelayMs = 25;

    public static bool TrySetText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        for (var attempt = 0; attempt < RetryCount; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (ExternalException)
            {
                Thread.Sleep(RetryDelayMs);
            }
        }

        return false;
    }
}
