using FlowLing.Core.Engines;
using FlowLing.Core.Models;
using FlowLing.Core.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FlowLing.Tests.Services;

public class TranslateServiceTests
{
    private class MockEngine : ITranslateEngine
    {
        public string Name { get; set; } = "Mock";
        public string ProviderId { get; set; } = "mock";
        public string ModelId { get; set; } = "mock-model";
        public bool IsLocal { get; set; }
        public bool IsConfigured { get; set; } = true;
        public string? Result { get; set; }
        public Queue<string> Results { get; } = new();
        public Queue<TranslationEngineResponse> ResponseResults { get; } = new();
        public int CallCount { get; private set; }
        public List<string> Prompts { get; } = new();
        public List<TranslationRequest> Requests { get; } = new();
        public bool IsDisposed { get; private set; }

        public Task<TranslationEngineResponse> Translate(TranslationRequest request, CancellationToken ct)
        {
            CallCount++;
            Requests.Add(request);
            Prompts.Add(request.SystemPrompt);
            if (ResponseResults.Count > 0)
                return Task.FromResult(ResponseResults.Dequeue());

            var result = Results.Count > 0
                ? Results.Dequeue()
                : Result ?? $"# Translation\n\n{request.SourceText.ToUpper()}";
            return Task.FromResult(new TranslationEngineResponse(result));
        }

        public void Dispose()
        {
            IsDisposed = true;
        }
    }

