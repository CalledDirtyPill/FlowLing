namespace FlowLing.Core.Services;

public sealed record TranslationRequest(
    string SourceText,
    string SourceLanguageHint,
    string TargetLanguage,
    string SystemPrompt,
    TranslationAttempt Attempt = TranslationAttempt.Initial,
    string? PreviousOutput = null,
    TranslationValidationFailureCode? ValidationFailureCode = null,
    string TargetLanguageCode = "",
    TranslationMode Mode = TranslationMode.Quick,
    string? ContextCode = null,
    int? MaxOutputTokens = null);

public enum TranslationAttempt
{
    Initial,
    Correction
}

public enum TranslationMode
{
    Quick,
    MainPanel
}
