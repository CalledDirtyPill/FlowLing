using FlowLing.Core.Models;
using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class PromptManagerTests
{
    private static PromptConfig CreateSampleConfig() => new()
    {
        FlowLingPrompt = "Quick translate prompt",
        MainPanelTranslatePrompt = "Main panel translate prompt",
        ContextOverrides = new Dictionary<string, string>
        {
            ["技术文档"] = "Technical context prompt"
        }
    };

    [Fact]
    public void BuildLanguageDirection_EnglishSource_TargetsChinese()
    {
        var pm = new PromptManager(CreateSampleConfig())
        {
            FirstLanguage = "中文",
            SecondLanguage = "English"
        };

        var (direction, target) = pm.BuildLanguageDirection("hello world");

        Assert.Equal("中文", target);
        Assert.Contains("TARGET_LANGUAGE: 中文", direction);
        Assert.Contains("SOURCE_LANGUAGE_DETECTED: English", direction);
    }

    [Fact]
    public void BuildLanguageDirection_ChineseSource_TargetsEnglish()
    {
        var pm = new PromptManager(CreateSampleConfig())
        {
            FirstLanguage = "中文",
            SecondLanguage = "English"
        };

        var (direction, target) = pm.BuildLanguageDirection("你好世界");

        Assert.Equal("English", target);
        Assert.Contains("TARGET_LANGUAGE: English", direction);
        Assert.Contains("SOURCE_LANGUAGE_DETECTED: Chinese", direction);
    }

    [Fact]
    public void BuildLanguageDirection_ThirdLanguageSource_TargetsFirstLanguage()
    {
        var pm = new PromptManager(CreateSampleConfig())
        {
            FirstLanguage = "中文",
            SecondLanguage = "English"
        };

        var (direction, target) = pm.BuildLanguageDirection("こんにちは");

        Assert.Equal("中文", target);
        Assert.Contains("SOURCE_LANGUAGE_DETECTED: Japanese", direction);
    }

    [Fact]
    public void BuildLanguageDirection_MixedCommandAndChinese_TargetsEnglish()
    {
        var pm = new PromptManager(CreateSampleConfig())
        {
            FirstLanguage = "中文",
            SecondLanguage = "English"
        };

        var (direction, target) = pm.BuildLanguageDirection(
            "dotnet test src\\FlowLing.sln --filter \"TranslateServiceTests\" 通过，10 个测试全绿。");

        Assert.Equal("English", target);
        Assert.Contains("SOURCE_LANGUAGE_DETECTED: Chinese", direction);
        Assert.Contains("Preserve commands", direction);
    }

    [Theory]
    [InlineData("已合并进 feature/token-cost-optimization")]
    [InlineData("PR 已经 merge 了，但是 CI pipeline 还在 running")]
    [InlineData("请检查 C:\\src\\FlowLing\\FlowLing.sln before continuing.")]
    public void BuildLanguageDirection_MixedInputMainlyInPrimary_TargetsSecondary(string text)
    {
        var pm = new PromptManager(CreateSampleConfig())
        {
            FirstLanguage = "中文",
            SecondLanguage = "English"
        };

        var (_, target) = pm.BuildLanguageDirection(text);

        Assert.Equal("English", target);
    }

    [Fact]
    public void BuildLanguageDirection_ShortPrimaryTextAndLongSecondaryText_TargetsPrimary()
    {
        var pm = new PromptManager(CreateSampleConfig())
        {
            FirstLanguage = "中文",
            SecondLanguage = "English"
        };

        var (_, target) = pm.BuildLanguageDirection(
            "注意: this response contains a much longer explanation written in the secondary language.");

        // Regression: one primary-language word used to send mostly English text to English.
        Assert.Equal("中文", target);
    }

    [Fact]
    public void BuildLanguageDirection_MixedInputMainlyInSecondary_TargetsPrimary()
    {
        var pm = new PromptManager(CreateSampleConfig())
        {
            FirstLanguage = "中文",
            SecondLanguage = "English"
        };

        var (_, target) = pm.BuildLanguageDirection("这个 API returns an empty response when timeout occurs.");

        Assert.Equal("中文", target);
    }

    [Fact]
    public void BuildLanguageDirection_PureSecondaryText_TargetsPrimary()
    {
        var pm = new PromptManager(CreateSampleConfig())
        {
            FirstLanguage = "中文",
            SecondLanguage = "English"
        };

        var (_, target) = pm.BuildLanguageDirection("This response is written only in the secondary language.");

        Assert.Equal("中文", target);
    }

    [Fact]
    public void BuildLanguageDirection_WhenPrimaryAndSecondaryAreReversed_UsesPrimaryEvidence()
    {
        var pm = new PromptManager(CreateSampleConfig())
        {
            FirstLanguage = "English",
            SecondLanguage = "中文"
        };

        var (_, target) = pm.BuildLanguageDirection("Please 检查 the response payload.");

        Assert.Equal("中文", target);
    }

    [Fact]
    public void DetectLanguage_IgnoresProtectedCommandText()
    {
        var language = PromptManager.DetectLanguage(
            "dotnet test src\\FlowLing.sln --filter \"TranslateServiceTests\" 通过，10 个测试全绿。");

        Assert.Equal("Chinese", language);
    }

    [Fact]
    public void DetectLanguage_LatinText_ReturnsEnglish()
    {
        Assert.Equal("English", PromptManager.DetectLanguage("This is a test."));
    }

    [Fact]
    public void DetectLanguage_MostlyLatinTextWithQuotedChinesePhrase_ReturnsEnglish()
    {
        var text = "includes double-click etc, but \"按打包标准\" maybe at least structural verification. Could run with --help?";

        Assert.Equal("English", PromptManager.DetectLanguage(text));
    }

    [Fact]
    public void DetectLanguage_CjkText_ReturnsChinese()
    {
        Assert.Equal("Chinese", PromptManager.DetectLanguage("这是一个测试。"));
    }

    [Fact]
    public void DetectLanguage_AccentedLatinText_UsesEnglishScriptFallback()
    {
        Assert.Equal(
            "English",
            PromptManager.DetectLanguage("Ceci est déjà une phrase française complète."));
    }

    [Fact]
    public void DetectLanguage_KanjiOnlyText_UsesCjkFallback()
    {
        Assert.Equal("Chinese", PromptManager.DetectLanguage("東京都新宿区"));
    }

    [Fact]
    public void BuildLanguageDirection_DoesNotProtectOrdinaryQuotedNaturalLanguage()
    {
        var pm = new PromptManager(CreateSampleConfig());

        var (direction, _) = pm.BuildLanguageDirection("includes double-click etc, but \"按打包标准\" maybe at least structural verification.");

        Assert.Contains("Quoted natural language must still be translated", direction);
        Assert.DoesNotContain("quoted test names", direction);
    }

    [Fact]
    public void BuildLanguageDirection_RealMixedDiagnosticTextWithPrimaryQuote_TargetsPrimary()
    {
        var pm = new PromptManager(CreateSampleConfig())
        {
            FirstLanguage = "中文",
            SecondLanguage = "英语"
        };

        var (direction, target) = pm.BuildLanguageDirection(
            "includes double-click etc, but we can maybe not launch GUI? But \"按打包标准\" maybe at least structural verification.");

        Assert.Equal("中文", target);
        Assert.Contains("SOURCE_LANGUAGE_DETECTED: English", direction);
    }

    [Fact]
    public void CreateQuickTranslationRequest_UsesKindProtocolAndOffersTheOtherLanguage()
    {
        var pm = new PromptManager(CreateSampleConfig())
        {
            FirstLanguage = "中文",
            SecondLanguage = "English"
        };

        var request = pm.CreateQuickTranslationRequest("hello world");

        Assert.Equal("zh", request.TargetLanguageCode);
        Assert.Equal("en", request.AlternateTargetLanguageCode);
        Assert.Equal(TranslationMode.Quick, request.Mode);
        Assert.Contains("\"kind\":\"translation|untranslatable\"", request.SystemPrompt);
        Assert.Contains("\"text\":\"...\"", request.SystemPrompt);
        Assert.DoesNotContain("sourceLanguage", request.SystemPrompt);
        Assert.DoesNotContain("targetLanguage", request.SystemPrompt);
        Assert.DoesNotContain("USER_PRIMARY_LANGUAGE", request.SystemPrompt);
        Assert.DoesNotContain("SOURCE_LANGUAGE_DETECTED", request.SystemPrompt);
        Assert.True(
            request.SystemPrompt.IndexOf("Quick translate prompt", StringComparison.Ordinal) <
            request.SystemPrompt.IndexOf("Return JSON only", StringComparison.Ordinal));
    }

    [Fact]
    public void CreateMainPanelTranslationRequest_UsesContextCodeWithoutDynamicLanguagePrompt()
    {
        var pm = new PromptManager(CreateSampleConfig())
        {
            FirstLanguage = "中文",
            SecondLanguage = "English"
        };

        var request = pm.CreateMainPanelTranslationRequest("hello world", "技术文档");

        Assert.Equal("zh", request.TargetLanguageCode);
        Assert.Equal(TranslationMode.MainPanel, request.Mode);
        Assert.Equal("technical", request.ContextCode);
        Assert.DoesNotContain("English", request.SystemPrompt);
        Assert.DoesNotContain("中文", request.SystemPrompt);
    }

}
