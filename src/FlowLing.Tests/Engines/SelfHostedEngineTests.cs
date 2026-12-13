using FlowLing.Core;
using FlowLing.Core.Engines;
using FlowLing.Core.Models;
using Xunit;

namespace FlowLing.Tests.Engines;

public class SelfHostedEngineTests
{
    [Theory]
    [InlineData("http://127.0.0.1:8080/v1", true)]
    [InlineData("http://localhost:11434/v1", true)]
    [InlineData("http://192.168.1.20:8000/v1", true)]
    [InlineData("http://10.0.0.5/v1", true)]
    [InlineData("http://172.20.3.4:8080/v1", true)]
    [InlineData("http://gpu-box:8080/v1", true)]
    [InlineData("http://studio.local:1234/v1", true)]
    [InlineData("https://api.deepseek.com/v1", false)]
    [InlineData("https://172.32.0.1/v1", false)]
    [InlineData("not a url", false)]
    public void Self_hosted_endpoints_are_recognised(string endpoint, bool expected)
    {
        Assert.Equal(expected, ProviderPresets.IsSelfHostedEndpoint(endpoint));
    }

    [Fact]
    public void Self_hosted_requests_turn_thinking_off_through_the_chat_template()
    {
        var body = OpenAIEngine.CreateRequestBody(
            new EngineConfig { Id = "qwen4", Endpoint = "http://127.0.0.1:8080/v1", Model = "m", ProviderPreset = "custom" },
            "system", "text");

        Assert.False(body["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
    }

    [Fact]
    public void Cloud_requests_do_not_get_the_chat_template_switch()
    {
        var body = OpenAIEngine.CreateRequestBody(
            new EngineConfig { Id = "deepseek", Endpoint = "https://api.deepseek.com/v1", Model = "m" },
            "system", "text");

        Assert.False(body.ContainsKey("chat_template_kwargs"));
    }

    [Fact]
    public void User_extra_body_can_turn_thinking_back_on_or_drop_the_switch()
    {
        var on = OpenAIEngine.CreateRequestBody(
            new EngineConfig { Id = "a", Endpoint = "http://127.0.0.1:8080/v1", Model = "m",
                ExtraBody = """{"chat_template_kwargs":{"enable_thinking":true}}""" },
            "system", "text");
        var dropped = OpenAIEngine.CreateRequestBody(
            new EngineConfig { Id = "b", Endpoint = "http://127.0.0.1:8080/v1", Model = "m",
                ExtraBody = """{"chat_template_kwargs":null}""" },
            "system", "text");

        Assert.True(on["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        Assert.False(dropped.ContainsKey("chat_template_kwargs"));
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080", "http://127.0.0.1:8080/v1")]
    [InlineData("http://localhost:11434/", "http://localhost:11434/v1")]
    [InlineData("http://127.0.0.1:8080/v1", null)]
    [InlineData("https://open.bigmodel.cn/api/paas/v4", null)]
    [InlineData("", null)]
    public void Bare_hosts_are_retried_under_v1(string endpoint, string? expected)
    {
        Assert.Equal(expected, EngineProbe.WithV1(endpoint));
    }

    [Fact]
    public void Legacy_local_engines_move_to_the_openai_compatible_api()
    {
        var config = new AppConfig
        {
            Engines =
            [
                new EngineConfig { Id = "ollama", Endpoint = "http://localhost:11434", Model = "qwen2.5:7b", IsLocal = true },
                new EngineConfig { Id = "proxy", Endpoint = "http://127.0.0.1:9000/ollama", Model = "x", IsLocal = true },
                new EngineConfig { Id = "cloud", Endpoint = "https://api.deepseek.com/v1", Model = "y" }
            ]
        };

        Assert.True(ConfigManager.NormalizeLegacyOllamaEngines(config));

        Assert.Equal("http://localhost:11434/v1", config.Engines[0].Endpoint);
        Assert.Equal("http://127.0.0.1:9000/ollama", config.Engines[1].Endpoint);
        Assert.All(config.Engines, engine => Assert.False(engine.IsLocal));
        Assert.Equal("https://api.deepseek.com/v1", config.Engines[2].Endpoint);
        Assert.False(ConfigManager.NormalizeLegacyOllamaEngines(config));
    }

    [Fact]
    public void Factory_always_uses_the_openai_compatible_engine()
    {
        using var engine = EngineFactory.Create(new EngineConfig { Id = "x", Endpoint = "http://127.0.0.1:8080/v1", Model = "m", IsLocal = true });

        Assert.IsType<OpenAIEngine>(engine);
        Assert.True(engine.IsLocal);
    }
}
