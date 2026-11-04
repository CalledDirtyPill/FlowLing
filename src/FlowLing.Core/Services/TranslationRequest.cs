namespace FlowLing.Core.Services;

/// <param name="AlternateTargetLanguage">
/// The user's other language (see <see cref="TranslationProtocol"/>): the model may answer in it instead of
/// <paramref name="TargetLanguage"/> when the text is already in the target language. Empty means no switch.
/// </param>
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
    int? MaxOutputTokens = null,
    string AlternateTargetLanguage = "",
    string AlternateTargetLanguageCode = "");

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
