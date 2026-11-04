using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowLing.Core.Engines;
using FlowLing.Core.Models;
using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Engines;

public class OpenAICompatibilityTests
{
    private static JsonObject Body(EngineConfig config, EngineCompatibility? compatibility = null) =>
        OpenAIEngine.CreateRequestBody(
            config,
            new TranslationRequest("hello", "", "Chinese", "prompt", MaxOutputTokens: 200),
            compatibility);

    [Fact]
    public void ExtraBody_OverridesDefaults_AndNullRemovesField()
    {
        var config = new EngineConfig
        {
            Model = "m",
            ExtraBody = """{"temperature":null,"top_p":0.5,"response_format":null}"""
        };

        var body = Body(config);

        Assert.False(body.ContainsKey("temperature"));
        Assert.False(body.ContainsKey("response_format"));
        Assert.Equal(0.5, body["top_p"]!.GetValue<double>());
        Assert.Equal("m", body["model"]!.GetValue<string>());
    }

    [Fact]
    public void ExtraBody_MergesNestedObjects_AndCannotReplaceMessages()
    {
        var config = new EngineConfig
        {
            Model = "m",
            ProviderPreset = "deepseek",
            ExtraBody = """{"thinking":{"budget":10},"messages":[]}"""
        };

        var body = Body(config);

        Assert.Equal("disabled", body["thinking"]!["type"]!.GetValue<string>());
        Assert.Equal(10, body["thinking"]!["budget"]!.GetValue<int>());
        Assert.Equal(2, body["messages"]!.AsArray().Count);
    }

    [Fact]
    public void Preset_DetectedFromGlmHost_DisablesThinkingAndRaisesTokenFloor()
    {
        var config = new EngineConfig { Model = "glm-4", Endpoint = "https://open.bigmodel.cn/api/paas/v4" };

        var body = Body(config);

        Assert.Equal("disabled", body["thinking"]!["type"]!.GetValue<string>());
        Assert.Equal(1024, body["max_tokens"]!.GetValue<int>());
    }

    [Fact]
    public void CustomPreset_SkipsVendorDefaults_EvenOnKnownHost()
    {
        var config = new EngineConfig
        {
            Id = "deepseek",
            Model = "m",
            Endpoint = "https://api.deepseek.com/v1",
            ProviderPreset = ProviderPresets.CustomId
        };

        Assert.False(Body(config).ContainsKey("thinking"));
    }

    [Fact]
    public void LearnedCompatibility_RenamesMaxTokens_AndRemovesParameters()
    {
        var compatibility = new EngineCompatibility { UseMaxCompletionTokens = true };
        compatibility.RemovedParameters.Add("temperature");

        var body = Body(new EngineConfig { Model = "m" }, compatibility);

        Assert.False(body.ContainsKey("max_tokens"));
        Assert.Equal(200, body["max_completion_tokens"]!.GetValue<int>());
        Assert.False(body.ContainsKey("temperature"));
    }

    [Theory]
    [InlineData("https://api.example.com/v1", "https://api.example.com/v1/")]
    [InlineData("https://api.example.com/v1/", "https://api.example.com/v1/")]
    [InlineData("https://api.example.com/v1/chat/completions", "https://api.example.com/v1/")]
    [InlineData(" https://api.example.com/v1/models ", "https://api.example.com/v1/")]
    public void NormalizeEndpoint_AcceptsCommonPastedForms(string input, string expected)
    {
        Assert.Equal(expected, OpenAIEngine.NormalizeEndpoint(input));
    }

    [Fact]
    public void IsConfigured_LoopbackServerWithoutKey_ReturnsTrue()
    {
        var engine = new OpenAIEngine(new EngineConfig { Model = "local", Endpoint = "http://localhost:1234/v1" });

        Assert.True(engine.IsConfigured);
    }

    [Fact]
    public void TryValidateExtraBody_RejectsNonObjects()
    {
        Assert.True(OpenAIEngine.TryValidateExtraBody(null, out _));
        Assert.True(OpenAIEngine.TryValidateExtraBody("""{"a":1}""", out _));
        Assert.False(OpenAIEngine.TryValidateExtraBody("[1]", out _));
        Assert.False(OpenAIEngine.TryValidateExtraBody("{oops", out _));
    }

