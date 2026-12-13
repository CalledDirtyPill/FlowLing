namespace FlowLing.App;

public sealed record TranslationPanelContent(
    string OriginalText,
    string TranslatedText,
    string EngineName);

public sealed record TranslationPresentationDecision(
    bool ShowTranslationInPopup,
    string PopupText,
    TranslationPanelContent Content,
    bool IsTruncatedPreview = false,
    string? Notice = null,
    string? Title = null,
    bool IsExplanation = false);

public static class TranslationPresentation
{
    private const int MaxPopupPreviewChars = 400;

    public static TranslationPresentationDecision Decide(
        string originalText,
        string translatedText,
        int textLengthLimit,
        string engineName,
        string? notice = null)
    {
        var isLong = textLengthLimit > 0 && originalText.Length > textLengthLimit;
        var content = new TranslationPanelContent(originalText, translatedText, engineName);
        var truncated = isLong && translatedText.Length > MaxPopupPreviewChars;
        var popupText = truncated
            ? translatedText[..MaxPopupPreviewChars] + "…"
            : translatedText;

        return new TranslationPresentationDecision(
            ShowTranslationInPopup: true,
            PopupText: popupText,
            Content: content,
            IsTruncatedPreview: truncated,
            Notice: notice);
    }
}
