using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Text.Json;
using FlowLing.Core.Models;
using FlowLing.Core.Services;

namespace FlowLing.Core.Engines;

public class OllamaEngine : ITranslateEngine
{
    private readonly EngineConfig _config;
    private readonly HttpClient _http;

    public string Name => _config.Name;
    public string ProviderId => _config.Id;
    public string ModelId => _config.Model;
    public bool IsLocal => _config.IsLocal;
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_config.Endpoint) &&
        !string.IsNullOrWhiteSpace(_config.Model);

    public OllamaEngine(EngineConfig config)
    {
        _config = config;
        _http = new HttpClient
        {
            BaseAddress = new Uri(config.Endpoint ?? "http://localhost:11434"),
            Timeout = TimeSpan.FromSeconds(60)
        };
    }

    public async Task<TranslationEngineResponse> Translate(TranslationRequest request, CancellationToken ct)
    {
        var mode = request.Mode == TranslationMode.Quick ? "quick" : "fine";
        var context = string.IsNullOrWhiteSpace(request.ContextCode)
            ? ""
            : $"; context={request.ContextCode}";
        var jsonOpts = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        var prompt = $"{request.SystemPrompt}\n\n" +
            $"target={request.TargetLanguageCode}; mode={mode}{context}\n" +
            $"text={JsonSerializer.Serialize(request.SourceText, jsonOpts)}";

        var body = CreateRequestBody(_config.Model, prompt, request.MaxOutputTokens ?? 512);

        var response = await _http.PostAsJsonAsync("/api/generate", body, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return ParseResponse(json);
    }

    internal static TranslationEngineResponse ParseResponse(JsonElement json)
    {
        var content = json.GetProperty("response").GetString() ?? "";
        var input = ReadInt64(json, "prompt_eval_count");
        var output = ReadInt64(json, "eval_count");
        var usage = input > 0 || output > 0
            ? new TokenUsage(input, output, 0, input + output)
            : null;
        var finishReason = json.TryGetProperty("done_reason", out var doneReason)
            ? doneReason.GetString()
            : null;
        return new TranslationEngineResponse(content, usage, finishReason);
    }

    private static long ReadInt64(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) && value.TryGetInt64(out var result)
            ? result
            : 0;
    }

    internal static object CreateRequestBody(string model, string prompt, int maxOutputTokens = 512)
    {
        return new
        {
            model,
            prompt,
            stream = false,
            format = "json",
            options = new { temperature = 0, num_predict = maxOutputTokens }
        };
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