    [Fact]
    public void RegisterEngine_AddsToRegistry()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };

        service.RegisterEngine(engine);

        Assert.Single(service.GetRegisteredEngines());
        Assert.Equal("mock", service.GetRegisteredEngines().First().ProviderId);
    }

    [Fact]
    public void RegisterEngine_ReplacingSameProvider_DisposesPreviousEngine()
    {
        var service = new TranslateService();
        var oldEngine = new MockEngine { ProviderId = "mock" };
        var newEngine = new MockEngine { ProviderId = "mock" };

        service.RegisterEngine(oldEngine);
        service.RegisterEngine(newEngine);

        Assert.True(oldEngine.IsDisposed);
        Assert.False(newEngine.IsDisposed);
        Assert.Same(newEngine, service.GetDefaultEngine());
    }

    [Fact]
    public void Dispose_DisposesRegisteredEngines()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        service.RegisterEngine(engine);

        service.Dispose();

        Assert.True(engine.IsDisposed);
        Assert.Empty(service.GetRegisteredEngines());
        Assert.Equal("", service.DefaultEngineId);
    }

    [Fact]
    public void RetainOnlyEngines_DisposesRemovedEngines()
    {
        var service = new TranslateService();
        var retained = new MockEngine { ProviderId = "retained" };
        var removed = new MockEngine { ProviderId = "removed" };
        service.RegisterEngine(retained);
        service.RegisterEngine(removed);
        service.SetDefaultEngine("removed");

        service.RetainOnlyEngines(["retained"]);

        Assert.False(retained.IsDisposed);
        Assert.True(removed.IsDisposed);
        Assert.Single(service.GetRegisteredEngines());
        Assert.Equal("retained", service.DefaultEngineId);
    }

    [Fact]
    public void SetDefaultEngine_SwitchesDefault()
    {
        var service = new TranslateService();
        var engine1 = new MockEngine { ProviderId = "e1" };
        var engine2 = new MockEngine { ProviderId = "e2" };

        service.RegisterEngine(engine1);
        service.RegisterEngine(engine2);
        service.SetDefaultEngine("e2");

        Assert.Equal("e2", service.DefaultEngineId);
    }

    [Fact]
    public async Task Translate_RoutesToDefaultEngine()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        service.RegisterEngine(engine);
        service.SetDefaultEngine("mock");

        var result = await service.Translate("hello", "You are a translator.", CancellationToken.None);

        Assert.Contains("HELLO", result);
    }

    [Fact]
    public async Task Translate_UsesSpecifiedEngine()
    {
        var service = new TranslateService();
        var e1 = new MockEngine { ProviderId = "e1" };
        var e2 = new MockEngine { ProviderId = "e2" };
        service.RegisterEngine(e1);
        service.RegisterEngine(e2);
        service.SetDefaultEngine("e1");

        var result = await service.Translate("hello", "You are a translator.", CancellationToken.None, "e2");

        Assert.Contains("HELLO", result);
    }

    [Fact]
    public async Task Translate_UnknownEngine_ThrowsArgumentException()
    {
        var service = new TranslateService();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.Translate("hello", "You are a translator.", CancellationToken.None, "nonexistent"));
    }

    [Theory]
    [InlineData("\"你好\"", "你好")]
    [InlineData("“你好”", "你好")]
    [InlineData("「你好」", "你好")]
    public async Task Translate_StripsWrappingQuotes(string engineResult, string expected)
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock", Result = engineResult };
        service.RegisterEngine(engine);

        var result = await service.Translate("hello", "prompt", CancellationToken.None);

        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task Translate_PreservesInternalQuotes()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock", Result = "他说“你好”" };
        service.RegisterEngine(engine);

        var result = await service.Translate("hello", "prompt", CancellationToken.None);

        Assert.Equal("他说“你好”", result);
    }

    [Fact]
    public async Task Translate_PreservesWrappingQuotesWhenOriginalWasQuoted()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock", Result = "“你好”" };
        service.RegisterEngine(engine);

        var result = await service.Translate("\"hello\"", "prompt", CancellationToken.None);

        Assert.Equal("“你好”", result);
    }
    [Fact]
    public async Task Translate_WhenLlmDiagnosticsEnabled_WritesLatestDiagnostic()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var service = new TranslateService(new TranslationDiagnosticsOptions
        {
            LlmOutputEnabled = true,
            DirectoryPath = dir
        });
        var rawOutput = "{\"translation\":\"你好\",\"sourceLanguage\":\"English\",\"targetLanguage\":\"Chinese\"}";
        var engine = new MockEngine { ProviderId = "mock", Result = rawOutput };
        service.RegisterEngine(engine);

        var result = await service.Translate(
            "hello",
            "TARGET_LANGUAGE: Chinese\nSOURCE_LANGUAGE_DETECTED: English",
            CancellationToken.None);

        var path = Path.Combine(dir, "llm-output-latest.json");
        Assert.Equal("你好", result);
        Assert.True(File.Exists(path));

        var json = JObject.Parse(File.ReadAllText(path));
        Assert.Equal("mock", (string?)json["engineId"]);
        Assert.Equal("hello", (string?)json["sourceText"]);
        Assert.Equal(rawOutput, (string?)json["rawOutput"]);
        Assert.Equal("你好", (string?)json["parsedOutput"]);
        Assert.Equal("你好", (string?)json["finalOutput"]);
        Assert.True((bool?)json["parsedAsJson"]);
        Assert.True((bool?)json["translationFieldFound"]);
        Assert.Equal("Chinese", (string?)json["targetLanguage"]);
        Assert.Equal("English", (string?)json["sourceLanguageDetected"]);
        Assert.Equal(1d, (double?)json["attempts"]?[0]?["targetScriptRatio"]);
    }

    [Fact]
    public async Task Translate_UnchangedFirstOutput_RetriesOnceAndReturnsCorrection()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue(
            "{\"translation\":\"hello world\",\"sourceLanguage\":\"English\",\"targetLanguage\":\"Chinese\"}");
        engine.Results.Enqueue(
            "{\"translation\":\"你好，世界\",\"sourceLanguage\":\"English\",\"targetLanguage\":\"Chinese\"}");
        service.RegisterEngine(engine);

        var result = await service.Translate(
            "hello world",
            "TARGET_LANGUAGE: Chinese\nSOURCE_LANGUAGE_DETECTED: English",
            CancellationToken.None);

        Assert.Equal("你好，世界", result);
        Assert.Equal(2, engine.CallCount);
        Assert.Contains("UnchangedSource", engine.Prompts[1]);
        Assert.Equal(TranslationAttempt.Correction, engine.Requests[1].Attempt);
        Assert.Equal("Chinese", engine.Requests[1].TargetLanguage);
        Assert.Equal(
            TranslationValidationFailureCode.UnchangedSource,
            engine.Requests[1].ValidationFailureCode);
        Assert.Null(engine.Requests[1].PreviousOutput);
        Assert.DoesNotContain("<PREVIOUS_OUTPUT>", engine.Prompts[1]);
    }

    [Fact]
    public async Task Translate_TwoUnchangedOutputs_ThrowsValidationException()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("hello world");
        engine.Results.Enqueue("hello world");
        service.RegisterEngine(engine);

        var exception = await Assert.ThrowsAsync<TranslationValidationException>(() =>
            service.Translate(
                "hello world",
                "TARGET_LANGUAGE: Chinese\nSOURCE_LANGUAGE_DETECTED: English",
                CancellationToken.None));

        Assert.Equal(2, engine.CallCount);
        Assert.Equal(TranslationValidationFailureCode.UnchangedSource, exception.FirstFailureCode);
        Assert.Equal(TranslationValidationFailureCode.UnchangedSource, exception.SecondFailureCode);
        Assert.Equal("Errors.Translation.InvalidResult", exception.MessageCode);
    }

    private static TranslationRequest MixedQuickRequest(string text) =>
        new(text, "", "Chinese", "fixed", TargetLanguageCode: "zh", Mode: TranslationMode.Quick);

    [Fact]
    public async Task TranslateWithOutcome_OptIn_ShowsUnchangedQuickResultWithWarning()
    {
        // Mixed-language selection: the model keeps it as is twice; the quick popup shows it instead of an error.
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("这个接口的 rate limit 是多少");
        engine.Results.Enqueue("这个接口的 rate limit 是多少");
        service.RegisterEngine(engine);

        var outcome = await service.TranslateWithOutcome(
            MixedQuickRequest("这个接口的 rate limit 是多少"), CancellationToken.None, allowUnverified: true);

        Assert.Equal("这个接口的 rate limit 是多少", outcome.Text);
        Assert.True(outcome.IsUnverified);
        Assert.True(outcome.LooksAlreadyTranslated);
        Assert.Equal(TranslationValidationFailureCode.UnchangedSource, outcome.Warning);
        Assert.Equal(0, service.GetMetricsSnapshot().FinalFailureCount);
    }

    private static TranslationRequest BilingualQuickRequest(string text, string target = "Chinese", string alternate = "English") =>
        new(text, "", target, TranslationProtocol.SystemPrompt,
            TargetLanguageCode: target == "Chinese" ? "zh" : "en", Mode: TranslationMode.Quick,
            AlternateTargetLanguage: alternate, AlternateTargetLanguageCode: alternate == "English" ? "en" : "zh");

    [Fact]
    public async Task TranslateWithOutcome_OptIn_SkipsTheRetryForContentOnlyFailures()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("hello world");
        service.RegisterEngine(engine);

        var outcome = await service.TranslateWithOutcome(
            MixedQuickRequest("hello world"), CancellationToken.None, allowUnverified: true);

        Assert.Equal(1, engine.CallCount);
        Assert.Equal("hello world", outcome.Text);
        Assert.True(outcome.IsUnverified);
    }

    [Fact]
    public async Task TranslateWithOutcome_OptIn_RetriesBrokenOutputAndExplainsWhy()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("{\"unexpected\":true}");
        engine.Results.Enqueue("{\"kind\":\"translation\",\"target\":\"zh\",\"text\":\"你好，世界\"}");
        service.RegisterEngine(engine);

        var outcome = await service.TranslateWithOutcome(
            BilingualQuickRequest("hello world"), CancellationToken.None, allowUnverified: true);

        Assert.Equal(2, engine.CallCount);
        Assert.Equal("你好，世界", outcome.Text);
        Assert.False(outcome.IsUnverified);
        Assert.Contains("rejected because it was not the required JSON object", engine.Prompts[1]);
    }

    [Fact]
    public async Task Translate_ModelMaySwitchToTheAlternateLanguage()
    {
        // Local direction guessed Chinese, but the text already is Chinese: the model answers in English.
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("{\"kind\":\"translation\",\"target\":\"en-US\",\"text\":\"Check the release package.\"}");
        service.RegisterEngine(engine);

        var result = await service.Translate(BilingualQuickRequest("请检查发布包。"), CancellationToken.None);

        Assert.Equal(1, engine.CallCount);
        Assert.Equal("Check the release package.", result);
    }

    [Fact]
    public async Task Translate_RejectsAThirdLanguage()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("{\"kind\":\"translation\",\"target\":\"ja\",\"text\":\"こんにちは\"}");
        engine.Results.Enqueue("{\"kind\":\"translation\",\"target\":\"ja\",\"text\":\"こんにちは\"}");
        service.RegisterEngine(engine);

        var exception = await Assert.ThrowsAsync<TranslationValidationException>(() =>
            service.Translate(BilingualQuickRequest("hello"), CancellationToken.None));

        Assert.Equal(TranslationValidationFailureCode.TargetMetadataMismatch, exception.FirstFailureCode);
    }

    [Fact]
    public async Task Translate_AcceptsDeclaredUntranslatableTextWithoutRetry()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("{\"kind\":\"untranslatable\",\"target\":\"zh\",\"text\":\"Visual Studio Code\"}");
        service.RegisterEngine(engine);

        var outcome = await service.TranslateWithOutcome(BilingualQuickRequest("Visual Studio Code"), CancellationToken.None);

        Assert.Equal(1, engine.CallCount);
        Assert.Equal(TranslationResultKind.Untranslatable, outcome.Kind);
        Assert.False(outcome.IsUnverified);
        Assert.True(outcome.LooksAlreadyTranslated);
    }

    [Fact]
    public async Task Translate_UntranslatableLabelOnChangedTextIsValidatedAsATranslation()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("{\"kind\":\"untranslatable\",\"target\":\"zh\",\"text\":\"你好\"}");
        service.RegisterEngine(engine);

        var outcome = await service.TranslateWithOutcome(BilingualQuickRequest("hello"), CancellationToken.None);

        Assert.Equal("你好", outcome.Text);
        Assert.Equal(TranslationResultKind.Translation, outcome.Kind);
    }

    [Fact]
    public async Task TranslateWithOutcome_OptIn_StillRejectsBrokenOutput()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("{\"unexpected\":true}");
        engine.Results.Enqueue("{\"unexpected\":true}");
        service.RegisterEngine(engine);

        await Assert.ThrowsAsync<TranslationValidationException>(() =>
            service.TranslateWithOutcome(MixedQuickRequest("hello world"), CancellationToken.None, allowUnverified: true));
    }

    [Fact]
    public async Task Translate_WithoutOptIn_StaysStrictForQuickRequests()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("hello world");
        engine.Results.Enqueue("hello world");
        service.RegisterEngine(engine);

        await Assert.ThrowsAsync<TranslationValidationException>(() =>
            service.Translate(MixedQuickRequest("hello world"), CancellationToken.None));
    }

    [Fact]
    public async Task TranslateWithOutcome_ValidTranslation_HasNoWarning()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("你好，世界");
        service.RegisterEngine(engine);

        var outcome = await service.TranslateWithOutcome(
            MixedQuickRequest("hello world"), CancellationToken.None, allowUnverified: true);

        Assert.Equal("你好，世界", outcome.Text);
        Assert.False(outcome.IsUnverified);
    }

    [Fact]
    public async Task Translate_CompactRequest_CorrectionPreservesTaskMetadata()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("hello world");
        engine.Results.Enqueue("你好，世界");
        service.RegisterEngine(engine);
        var request = new TranslationRequest(
            "hello world", "", "Chinese", "fixed",
            TargetLanguageCode: "zh",
            Mode: TranslationMode.MainPanel,
            ContextCode: "technical");

        var result = await service.Translate(request, CancellationToken.None);

        Assert.Equal("你好，世界", result);
        Assert.Equal("zh", engine.Requests[1].TargetLanguageCode);
        Assert.Equal(TranslationMode.MainPanel, engine.Requests[1].Mode);
        Assert.Equal("technical", engine.Requests[1].ContextCode);
        Assert.Null(engine.Requests[1].PreviousOutput);
    }

    [Fact]
    public async Task Translate_DiagnosticWriteFails_StillReturnsTranslation()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            var service = new TranslateService(new TranslationDiagnosticsOptions
            {
                LlmOutputEnabled = true,
                DirectoryPath = tempFile
            });
            service.RegisterEngine(new MockEngine
            {
                ProviderId = "mock",
                Result = "{\"translation\":\"你好\",\"sourceLanguage\":\"English\",\"targetLanguage\":\"Chinese\"}"
            });

            var result = await service.Translate(
                "hello",
                "TARGET_LANGUAGE: Chinese\nSOURCE_LANGUAGE_DETECTED: English",
                CancellationToken.None);

            Assert.Equal("你好", result);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task Translate_CorrectionAttempt_DiagnosticContainsBothAttempts()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var service = new TranslateService(new TranslationDiagnosticsOptions
        {
            LlmOutputEnabled = true,
            DirectoryPath = dir
        });
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue(
            "{\"translation\":\"hello\",\"sourceLanguage\":\"English\",\"targetLanguage\":\"Chinese\"}");
        engine.Results.Enqueue(
            "{\"translation\":\"你好\",\"sourceLanguage\":\"English\",\"targetLanguage\":\"Chinese\"}");
        service.RegisterEngine(engine);

        await service.Translate(
            "hello",
            "TARGET_LANGUAGE: Chinese\nSOURCE_LANGUAGE_DETECTED: English",
            CancellationToken.None);

        var json = JObject.Parse(File.ReadAllText(Path.Combine(dir, "llm-output-latest.json")));
        var attempts = (JArray?)json["attempts"];
        Assert.NotNull(attempts);
        Assert.Equal(2, attempts.Count);
        Assert.Equal("initial", (string?)attempts[0]?["attempt"]);
        Assert.Equal("UnchangedSource", (string?)attempts[0]?["validationFailureCode"]);
        Assert.Equal("correction", (string?)attempts[1]?["attempt"]);
        Assert.Equal(JTokenType.Null, attempts[1]?["validationFailureCode"]?.Type);
    }

    [Fact]
    public void WriteDiagnosticFileAtomically_ReplacesFileWithoutLeavingTempFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "llm-output-latest.json");

        TranslateService.WriteDiagnosticFileAtomically(path, "first");
        TranslateService.WriteDiagnosticFileAtomically(path, "second");

        Assert.Equal("second", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public async Task Metrics_TracksAttemptsWithoutSourceText()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.Results.Enqueue("{\"translation\":\"你好\",\"targetLanguage\":\"Chinese\"}");
        engine.Results.Enqueue("hello again");
        engine.Results.Enqueue("再次你好");
        engine.Results.Enqueue("final failure");
        engine.Results.Enqueue("final failure");
        service.RegisterEngine(engine);
        const string prompt = "TARGET_LANGUAGE: Chinese\nSOURCE_LANGUAGE_DETECTED: English";

        await service.Translate("hello", prompt, CancellationToken.None);
        await service.Translate("hello again", prompt, CancellationToken.None);
        await Assert.ThrowsAsync<TranslationValidationException>(() =>
            service.Translate("final failure", prompt, CancellationToken.None));

        var metrics = service.GetMetricsSnapshot();
        Assert.Equal(1, metrics.FirstAttemptSuccessCount);
        Assert.Equal(2, metrics.CorrectionAttemptCount);
        Assert.Equal(1, metrics.CorrectionSuccessCount);
        Assert.Equal(1, metrics.FinalFailureCount);
        Assert.DoesNotContain("hello", metrics.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Translate_LengthFinishReason_RetriesInsteadOfReturningTruncatedText()
    {
        var service = new TranslateService();
        var engine = new MockEngine { ProviderId = "mock" };
        engine.ResponseResults.Enqueue(new TranslationEngineResponse(
            "{\"translation\":\"截断内容\"}",
            FinishReason: "length"));
        engine.ResponseResults.Enqueue(new TranslationEngineResponse(
            "{\"translation\":\"完整翻译内容\"}"));
        service.RegisterEngine(engine);
        var request = new TranslationRequest(
            "This is the complete source text.", "", "Chinese", "fixed",
            TargetLanguageCode: "zh", MaxOutputTokens: 64);

        var result = await service.Translate(request, CancellationToken.None);

        Assert.Equal("完整翻译内容", result);
        Assert.Equal(
            TranslationValidationFailureCode.OutputTruncated,
            engine.Requests[1].ValidationFailureCode);
        Assert.Equal(128, engine.Requests[1].MaxOutputTokens);
    }

    [Fact]
    public async Task MetricsAndDiagnostics_IncludeTokenUsageWithoutAdditionalText()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var service = new TranslateService(new TranslationDiagnosticsOptions
        {
            LlmOutputEnabled = true,
            DirectoryPath = dir
        });
        var engine = new MockEngine { ProviderId = "mock", ModelId = "paid-model" };
        engine.ResponseResults.Enqueue(new TranslationEngineResponse(
            "{\"translation\":\"你好\"}",
            new TokenUsage(100, 20, 40, 120),
            "stop"));
        service.RegisterEngine(engine);
        var request = new TranslationRequest(
            "hello", "", "Chinese", "fixed",
            TargetLanguageCode: "zh", Mode: TranslationMode.Quick);

        await service.Translate(request, CancellationToken.None);

        var metrics = service.GetMetricsSnapshot();
        Assert.Equal(100, metrics.InputTokenCount);
        Assert.Equal(20, metrics.OutputTokenCount);
        Assert.Equal(40, metrics.CachedInputTokenCount);
        Assert.Equal(120, metrics.TotalTokenCount);
        Assert.Equal(0, metrics.MissingUsageCount);
        var breakdown = Assert.Single(metrics.UsageBreakdown);
        Assert.Equal("mock", breakdown.ProviderId);
        Assert.Equal("paid-model", breakdown.ModelId);
        Assert.Equal(TranslationMode.Quick, breakdown.Mode);
        Assert.Equal(100, breakdown.InputTokenCount);
        Assert.Equal(20, breakdown.OutputTokenCount);

        var json = JObject.Parse(File.ReadAllText(Path.Combine(dir, "llm-output-latest.json")));
        Assert.Equal(100, (long?)json["attempts"]?[0]?["usage"]?["inputTokens"]);
        Assert.Equal(20, (long?)json["attempts"]?[0]?["usage"]?["outputTokens"]);
        Assert.Equal("quick", (string?)json["mode"]);
        Assert.Equal("paid-model", (string?)json["modelId"]);
    }

    private sealed class StubEngine : ITranslateEngine
    {
        private readonly string _id;
        public string Name { get; }
        public string ProviderId => _id;
        public string ModelId { get; }
        public bool IsLocal => false;
        public bool IsConfigured => true;

        public StubEngine(string id, string name, string modelId)
        {
            _id = id; Name = name; ModelId = modelId;
        }

        public Task<TranslationEngineResponse> Translate(TranslationRequest request, CancellationToken ct)
            => Task.FromResult(new TranslationEngineResponse(
                Content: $"translated: {request.SourceText}",
                FinishReason: "stop",
                Usage: new TokenUsage(InputTokens: 1, OutputTokens: 1, CachedInputTokens: 0, TotalTokens: 0)
            ));

        public void Dispose() { }
    }

    private sealed class FailingEngine : ITranslateEngine
    {
        private readonly string _id;
        public string Name { get; }
        public string ProviderId => _id;
        public string ModelId => "fail-model";
        public bool IsLocal => false;
        public bool IsConfigured => true;

        public FailingEngine(string id, string name) { _id = id; Name = name; }

        public Task<TranslationEngineResponse> Translate(TranslationRequest request, CancellationToken ct)
            => throw new InvalidOperationException("Simulated failure");

        public void Dispose() { }
    }

    private static TranslationRequest TestRequest(string text) =>
        new(text, SourceLanguageHint: "", TargetLanguage: "", SystemPrompt: "test prompt", Mode: TranslationMode.Quick);

    [Fact]
    public async Task CompareAsync_RunsMultipleEnginesInParallel()
    {
        var service = new TranslateService();
        service.RegisterEngine(new StubEngine("a", "Engine A", "model-a"));
        service.RegisterEngine(new StubEngine("b", "Engine B", "model-b"));
        service.RegisterEngine(new StubEngine("c", "Engine C", "model-c"));

        var session = new ComparisonSession
        {
            SourceText = "hello",
            Slots = new List<ComparisonSlot>
            {
                new() { EngineId = "a" },
                new() { EngineId = "b" },
                new() { EngineId = "c" }
            }
        };

        await service.CompareAsync(session, TestRequest("hello"));

        Assert.All(session.Slots, s => Assert.Equal(ComparisonSlotState.Completed, s.State));
        Assert.All(session.Slots, s => Assert.Equal("translated: hello", s.TranslatedText));
        Assert.NotNull(session.LastRunAt);
    }

    [Fact]
    public async Task CompareAsync_SetsErrorStateOnFailure()
    {
        var service = new TranslateService();
        service.RegisterEngine(new FailingEngine("fail", "Failing Engine"));

        var session = new ComparisonSession
        {
            SourceText = "hello",
            Slots = new List<ComparisonSlot>
            {
                new() { EngineId = "fail" }
            }
        };

        await service.CompareAsync(session, TestRequest("hello"));

        Assert.Equal(ComparisonSlotState.Error, session.Slots[0].State);
        Assert.NotNull(session.Slots[0].ErrorMessage);
        Assert.Contains("Simulated failure", session.Slots[0].ErrorMessage);
    }

    [Fact]
    public async Task CompareAsync_SetsErrorForMissingEngine()
    {
        var service = new TranslateService();

        var session = new ComparisonSession
        {
            SourceText = "hello",
            Slots = new List<ComparisonSlot>
            {
                new() { EngineId = "nonexistent" }
            }
        };

        await service.CompareAsync(session, TestRequest("hello"));

        Assert.Equal(ComparisonSlotState.Error, session.Slots[0].State);
        Assert.Equal("Engine not found", session.Slots[0].ErrorMessage);
    }

    [Fact]
    public async Task RetrySlotAsync_RetriesSingleSlot()
    {
        var service = new TranslateService();
        service.RegisterEngine(new StubEngine("a", "Engine A", "model-a"));

        var slot = new ComparisonSlot { EngineId = "a", State = ComparisonSlotState.Error };
        await service.RetrySlotAsync(slot, TestRequest("hello"));

        Assert.Equal(ComparisonSlotState.Completed, slot.State);
        Assert.Equal("translated: hello", slot.TranslatedText);
        Assert.True(slot.ElapsedMs >= 0);
    }
}