    [Theory]
    [InlineData(
        """{"error":{"message":"Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead.","param":"max_tokens"}}""",
        RequestAdjustmentKind.UseMaxCompletionTokens, "max_tokens")]
    [InlineData(
        """{"error":{"message":"Unsupported value: 'temperature' does not support 0 with this model. Only the default (1) value is supported."}}""",
        RequestAdjustmentKind.RemoveParameter, "temperature")]
    [InlineData(
        """{"error":{"message":"This response_format type is unavailable now"}}""",
        RequestAdjustmentKind.RemoveParameter, "response_format")]
    [InlineData(
        """{"detail":[{"msg":"Extra inputs are not permitted","loc":["body","thinking"]}]}""",
        RequestAdjustmentKind.RemoveParameter, "thinking")]
    public void ErrorAnalyzer_RecognisesCommonProviderRejections(string error, RequestAdjustmentKind kind, string parameter)
    {
        var request = Body(new EngineConfig { Model = "m", ProviderPreset = "deepseek" });

        var adjustment = ProviderErrorAnalyzer.Analyze(HttpStatusCode.BadRequest, error, request);

        Assert.Equal(new RequestAdjustment(kind, parameter), adjustment);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":{"message":"Invalid API key"}}""")]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"message":"Model Not Exist"}}""")]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"message":"Invalid model 'foo'"}}""")]
    public void ErrorAnalyzer_LeavesUnfixableErrorsAlone(HttpStatusCode status, string error)
    {
        var request = Body(new EngineConfig { Model = "m" });

        Assert.Null(ProviderErrorAnalyzer.Analyze(status, error, request));
    }

    [Fact]
    public async Task Translate_RetriesWithoutRejectedParameter_AndRemembersIt()
    {
        var handler = new ScriptedHandler(
            (HttpStatusCode.BadRequest, """{"error":{"message":"Unsupported parameter: 'temperature' is not supported with this model."}}"""),
            (HttpStatusCode.OK, Success),
            (HttpStatusCode.OK, Success));
        var store = new InMemoryEngineCompatibilityStore();
        var config = new EngineConfig { Model = "m", ApiKey = "k", Endpoint = "https://api.example.com/v1" };

        using (var engine = new OpenAIEngine(config, store, handler))
        {
            var result = await engine.Translate(new TranslationRequest("hi", "", "zh", "p"), CancellationToken.None);
            Assert.Equal("ok", result.Content);
        }

        Assert.Contains("\"temperature\"", handler.Requests[0]);
        Assert.DoesNotContain("\"temperature\"", handler.Requests[1]);
        Assert.Contains("temperature", store.Get(EngineCompatibility.KeyFor(config))!.RemovedParameters);

        using (var engine = new OpenAIEngine(config, store, handler))
            await engine.Translate(new TranslationRequest("hi", "", "zh", "p"), CancellationToken.None);

        Assert.Equal(3, handler.Requests.Count);
        Assert.DoesNotContain("\"temperature\"", handler.Requests[2]);
    }

    [Fact]
    public async Task Translate_UnfixableError_ThrowsWithProviderMessage()
    {
        var handler = new ScriptedHandler((HttpStatusCode.Unauthorized, """{"error":{"message":"Invalid API key"}}"""));
        using var engine = new OpenAIEngine(new EngineConfig { Model = "m", ApiKey = "k" }, null, handler);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            engine.Translate(new TranslationRequest("hi", "", "zh", "p"), CancellationToken.None));

        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.Contains("Invalid API key", ex.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void ParseModelIds_ReadsOpenAiAndOllamaShapes()
    {
        Assert.Equal(
            new[] { "a-model", "b-model" },
            EngineProbe.ParseModelIds("""{"object":"list","data":[{"id":"b-model"},{"id":"a-model"}]}""", "data", "id"));
        Assert.Equal(
            new[] { "qwen2.5:7b" },
            EngineProbe.ParseModelIds("""{"models":[{"name":"qwen2.5:7b"}]}""", "models", "name"));
        Assert.Empty(EngineProbe.ParseModelIds("""{"unexpected":true}""", "data", "id"));
    }

    [Fact]
    public void FileStore_PersistsAcrossInstances()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flowling-compat-{Guid.NewGuid():N}.json");
        try
        {
            var compatibility = new EngineCompatibility { UseMaxCompletionTokens = true };
            compatibility.RemovedParameters.Add("thinking");
            new FileEngineCompatibilityStore(path).Set("key", compatibility);

            var loaded = new FileEngineCompatibilityStore(path).Get("key");

            Assert.NotNull(loaded);
            Assert.True(loaded!.UseMaxCompletionTokens);
            Assert.Contains("thinking", loaded.RemovedParameters);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private const string Success = """{"choices":[{"finish_reason":"stop","message":{"content":"ok"}}]}""";

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _responses;
        public List<string> Requests { get; } = new();

        public ScriptedHandler(params (HttpStatusCode, string)[] responses)
        {
            _responses = new Queue<(HttpStatusCode, string)>(responses);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            var (status, body) = _responses.Dequeue();
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }
}
