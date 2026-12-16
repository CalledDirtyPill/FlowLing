namespace FlowLing.Core.Services;

public sealed class TranslationValidationException : Exception
{
    public const string DefaultMessageCode = "Errors.Translation.InvalidResult";

    public const string TruncatedMessageCode = "Errors.Translation.OutputTruncated";

    public string MessageCode => SecondFailureCode == TranslationValidationFailureCode.OutputTruncated
        ? TruncatedMessageCode
        : DefaultMessageCode;
    public TranslationValidationFailureCode FirstFailureCode { get; }
    public TranslationValidationFailureCode SecondFailureCode { get; }

    public TranslationValidationException(
        TranslationValidationFailureCode firstFailureCode,
        TranslationValidationFailureCode secondFailureCode)
        : base("Translation result validation failed.")
    {
        FirstFailureCode = firstFailureCode;
        SecondFailureCode = secondFailureCode;
    }
}
