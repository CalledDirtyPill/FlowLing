namespace FlowLing.Core.Services;

/// <param name="Text">The text to show.</param>
/// <param name="Warning">
/// None for a validated translation. Otherwise the heuristic check the output still failed after correction;
/// only callers that opt in (the ball quick popup) receive such results, and the UI should say so.
/// </param>
public sealed record TranslationOutcome(
    string Text,
    TranslationValidationFailureCode Warning = TranslationValidationFailureCode.None)
{
    public bool IsUnverified => Warning != TranslationValidationFailureCode.None;

    /// <summary>The source looked like it needed no translation (unchanged or nearly identical output).</summary>
    public bool LooksAlreadyTranslated => Warning is
        TranslationValidationFailureCode.UnchangedSource or
        TranslationValidationFailureCode.SuspiciouslySimilar;
}
