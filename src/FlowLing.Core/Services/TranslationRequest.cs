namespace FlowLing.Core.Services;

/// <param name="AlternateTargetLanguage">
/// The user's other language (see <see cref="TranslationProtocol"/>): the model may answer in it instead of
/// <paramref name="TargetLanguage"/> when the text is already in the target language. Empty means no switch.
/// </param>
/// <param name="SyncSource">
/// <see cref="TranslationMode.SourceSync"/> only: the source piece to update. <see cref="SourceText"/> then
/// holds the edited translation and <see cref="TargetLanguage"/> the language of the source.
/// </param>
/// <param name="SyncPreviousTranslation">SourceSync only: the translation of the piece before the edit.</param>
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
    string AlternateTargetLanguageCode = "",
    string? SyncSource = null,
    string? SyncPreviousTranslation = null);

public enum TranslationAttempt
{
    Initial,
    Correction
}

public enum TranslationMode
{
    Quick,
    MainPanel,
    /// <summary>Update the source after the user edited its translation (see <see cref="SourceSyncPlan"/>).</summary>
    SourceSync
}
