using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class StructuredTranslationOutputTests
{
    [Fact]
    public void Parse_JsonObject_ReturnsTranslationField()
    {
        var result = StructuredTranslationOutput.Parse(
            "{\"translation\":\"你好世界\",\"sourceLanguage\":\"English\",\"targetLanguage\":\"Chinese\"}");

        Assert.Equal("你好世界", result);
    }

    [Fact]
    public void Parse_FencedJsonObject_ReturnsTranslationField()
    {
        var result = StructuredTranslationOutput.Parse(
            "```json\n{\"translation\":\"你好世界\"}\n```");

        Assert.Equal("你好世界", result);
    }

    [Fact]
    public void Parse_LegacyPlainText_ReturnsTrimmedText()
    {
        var result = StructuredTranslationOutput.Parse("  你好世界  ");

        Assert.Equal("你好世界", result);
    }

    [Fact]
    public void Analyze_JsonObject_ReturnsLanguageMetadata()
    {
        var result = StructuredTranslationOutput.Analyze(
            "{\"translation\":\"你好\",\"sourceLanguage\":\"English\",\"targetLanguage\":\"Chinese\"}");

        Assert.Equal(StructuredTranslationParseKind.StrictJson, result.ParseKind);
        Assert.Equal("English", result.SourceLanguage);
        Assert.Equal("Chinese", result.TargetLanguage);
    }

    [Fact]
    public void Analyze_FencedJson_ReturnsFencedJsonParseKind()
    {
        var result = StructuredTranslationOutput.Analyze(
            "```json\n{\"translation\":\"你好\"}\n```");

        Assert.Equal(StructuredTranslationParseKind.FencedJson, result.ParseKind);
    }

    [Fact]
    public void Analyze_JsonWithoutTranslation_ReturnsInvalid()
    {
        var result = StructuredTranslationOutput.Analyze(
            "{\"targetLanguage\":\"Chinese\"}");

        Assert.Equal(StructuredTranslationParseKind.Invalid, result.ParseKind);
        Assert.Equal("", result.Translation);
        Assert.False(result.TranslationFieldFound);
    }
}
