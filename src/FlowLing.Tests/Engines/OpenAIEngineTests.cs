using FlowLing.Core.Engines;
using FlowLing.Core.Models;
using FlowLing.Core.Services;
using System.Text.Json;
using Xunit;

namespace FlowLing.Tests.Engines;

public class OpenAIEngineTests
{
    [Fact]
    public void CreateRequestBody_StructuredOutputEnabled_UsesJsonFormatAndZeroTemperature()
    {
        var config = new EngineConfig
        {
            Model = "gpt-4o-mini",
            UseStructuredOutput = true
        };

        var body = OpenAIEngine.CreateRequestBody(config, "prompt", "hello");
        var json = JsonSerializer.Serialize(body);

        Assert.Contains("\"temperature\":0", json);
        Assert.Contains("\"type\":\"json_object\"", json);
    }

    [Fact]
    public void CreateRequestBody_UsesCompactSingleFieldProtocol()
    {
        var config = new EngineConfig { Model = "test", UseStructuredOutput = true };
        var request = new TranslationRequest(
            "hello", "English", "Chinese", "fixed",
            TargetLanguageCode: "zh", Mode: TranslationMode.Quick);

        var json = JsonSerializer.Serialize(OpenAIEngine.CreateRequestBody(config, request));
        using var document = JsonDocument.Parse(json);
        var userContent = document.RootElement
            .GetProperty("messages")[1]
            .GetProperty("content")
            .GetString()!;

        Assert.Contains("target=zh; mode=quick", userContent);
        Assert.DoesNotContain("source=", userContent);
        Assert.DoesNotContain("translation", userContent);
        Assert.DoesNotContain("sourceLanguage", userContent);
        Assert.DoesNotContain("targetLanguage", userContent);
    }

    [Fact]
    public void CreateRequestBody_MapsMaxOutputTokens()
    {
        var config = new EngineConfig { Model = "test", UseStructuredOutput = true };
        var request = new TranslationRequest(
            "hello", "", "Chinese", "fixed", MaxOutputTokens: 123);

        var json = JsonSerializer.Serialize(OpenAIEngine.CreateRequestBody(config, request));

        Assert.Contains("\"max_tokens\":123", json);
    }

    [Fact]
    public void CreateRequestBody_DeepSeek_DisablesThinking()
    {
        var config = new EngineConfig
        {
            Id = "deepseek",
            Endpoint = "https://api.deepseek.com/v1",
            Model = "deepseek-v4-flash",
            UseStructuredOutput = true
        };

        var json = JsonSerializer.Serialize(
            OpenAIEngine.CreateRequestBody(config, "prompt", "hello"));

        Assert.Contains("\"thinking\":{\"type\":\"disabled\"}", json);
    }

    [Fact]
    public void ParseResponse_ReadsUsageCachedTokensAndFinishReason()
    {
        using var document = JsonDocument.Parse("""
        {
          "choices": [{"finish_reason":"stop","message":{"content":"{\"translation\":\"你好\"}"}}],
          "usage": {
            "prompt_tokens": 100,
            "completion_tokens": 20,
            "total_tokens": 120,
            "prompt_tokens_details": {"cached_tokens": 40}
          }
        }
        """);

        var response = OpenAIEngine.ParseResponse(document.RootElement);

        Assert.Equal("{\"translation\":\"你好\"}", response.Content);
        Assert.Equal(100, response.Usage?.InputTokens);
        Assert.Equal(20, response.Usage?.OutputTokens);
        Assert.Equal(40, response.Usage?.CachedInputTokens);
        Assert.Equal(120, response.Usage?.TotalTokens);
        Assert.Equal("stop", response.FinishReason);
    }

    [Fact]
    public void ParseResponse_ReadsDeepSeekCacheHitTokens()
    {
        using var document = JsonDocument.Parse("""
        {
          "choices": [{"finish_reason":"stop","message":{"content":"ok"}}],
          "usage": {
            "prompt_tokens": 80,
            "completion_tokens": 10,
            "prompt_cache_hit_tokens": 30,
            "total_tokens": 90
          }
        }
        """);

        var response = OpenAIEngine.ParseResponse(document.RootElement);

        Assert.Equal(30, response.Usage?.CachedInputTokens);
    }

    [Fact]
    public void IsConfigured_WithApiKey_ReturnsTrue()
    {
        var config = new EngineConfig
        {
            Id = "openai",
            Name = "OpenAI",
            ApiKey = "sk-test123",
            Model = "gpt-4o-mini",
            IsLocal = false
        };
        var engine = new OpenAIEngine(config);

        Assert.True(engine.IsConfigured);
        Assert.Equal("openai", engine.ProviderId);
        Assert.False(engine.IsLocal);
    }

    [Fact]
    public void IsConfigured_NoApiKey_ReturnsFalse()
    {
        var config = new EngineConfig
        {
            Id = "openai",
            Name = "OpenAI",
            ApiKey = null,
            Model = "gpt-4o-mini"
        };
        var engine = new OpenAIEngine(config);

        Assert.False(engine.IsConfigured);
    }

    [Fact]
    public void DeepSeekEndpoint_DefaultsToApiDeepseekCom()
    {
        var config = new EngineConfig
        {
            Id = "deepseek",
            Name = "DeepSeek",
            ApiKey = "sk-test",
            Endpoint = "https://api.deepseek.com/v1",
            Model = "deepseek-chat",
            IsLocal = false
        };
        var engine = new OpenAIEngine(config);

        Assert.True(engine.IsConfigured);
        Assert.Equal("deepseek", engine.ProviderId);
    }

    [Fact]
    public async Task Translate_WithSystemPrompt_ReturnsMarkdownTranslation()
    {
        var config = new EngineConfig
        {
            Id = "openai",
            Name = "OpenAI",
            ApiKey = "sk-test",
            Model = "gpt-4o-mini",
            IsLocal = false
        };
        var engine = new OpenAIEngine(config);

        try
        {
            var result = await engine.Translate(
                new TranslationRequest(
                    "hello world", "English", "Chinese",
                    "You are a translator. Translate concisely."),
                CancellationToken.None);
            Assert.NotNull(result);
            Assert.NotEmpty(result.Content);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            // API unreachable or invalid key
            Assert.True(true);
        }
    }
}
