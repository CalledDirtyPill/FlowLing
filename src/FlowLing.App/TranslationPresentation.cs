namespace FlowLing.App;

public sealed record TranslationPanelContent(
    string OriginalText,
    string TranslatedText,
    string EngineName);

public sealed record TranslationPresentationDecision(
    bool ShowTranslationInPopup,
    string PopupText,
    TranslationPanelContent Content,
    string? Notice = null,
    string? Title = null,
    bool IsExplanation = false);

public static class TranslationPresentation
{
    public static TranslationPresentationDecision Decide(
        string originalText,
        string translatedText,
        string engineName,
        string? notice = null)
    {
        var content = new TranslationPanelContent(originalText, translatedText, engineName);
        return new TranslationPresentationDecision(
            ShowTranslationInPopup: true,
            PopupText: translatedText,
            Content: content,
            Notice: notice);
    }
}
