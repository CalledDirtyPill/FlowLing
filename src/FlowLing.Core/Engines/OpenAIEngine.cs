using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Text.Json;
using FlowLing.Core.Models;
using FlowLing.Core.Services;

namespace FlowLing.Core.Engines;

public class OpenAIEngine : ITranslateEngine
{
    private readonly EngineConfig _config;
    private readonly HttpClient _http;

    public string Name => _config.Name;
    public string ProviderId => _config.Id;
    public string ModelId => _config.Model;
    public bool IsLocal => _config.IsLocal;
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_config.ApiKey) &&
        !string.IsNullOrWhiteSpace(_config.Model);

    private readonly bool _isGlm;

    public OpenAIEngine(EngineConfig config)
    {
        _config = config;
        var endpoint = (config.Endpoint ?? "https://api.openai.com").TrimEnd('/') + "/";
        _isGlm = endpoint.Contains("bigmodel", StringComparison.OrdinalIgnoreCase);
        _http = new HttpClient
        {
            BaseAddress = new Uri(endpoint),
            Timeout = TimeSpan.FromSeconds(60)
        };
        _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {config.ApiKey}");
    }

    public async Task<TranslationEngineResponse> Translate(TranslationRequest request, CancellationToken ct)
    {
        var body = CreateRequestBody(_config, request, _isGlm);

        if (_isGlm)
        {
            var traceOpts = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            ErrorLogger.Trace($"OpenAIEngine [GLM] request body: {JsonSerializer.Serialize(body, traceOpts)}");
        }

        var response = await _http.PostAsJsonAsync("chat/completions", body, ct);
        response.EnsureSuccessStatusCode();

        var rawJson = await response.Content.ReadAsStringAsync(ct);
        ErrorLogger.Trace($"OpenAIEngine [{_config.Name}] raw response (first 500 chars): {Truncate(rawJson, 500)}");

        var json = JsonDocument.Parse(rawJson).RootElement;
        var result = ParseResponse(json);
        ErrorLogger.Trace($"OpenAIEngine [{_config.Name}] parsed content (first 300 chars): {Truncate(result.Content, 300)}");
        return result;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";

    internal static TranslationEngineResponse ParseResponse(JsonElement json)
    {
        var choices = json.GetProperty("choices");
        var firstChoice = choices[0];
        var message = firstChoice.GetProperty("message");
        var content = message.GetProperty("content").GetString() ?? "";
        var finishReason = firstChoice.TryGetProperty("finish_reason", out var finish)
            ? finish.GetString()
            : null;
        TokenUsage? usage = null;
        if (json.TryGetProperty("usage", out var usageJson))
        {
            var input = ReadInt64(usageJson, "prompt_tokens");
            var output = ReadInt64(usageJson, "completion_tokens");
            var total = ReadInt64(usageJson, "total_tokens");
            var cached = ReadInt64(usageJson, "prompt_cache_hit_tokens");
            if (usageJson.TryGetProperty("prompt_tokens_details", out var details))
                cached = Math.Max(cached, ReadInt64(details, "cached_tokens"));
            usage = new TokenUsage(input, output, cached, total);
        }

        return new TranslationEngineResponse(content, usage, finishReason);
    }

    private static long ReadInt64(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) && value.TryGetInt64(out var result)
            ? result
            : 0;
    }

    internal static object CreateRequestBody(
        EngineConfig config,
        string systemPrompt,
        string text)
    {
        return CreateRequestBody(
            config,
            new TranslationRequest(text, "", "", systemPrompt));
    }

    internal static object CreateRequestBody(
        EngineConfig config,
        TranslationRequest request,
        bool isGlm = false)
    {
        var mode = request.Mode == TranslationMode.Quick ? "quick" : "fine";
        var context = string.IsNullOrWhiteSpace(request.ContextCode)
            ? ""
            : $"; context={request.ContextCode}";
        var jsonOpts = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        var userContent =
            $"target={request.TargetLanguageCode}; mode={mode}{context}\n" +
            $"text={JsonSerializer.Serialize(request.SourceText, jsonOpts)}";

        var messages = new[]
        {
            new { role = "system", content = request.SystemPrompt },
            new { role = "user", content = userContent }
        };

        var maxTokens = isGlm
            ? Math.Max(request.MaxOutputTokens ?? 512, 1024)
            : request.MaxOutputTokens ?? 512;

        if (isGlm)
        {
            if (config.UseStructuredOutput)
            {
                return new
                {
                    model = config.Model,
                    temperature = 0,
                    max_tokens = maxTokens,
                    response_format = new { type = "json_object" },
                    thinking = new { type = "disabled" },
                    messages
                };
            }

            return new
            {
                model = config.Model,
                temperature = 0,
                max_tokens = maxTokens,
                thinking = new { type = "disabled" },
                messages
            };
        }

        if (IsDeepSeek(config))
        {
            if (config.UseStructuredOutput)
            {
                return new
                {
                    model = config.Model,
                    temperature = 0,
                    max_tokens = maxTokens,
                    response_format = new { type = "json_object" },
                    thinking = new { type = "disabled" },
                    messages
                };
            }

            return new
            {
                model = config.Model,
                temperature = 0,
                max_tokens = maxTokens,
                thinking = new { type = "disabled" },
                messages
            };
        }

        if (config.UseStructuredOutput)
        {
            return new
            {
                model = config.Model,
                temperature = 0,
                max_tokens = maxTokens,
                response_format = new { type = "json_object" },
                messages
            };
        }

        return new
        {
            model = config.Model,
            temperature = 0,
            max_tokens = maxTokens,
            messages
        };
    }

    private static bool IsDeepSeek(EngineConfig config)
    {
        if (string.Equals(config.Id, "deepseek", StringComparison.OrdinalIgnoreCase))
            return true;

        return Uri.TryCreate(config.Endpoint, UriKind.Absolute, out var endpoint) &&
            string.Equals(endpoint.Host, "api.deepseek.com", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
