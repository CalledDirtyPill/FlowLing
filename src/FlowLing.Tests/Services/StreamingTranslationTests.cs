using System.Net;
using System.Net.Http;
using FlowLing.App;
using FlowLing.Core.Engines;
using FlowLing.Core.Models;
using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class StreamingTranslationTests
{
    private const string Good = """{"kind":"translation","target":"zh","text":"你好，世界。"}""";

    private static TranslationRequest Request(int? budget = null) =>
        new("Hello, world.", "", "Chinese", "fixed", TargetLanguageCode: "zh", Mode: TranslationMode.Quick, MaxOutputTokens: budget);

    private static TranslateService Service(ScriptedEngine engine)
    {
        var service = new TranslateService();
        service.RegisterEngine(engine);
        return service;
    }

    [Fact]
    public async Task Progress_carries_only_the_translation_text()
    {
        var progress = new List<TranslationProgress>();

        var outcome = await Service(new ScriptedEngine((Good, "stop")))
            .TranslateWithOutcome(Request(), CancellationToken.None, onProgress: progress.Add);

        Assert.Equal("你好，世界。", outcome.Text);
        Assert.Equal("你好，世界。", progress[^1].Text);
        Assert.All(progress, p => Assert.StartsWith(p.Text, outcome.Text));
        Assert.All(progress, p => Assert.False(p.IsRetry));
    }

    [Fact]
    public async Task Failed_check_announces_the_retry_before_its_text()
    {
        var progress = new List<TranslationProgress>();
        var engine = new ScriptedEngine(
            ("""{"kind":"translation","target":"zh","text":"Hello, world."}""", "stop"), (Good, "stop"));

        var outcome = await Service(engine)
            .TranslateWithOutcome(Request(), CancellationToken.None, onProgress: progress.Add);

        Assert.Equal("你好，世界。", outcome.Text);
        Assert.Equal("", progress.First(p => p.IsRetry).Text);
    }

    [Fact]
    public async Task Answer_cut_at_the_maximum_is_kept_without_a_second_request()
    {
        var engine = new ScriptedEngine(("""{"kind":"translation","target":"zh","text":"你好，世""", "length"));

        var outcome = await Service(engine).TranslateWithOutcome(
            Request(TranslationTokenBudget.DefaultLimit), CancellationToken.None, allowUnverified: true);

        Assert.Equal("你好，世", outcome.Text);
        Assert.True(outcome.IsIncomplete);
        Assert.Equal(1, engine.Calls);
    }

    [Theory]
    [InlineData(null, 4096)]
    [InlineData(16384, 16384)]
    [InlineData(1024, 1024)]
    public async Task Long_text_asks_for_no_more_than_the_models_limit(int? limit, int expected)
    {
        var engine = new ScriptedEngine((Good, "stop")) { OutputTokenLimit = limit };

        await Service(engine).TranslateWithOutcome(Request(40000), CancellationToken.None, allowUnverified: true);

        Assert.Equal(expected, engine.Budgets.Single());
    }

    [Fact]
    public async Task Cut_answer_stays_an_error_for_strict_callers()
    {
        var engine = new ScriptedEngine(("""{"kind":"translation","target":"zh","text":"你好，世""", "length"));

        var error = await Assert.ThrowsAsync<TranslationValidationException>(() => Service(engine).TranslateWithOutcome(
            Request(TranslationTokenBudget.DefaultLimit), CancellationToken.None));
        Assert.Equal(TranslationValidationException.TruncatedMessageCode, error.MessageCode);
    }

    [Fact]
    public void Quick_answer_is_never_shown_in_pieces()
    {
        var time = new ManualTime();
        var shown = new List<string>();
        var reveal = new StreamingReveal(shown.Add, _ => { }, time);

        reveal.Report(new("你", false));
        time.Advance(200);
        reveal.Report(new("你好", false));

        Assert.Empty(shown);
        Assert.False(reveal.HasShown);
    }

    [Fact]
    public void Slow_answer_grows_and_a_retry_keeps_it_on_screen()
    {
        var time = new ManualTime();
        var shown = new List<string>();
        var retries = new List<bool>();
        var reveal = new StreamingReveal(shown.Add, retries.Add, time);

        reveal.Report(new("一", false));
        time.Advance(300);
        reveal.Report(new("一二", false));
        time.Advance(10);
        reveal.Report(new("一二三", false)); // too soon after the last one
        time.Advance(50);
        reveal.Report(new("一二三四", false));
        reveal.Report(new("", true));
        time.Advance(1000);
        reveal.Report(new("五", true));

        Assert.Equal(new[] { "一二", "一二三四" }, shown);
        Assert.Equal(new[] { true }, retries);
    }

    [Fact]
    public async Task Engine_reads_text_usage_and_finish_reason_from_the_stream()
    {
        var sse = """
            : keep-alive

            data: {"choices":[{"delta":{"role":"assistant"}}]}

            data: {"choices":[{"delta":{"content":"你"}}]}

            data: {"choices":[{"delta":{"content":"好"},"finish_reason":"length"}]}

            data: {"choices":[],"usage":{"prompt_tokens":5,"completion_tokens":2,"total_tokens":7}}

            data: [DONE]
            """;
        var deltas = new List<string>();

        using var engine = Engine((HttpStatusCode.OK, sse));
        var response = await engine.TranslateStreaming(Request(), deltas.Add, CancellationToken.None);

        Assert.Equal(new[] { "你", "好" }, deltas);
        Assert.Equal("你好", response.Content);
        Assert.Equal("length", response.FinishReason);
        Assert.Equal(2, response.Usage?.OutputTokens);
    }

    [Fact]
    public async Task Server_that_rejects_streaming_is_asked_without_it()
    {
        var deltas = new List<string>();

        using var engine = Engine(
            (HttpStatusCode.BadRequest, """{"error":{"message":"stream is not supported"}}"""),
            (HttpStatusCode.OK, """{"choices":[{"finish_reason":"stop","message":{"content":"你好"}}]}"""));
        var response = await engine.TranslateStreaming(Request(), deltas.Add, CancellationToken.None);

        Assert.Equal("你好", response.Content);
        Assert.Equal(new[] { "你好" }, deltas);
    }

    [Fact]
    public async Task Error_inside_the_stream_is_reported()
    {
        using var engine = Engine((HttpStatusCode.OK, """data: {"error":{"message":"overloaded"}}"""));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            engine.TranslateStreaming(Request(), _ => { }, CancellationToken.None));
        Assert.Equal("overloaded", error.Message);
    }

    private static OpenAIEngine Engine(params (HttpStatusCode, string)[] responses) =>
        new(new EngineConfig { Name = "t", Endpoint = "https://stream-" + Guid.NewGuid().ToString("N") + ".test/v1", ApiKey = "k", Model = "m" },
            null, new Handler(responses));

    private sealed class Handler((HttpStatusCode Status, string Body)[] responses) : HttpMessageHandler
    {
        private int _next;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var (status, body) = responses[_next++];
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private long _ms = 1;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _ms;
        public void Advance(int ms) => _ms += ms;
    }

    private sealed class ScriptedEngine(params (string Content, string Finish)[] answers) : ITranslateEngine, IStreamingTranslateEngine
    {
        public int Calls { get; private set; }
        public List<int?> Budgets { get; } = new();
        public int? OutputTokenLimit { get; init; }
        public string Name => "Mock";
        public string ProviderId => "mock";
        public string ModelId => "mock-model";
        public bool IsLocal => false;
        public bool IsConfigured => true;

        public Task<TranslationEngineResponse> Translate(TranslationRequest request, CancellationToken ct)
        {
            Budgets.Add(request.MaxOutputTokens);
            var (content, finish) = answers[Calls++];
            return Task.FromResult(new TranslationEngineResponse(content, null, finish));
        }

        public async Task<TranslationEngineResponse> TranslateStreaming(
            TranslationRequest request, Action<string> onDelta, CancellationToken ct)
        {
            var response = await Translate(request, ct);
            foreach (var piece in response.Content.Chunk(7))
                onDelta(new string(piece));
            return response;
        }

        public void Dispose() { }
    }
}
