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
/// <param name="ExplainApp">Explain only: the kind of app the text was selected in (ide, terminal, browser...).</param>
/// <param name="ExplainContext">Explain only: nearby text that helps pick the right meaning, when available.</param>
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
    int? MaxOutputTokens = null,
    string AlternateTargetLanguage = "",
    string AlternateTargetLanguageCode = "",
    string? SyncSource = null,
    string? SyncPreviousTranslation = null,
    string? ExplainApp = null,
    string? ExplainContext = null);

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
    SourceSync,
    /// <summary>Explain the selected text instead of translating it (see <see cref="ExplainProtocol"/>).</summary>
    Explain
}
