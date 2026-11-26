using FlowLing.Core;
using FlowLing.Core.Models;
using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class TranslationProtocolTests
{
    [Fact]
    public void Parser_reads_v2_kind_target_and_text()
    {
        var parsed = StructuredTranslationOutput.Analyze(
            "{\"kind\":\"untranslatable\",\"target\":\"zh-CN\",\"text\":\" GetSelectedText \"}");

        Assert.Equal(StructuredTranslationParseKind.StrictJson, parsed.ParseKind);
        Assert.Equal(TranslationResultKind.Untranslatable, parsed.Kind);
        Assert.Equal("zh-CN", parsed.TargetLanguage);
        Assert.Equal("GetSelectedText", parsed.Translation);
    }

    [Fact]
    public void Parser_still_reads_v1_translation_field()
    {
        var parsed = StructuredTranslationOutput.Analyze("{\"translation\":\"你好\",\"targetLanguage\":\"Chinese\"}");

        Assert.Equal("你好", parsed.Translation);
        Assert.Equal("Chinese", parsed.TargetLanguage);
        Assert.Equal(TranslationResultKind.Translation, parsed.Kind);
    }

    [Fact]
    public void Unknown_kind_is_treated_as_a_translation()
    {
        var parsed = StructuredTranslationOutput.Analyze("{\"kind\":\"explanation\",\"text\":\"x\"}");

        Assert.Equal(TranslationResultKind.Translation, parsed.Kind);
    }

    [Fact]
    public void User_content_carries_target_alternate_and_context_but_the_system_prompt_stays_fixed()
    {
        var request = new TranslationRequest("hello", "", "Chinese", "style\n\n" + TranslationProtocol.SystemPrompt,
            TargetLanguageCode: "zh", Mode: TranslationMode.MainPanel, ContextCode: "technical",
            AlternateTargetLanguage: "English", AlternateTargetLanguageCode: "en");

        var content = TranslationProtocol.BuildUserContent(request);

        Assert.StartsWith("target=zh; mode=fine; alt=en; context=technical\n", content);
        Assert.EndsWith("text=\"hello\"", content);
        // Request-specific values never leak into the fixed (prompt-cache friendly) system prompt.
        Assert.DoesNotContain("target=zh", TranslationProtocol.SystemPrompt);
        Assert.DoesNotContain("alt=en", TranslationProtocol.SystemPrompt);
    }

    [Fact]
    public void Correction_prompt_for_an_echo_names_the_languages_to_use()
    {
        var request = new TranslationRequest("hello", "", "Chinese", TranslationProtocol.SystemPrompt,
            TargetLanguageCode: "zh", AlternateTargetLanguageCode: "en");

        var prompt = TranslationProtocol.BuildCorrectionPrompt(
            TranslationProtocol.SystemPrompt, TranslationValidationFailureCode.UnchangedSource, request);

        Assert.StartsWith(TranslationProtocol.SystemPrompt, prompt);
        Assert.Contains("translate it into zh (or en if the text is mostly zh)", prompt);
    }

    [Fact]
    public void Legacy_default_prompts_that_contradict_json_are_migrated()
    {
        var prompts = new PromptConfig
        {
            FlowLingPrompt = "You are a translator. Translate the following text concisely and accurately. Reply with ONLY the translation, no explanations.",
            MainPanelTranslatePrompt = "You are a professional translator. Translate the following text accurately and naturally. Output in Markdown format. When there are multiple valid interpretations for different domains, list them under appropriate headings.",
            ContextOverrides = new Dictionary<string, string>
            {
                ["技术文档"] = "You are a technical translator. Use precise technical terminology appropriate for software and documentation. Output in Markdown.",
                ["自定义"] = "My own prompt. Output in Markdown."
            }
        };

        Assert.True(ConfigManager.NormalizeLegacyPrompts(prompts));

        Assert.Equal("Translate concisely and accurately.", prompts.FlowLingPrompt);
        Assert.Equal("Translate accurately and naturally using professional language.", prompts.MainPanelTranslatePrompt);
        Assert.Equal("Use precise technical terminology appropriate for software and documentation.", prompts.ContextOverrides["技术文档"]);
        Assert.Equal("My own prompt. Output in Markdown.", prompts.ContextOverrides["自定义"]);
        Assert.False(ConfigManager.NormalizeLegacyPrompts(prompts));
    }
}
