using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class TranslationResultValidatorTests
{
    [Fact]
    public void Validate_UnchangedNaturalLanguage_ReturnsUnchangedSource()
    {
        var result = TranslationResultValidator.Validate(
            "This should be translated.",
            "Chinese",
            Parsed("This should be translated.", "Chinese"));

        Assert.False(result.IsValid);
        Assert.Equal(TranslationValidationFailureCode.UnchangedSource, result.FailureCode);
    }

    [Fact]
    public void Validate_ChineseTranslation_ReturnsValid()
    {
        var result = TranslationResultValidator.Validate(
            "This should be translated.",
            "Chinese",
            Parsed("这段文字应该被翻译。", "Chinese"));

        Assert.True(result.IsValid);
        Assert.Equal(TranslationValidationFailureCode.None, result.FailureCode);
    }

    [Fact]
    public void Validate_EmptyTranslation_ReturnsEmptyTranslation()
    {
        var result = TranslationResultValidator.Validate(
            "hello",
            "Chinese",
            Parsed("", "Chinese"));

        Assert.Equal(TranslationValidationFailureCode.EmptyTranslation, result.FailureCode);
    }

    [Fact]
    public void Validate_InvalidParse_ReturnsStructuredOutputInvalid()
    {
        var result = TranslationResultValidator.Validate(
            "hello",
            "Chinese",
            StructuredTranslationParseResult.Invalid());

        Assert.Equal(TranslationValidationFailureCode.StructuredOutputInvalid, result.FailureCode);
    }

    [Fact]
    public void Validate_TargetMetadataMismatch_ReturnsMismatch()
    {
        var result = TranslationResultValidator.Validate(
            "hello",
            "Chinese",
            Parsed("bonjour", "French"));

        Assert.Equal(TranslationValidationFailureCode.TargetMetadataMismatch, result.FailureCode);
    }

    [Theory]
    [InlineData("https://example.com/docs")]
    [InlineData("C:\\Tools\\FlowLing.exe")]
    [InlineData("git")]
    [InlineData("OpenAI")]
    public void Validate_UntranslatableTokenUnchanged_ReturnsValid(string text)
    {
        var result = TranslationResultValidator.Validate(text, "Chinese", Parsed(text, "Chinese"));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void Validate_OnlyPunctuationChanged_ReturnsSuspiciouslySimilar()
    {
        var result = TranslationResultValidator.Validate(
            "This is a long sentence that should be translated.",
            "Chinese",
            Parsed("This is a long sentence that should be translated!", "Chinese"));

        Assert.False(result.IsValid);
        Assert.Equal(TranslationValidationFailureCode.SuspiciouslySimilar, result.FailureCode);
    }

    [Fact]
    public void Validate_ChineseTargetWithoutCjk_ReturnsTargetScriptMissing()
    {
        var result = TranslationResultValidator.Validate(
            "This is a sufficiently long sentence for translation.",
            "Chinese",
            Parsed("Ceci est une phrase suffisamment longue.", "Chinese"));

        Assert.False(result.IsValid);
        Assert.Equal(TranslationValidationFailureCode.TargetScriptMissing, result.FailureCode);
    }

    [Fact]
    public void Validate_TranslatedTextWithPreservedCommandAndPath_ReturnsValid()
    {
        var result = TranslationResultValidator.Validate(
            "Run dotnet test src\\FlowLing.sln and review the results.",
            "Chinese",
            Parsed("运行 dotnet test src\\FlowLing.sln 并检查结果。", "Chinese"));

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("Russian", "Это корректный перевод.")]
    [InlineData("Arabic", "هذه ترجمة صحيحة.")]
    [InlineData("Korean", "이것은 올바른 번역입니다.")]
    [InlineData("Japanese", "これは正しい翻訳です。")]
    public void Validate_NonLatinTargetWithExpectedScript_ReturnsValid(
        string targetLanguage,
        string translation)
    {
        var result = TranslationResultValidator.Validate(
            "This is a sufficiently long sentence for translation.",
            targetLanguage,
            Parsed(translation, targetLanguage));

        Assert.True(result.IsValid);
    }

    private static StructuredTranslationParseResult Parsed(string translation, string targetLanguage)
    {
        return new StructuredTranslationParseResult(
            translation,
            "English",
            targetLanguage,
            StructuredTranslationParseKind.StrictJson);
    }
}
