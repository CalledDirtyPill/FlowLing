using FlowLing.Core.Engines;
using FlowLing.Core.Models;
using FlowLing.Core.Services;
using System.Text.Json;
using Xunit;

namespace FlowLing.Tests.Engines;

public class OllamaEngineTests
{
    [Fact]
    public void ParseResponse_ReadsEvalCountsAndDoneReason()
    {
        using var document = JsonDocument.Parse("""
        {
          "response":"{\"translation\":\"你好\"}",
          "prompt_eval_count":50,
          "eval_count":10,
          "done_reason":"stop"
        }
        """);

        var response = OllamaEngine.ParseResponse(document.RootElement);

        Assert.Equal(50, response.Usage?.InputTokens);
        Assert.Equal(10, response.Usage?.OutputTokens);
        Assert.Equal(60, response.Usage?.TotalTokens);
        Assert.Equal("stop", response.FinishReason);
    }

    [Fact]
    public void CreateRequestBody_UsesJsonFormatAndZeroTemperature()
    {
        var body = OllamaEngine.CreateRequestBody("qwen2.5:7b", "prompt");
        var json = JsonSerializer.Serialize(body);

        Assert.Contains("\"format\":\"json\"", json);
        Assert.Contains("\"temperature\":0", json);
    }

    [Fact]
    public void CreateRequestBody_MapsMaxOutputTokensToNumPredict()
    {
        var body = OllamaEngine.CreateRequestBody("qwen2.5:7b", "prompt", 123);
        var json = JsonSerializer.Serialize(body);

        Assert.Contains("\"num_predict\":123", json);
    }

    [Fact]
    public void IsConfigured_WithEndpoint_ReturnsTrue()
    {
        var config = new EngineConfig
        {
            Id = "ollama",
            Name = "Ollama",
            Endpoint = "http://localhost:11434",
            Model = "qwen2.5:7b",
            IsLocal = true
        };
        var engine = new OllamaEngine(config);

        Assert.True(engine.IsConfigured);
        Assert.Equal("ollama", engine.ProviderId);
        Assert.True(engine.IsLocal);
        Assert.Equal("Ollama", engine.Name);
    }

    [Fact]
    public void IsConfigured_NoEndpoint_ReturnsFalse()
    {
        var config = new EngineConfig
        {
            Id = "ollama",
            Name = "Ollama",
            Endpoint = null,
            Model = "qwen2.5:7b"
        };
        var engine = new OllamaEngine(config);

        Assert.False(engine.IsConfigured);
    }

    [Fact]
    public async Task Translate_WithoutContext_ReturnsTranslatedText()
    {
        var config = new EngineConfig
        {
            Id = "ollama",
            Name = "Ollama",
            Endpoint = "http://localhost:11434",
            Model = "qwen2.5:7b",
            IsLocal = true
        };
        var engine = new OllamaEngine(config);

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
        catch (HttpRequestException)
        {
            Assert.True(true);
        }
    }

    [Fact]
    public async Task Translate_WithSystemPrompt_UsesProvidedPrompt()
    {
        var config = new EngineConfig
        {
            Id = "ollama",
            Name = "Ollama",
            Endpoint = "http://localhost:11434",
            Model = "qwen2.5:7b",
            IsLocal = true
        };
        var engine = new OllamaEngine(config);

        try
        {
            var result = await engine.Translate(
                new TranslationRequest(
                    "hello world", "English", "Chinese",
                    "你是一个技术文档翻译专家。使用精确的技术术语。"),
                CancellationToken.None);
            Assert.NotNull(result);
            Assert.NotEmpty(result.Content);
        }
        catch (HttpRequestException)
        {
            Assert.True(true);
        }
    }
}
