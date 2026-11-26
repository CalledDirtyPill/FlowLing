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
    public void Validate_SameScriptTargetWithOnlyPunctuationChanged_ReturnsSuspiciouslySimilar()
    {
        var result = TranslationResultValidator.Validate(
            "This is a long sentence that should be translated.",
            "French",
            Parsed("This is a long sentence that should be translated!", "French"));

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

    [Theory]
    // Regression: these correct answers are over 92% similar to their source and used to be rejected.
    [InlineData("这个 API returns an empty response when timeout occurs.", "English", "This API returns an empty response when timeout occurs.")]
    [InlineData("注意: this response contains a much longer explanation written in English.", "English", "Note: this response contains a much longer explanation written in English.")]
    [InlineData("includes double-click etc, but \"按打包标准\" maybe at least structural verification.", "English", "includes double-click etc, but \"by the packaging standard\" maybe at least structural verification.")]
    [InlineData("PR 已经 merge 了，但是 CI pipeline 还在 running，等 build 结束再 deploy", "Chinese", "PR 已经合并了，但是 CI 流水线还在运行，等构建结束再部署")]
    [InlineData("Fix the CI pipeline for the PR build before release.", "Chinese", "发布前修复 PR 构建的 CI pipeline。")]
    public void Validate_MixedLanguageTranslatedIntoTarget_ReturnsValid(string source, string target, string translation)
    {
        var result = TranslationResultValidator.Validate(source, target, Parsed(translation, target));

        Assert.True(result.IsValid, result.FailureMessage);
    }

    [Theory]
    [InlineData("PR 已经 merge 了，但是 CI pipeline 还在 running，等 build 结束再 deploy", "English", "PR 已经 merged，但是 CI pipeline is still running，等 build 结束再 deploy")]
    [InlineData("This API returns an empty response when the request times out.", "Chinese", "This API 返回 an empty response when the request times out.")]
    public void Validate_MixedLanguageMostlyLeftUntranslated_ReturnsUntranslatedContent(string source, string target, string translation)
    {
        var result = TranslationResultValidator.Validate(source, target, Parsed(translation, target));

        Assert.False(result.IsValid);
        Assert.Equal(TranslationValidationFailureCode.UntranslatedContent, result.FailureCode);
    }

    [Fact]
    public void Validate_UnknownTargetLanguage_SkipsScriptChecks()
    {
        var result = TranslationResultValidator.Validate("hello", "", Parsed("你好", ""));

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
