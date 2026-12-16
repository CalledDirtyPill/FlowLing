namespace FlowLing.Core.Services;

/// <param name="Text">The text to show.</param>
/// <param name="Warning">
/// None for a validated result. Otherwise the heuristic check the output still failed; only callers that opt
/// in (the ball quick popup) receive such results, and the UI should say so.
/// </param>
/// <param name="Kind">
/// <see cref="TranslationResultKind.Untranslatable"/> when the model declared that nothing needed translating
/// and returned the source unchanged (protocol v2).
/// </param>
public sealed record TranslationOutcome(
    string Text,
    TranslationValidationFailureCode Warning = TranslationValidationFailureCode.None,
    TranslationResultKind Kind = TranslationResultKind.Translation)
{
    public bool IsUnverified => Warning != TranslationValidationFailureCode.None;

    /// <summary>The text was too long for one answer; only its beginning is translated.</summary>
    public bool IsIncomplete => Warning == TranslationValidationFailureCode.OutputTruncated;

    /// <summary>The source needs no translation: declared by the model, or the output was (nearly) unchanged.</summary>
    public bool LooksAlreadyTranslated =>
        Kind == TranslationResultKind.Untranslatable ||
        Warning is TranslationValidationFailureCode.UnchangedSource or TranslationValidationFailureCode.SuspiciouslySimilar;
}

/// <summary>A translation that is still being written.</summary>
/// <param name="Text">Everything received so far in this attempt.</param>
/// <param name="IsRetry">The first answer failed the checks; this is the second attempt.</param>
public sealed record TranslationProgress(string Text, bool IsRetry);
