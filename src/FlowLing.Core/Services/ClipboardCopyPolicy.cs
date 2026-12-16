namespace FlowLing.Core.Services;

/// <summary>How far a hover may go with a simulated copy when UIA cannot read the selection.</summary>
public enum ClipboardCopyMode
{
    /// <summary>Do not send a copy at all.</summary>
    Never,
    /// <summary>One short attempt: nothing suggests that text is selected, so do not keep the user waiting.</summary>
    Quick,
    /// <summary>Both key variants with the full waits: the user did select something.</summary>
    Full
}

public static class ClipboardCopyPolicy
{
    /// <param name="appCategory">"terminal", "ide" or another category; null when unknown.</param>
    /// <param name="hasSelectionGesture">The user selected something and has not dropped it since.</param>
    public static ClipboardCopyMode Decide(string? appCategory, bool hasSelectionGesture) => appCategory switch
    {
        // Ctrl+C without a selection interrupts the running program, and a gesture is only a good guess.
        "terminal" => ClipboardCopyMode.Never,
        // Editors copy the whole line when nothing is selected, which would translate the wrong text.
        "ide" when !hasSelectionGesture => ClipboardCopyMode.Never,
        _ => hasSelectionGesture ? ClipboardCopyMode.Full : ClipboardCopyMode.Quick
    };
}
