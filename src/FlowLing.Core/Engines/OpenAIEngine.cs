using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowLing.Core.Models;
using FlowLing.Core.Services;

namespace FlowLing.Core.Engines;

/// <summary>
/// Engine for any OpenAI-compatible <c>/chat/completions</c> endpoint.
/// The request body is built in layers: protocol defaults → provider preset → user extra body →
/// adjustments learned from earlier 400 responses. Vendor quirks belong in data, not here.
/// </summary>
public class OpenAIEngine : ITranslateEngine, IStreamingTranslateEngine
{
    private const int MaxAdaptiveRetries = 3;

    private readonly EngineConfig _config;
    private readonly HttpClient _http;
    private readonly IEngineCompatibilityStore _compatibilityStore;
    private readonly string _compatibilityKey;

    public string Name => _config.Name;
    public string ProviderId => _config.Id;
    public int? OutputTokenLimit => _config.MaxOutputTokens;
    public string ModelId => _config.Model;
    public bool IsLocal => ProviderPresets.IsSelfHostedEndpoint(_config.Endpoint);
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_config.Model) &&
        (!string.IsNullOrWhiteSpace(_config.ApiKey) || !RequiresApiKey(_config));

    public OpenAIEngine(EngineConfig config, IEngineCompatibilityStore? compatibilityStore = null)
        : this(config, compatibilityStore, handler: null)
    {
    }

    internal OpenAIEngine(EngineConfig config, IEngineCompatibilityStore? compatibilityStore, HttpMessageHandler? handler)
    {
        _config = config;
        _compatibilityStore = compatibilityStore ?? new InMemoryEngineCompatibilityStore();
        _compatibilityKey = EngineCompatibility.KeyFor(config);
        _http = CreateHttpClient(config, TimeSpan.FromSeconds(60), handler);
    }

    public async Task<TranslationEngineResponse> Translate(TranslationRequest request, CancellationToken ct)
    {
        using var response = await SendAsync(request, stream: false, ct);
        var rawJson = await response.Content.ReadAsStringAsync(ct);
        var json = JsonDocument.Parse(rawJson).RootElement;
        var result = ParseResponse(json);
        // Metadata only: selected text and translations stay out of the log unless LLM diagnostics are on.
        ErrorLogger.Trace(
            $"OpenAIEngine [{_config.Name}] response: {result.Content.Length} chars, " +
            $"finish={result.FinishReason ?? "?"}, output tokens={result.Usage?.OutputTokens.ToString() ?? "?"}");
        return result;
    }

    /// <summary>
    /// Streams the answer's content as it is generated (server-sent events, <c>"stream": true</c>).
    /// Adaptive retries happen before the first byte, exactly as for <see cref="Translate"/>. A server that
    /// ignores "stream" and sends one JSON object is understood as well.
    /// </summary>
    public async Task<TranslationEngineResponse> TranslateStreaming(
        TranslationRequest request,
        Action<string> onDelta,
        CancellationToken ct)
    {
        using var response = await SendAsync(request, stream: true, ct);
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(body, Encoding.UTF8);

        var content = new StringBuilder();
        TokenUsage? usage = null;
        string? finishReason = null;
        while (await ReadLineAsync(reader, ct) is { } line)
        {
            if (content.Length == 0 && line.TrimStart().StartsWith('{'))
            {
                var whole = ParseResponse(JsonDocument.Parse(line + "\n" + await reader.ReadToEndAsync(ct)).RootElement);
                onDelta(whole.Content);
                return whole;
            }

            if (!line.StartsWith("data:", StringComparison.Ordinal))
                continue;
            var data = line[5..].Trim();
            if (data == "[DONE]")
                break;

            var chunk = ParseStreamChunk(data);
            usage = chunk.Usage ?? usage;
            finishReason = chunk.FinishReason ?? finishReason;
            if (chunk.Content.Length > 0)
            {
                content.Append(chunk.Content);
                onDelta(chunk.Content);
            }
        }

        ErrorLogger.Trace(
            $"OpenAIEngine [{_config.Name}] streamed response: {content.Length} chars, " +
            $"finish={finishReason ?? "?"}, output tokens={usage?.OutputTokens.ToString() ?? "?"}");
        return new TranslationEngineResponse(content.ToString(), usage, finishReason);
    }

    /// <summary>
    /// HttpClient's timeout ends with the response headers; after that only silence counts, so a slow model
    /// may take as long as it needs while it keeps writing.
    /// </summary>
    private async Task<string?> ReadLineAsync(StreamReader reader, CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(_http.Timeout);
        try
        {
            return await reader.ReadLineAsync(idle.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException($"No data received for {_http.Timeout.TotalSeconds:0} s.");
        }
        catch (IOException ex) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException(ex.Message, ex);
        }
    }

    /// <summary>One streamed chunk; role, usage and keep-alive chunks have no content.</summary>
    internal static TranslationEngineResponse ParseStreamChunk(string data)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data);
        }
        catch (JsonException)
        {
            return new TranslationEngineResponse("");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new TranslationEngineResponse("");
            // Headers were already sent with 200, so an error can only arrive as a chunk.
            if (root.TryGetProperty("error", out var error) && error.ValueKind is JsonValueKind.Object or JsonValueKind.String)
                throw new HttpRequestException(ProviderErrorAnalyzer.ExtractMessage(data));

            var content = "";
            string? finishReason = null;
            if (root.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                var choice = choices[0];
                if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object &&
                    delta.TryGetProperty("content", out var text) && text.ValueKind == JsonValueKind.String)
                    content = text.GetString() ?? "";
                if (choice.TryGetProperty("finish_reason", out var finish) && finish.ValueKind == JsonValueKind.String)
                    finishReason = finish.GetString();
            }

            return new TranslationEngineResponse(content, ParseUsage(root), finishReason);
        }
    }

    /// <summary>
    /// Posts the request and returns the successful response, retrying with an adjusted body when the
    /// provider rejects an optional parameter; what it learns is remembered per endpoint and model.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(TranslationRequest request, bool stream, CancellationToken ct)
    {
        var compatibility = _compatibilityStore.Get(_compatibilityKey) ?? new EngineCompatibility();
        var learned = false;

        for (var attempt = 0; ; attempt++)
        {
            var body = CreateRequestBody(_config, request, compatibility);
            if (stream && !compatibility.RemovedParameters.Contains("stream"))
                body["stream"] = true;
            var payload = body.ToJsonString(SerializerOptions);
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode)
            {
                if (learned)
                    _compatibilityStore.Set(_compatibilityKey, compatibility);
                return response;
            }

            string rawJson;
            using (response)
                rawJson = await response.Content.ReadAsStringAsync(ct);

            var adjustment = attempt < MaxAdaptiveRetries
                ? ProviderErrorAnalyzer.Analyze(response.StatusCode, rawJson, body)
                : null;
            if (adjustment is null || !Apply(compatibility, adjustment))
                throw CreateHttpError(response.StatusCode, rawJson);

            learned = true;
            ErrorLogger.Trace(
                $"OpenAIEngine [{_config.Name}] HTTP {(int)response.StatusCode}, retrying with {adjustment.Kind} '{adjustment.Parameter}'. " +
                $"Provider said: {Truncate(ProviderErrorAnalyzer.ExtractMessage(rawJson), 300)}");
        }
    }

    private static bool Apply(EngineCompatibility compatibility, RequestAdjustment adjustment)
    {
        switch (adjustment.Kind)
        {
            case RequestAdjustmentKind.UseMaxCompletionTokens when !compatibility.UseMaxCompletionTokens:
                compatibility.UseMaxCompletionTokens = true;
                return true;
            case RequestAdjustmentKind.RemoveParameter:
                return compatibility.RemovedParameters.Add(adjustment.Parameter);
            default:
                return false;
        }
    }

    internal static HttpRequestException CreateHttpError(HttpStatusCode status, string? body)
    {
        var detail = ProviderErrorAnalyzer.ExtractMessage(body);
        var message = string.IsNullOrWhiteSpace(detail)
            ? $"HTTP {(int)status} ({status})"
            : $"HTTP {(int)status}: {detail}";
        return new HttpRequestException(message, null, status);
    }

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";

    internal static TranslationEngineResponse ParseResponse(JsonElement json)
    {
        var choices = json.GetProperty("choices");
        var firstChoice = choices[0];
        var message = firstChoice.GetProperty("message");
        var content = message.TryGetProperty("content", out var contentJson) && contentJson.ValueKind == JsonValueKind.String
            ? contentJson.GetString() ?? ""
            : "";
        var finishReason = firstChoice.TryGetProperty("finish_reason", out var finish)
            ? finish.GetString()
            : null;
        return new TranslationEngineResponse(content, ParseUsage(json), finishReason);
    }

    private static TokenUsage? ParseUsage(JsonElement json)
    {
        if (!json.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            return null;

        var cached = ReadInt64(usage, "prompt_cache_hit_tokens");
        if (usage.TryGetProperty("prompt_tokens_details", out var details) && details.ValueKind == JsonValueKind.Object)
            cached = Math.Max(cached, ReadInt64(details, "cached_tokens"));
        return new TokenUsage(
            ReadInt64(usage, "prompt_tokens"),
            ReadInt64(usage, "completion_tokens"),
            cached,
            ReadInt64(usage, "total_tokens"));
    }

    private static long ReadInt64(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) && value.TryGetInt64(out var result)
            ? result
            : 0;
    }

    internal static JsonObject CreateRequestBody(
        EngineConfig config,
        string systemPrompt,
        string text)
    {
        return CreateRequestBody(
            config,
            new TranslationRequest(text, "", "", systemPrompt));
    }

    internal static JsonObject CreateRequestBody(
        EngineConfig config,
        TranslationRequest request,
        EngineCompatibility? compatibility = null)
    {
        var userContent = TranslationProtocol.BuildUserContent(request);

        return BuildBody(
            config,
            request.SystemPrompt,
            userContent,
            request.MaxOutputTokens ?? 512,
            config.UseStructuredOutput,
            compatibility);
    }

    /// <summary>Applies all body layers. Shared by translation and the connection test.</summary>
    internal static JsonObject BuildBody(
        EngineConfig config,
        string systemPrompt,
        string userContent,
        int maxOutputTokens,
        bool structuredOutput,
        EngineCompatibility? compatibility)
    {
        var preset = ProviderPresets.Resolve(config);
        if (preset?.MinOutputTokens is { } minTokens)
            maxOutputTokens = Math.Max(maxOutputTokens, minTokens);

        // Layer 1: protocol defaults understood by every OpenAI-compatible server.
        var body = new JsonObject
        {
            ["model"] = config.Model,
            ["temperature"] = 0,
            ["max_tokens"] = maxOutputTokens
        };
        if (structuredOutput)
            body["response_format"] = new JsonObject { ["type"] = "json_object" };

        // Layer 2: self-hosted servers do not think by default (see ProviderPresets.SelfHostedExtraBody).
        if (ProviderPresets.IsSelfHostedEndpoint(config.Endpoint))
            MergeInto(body, ParseExtraBody(ProviderPresets.SelfHostedExtraBody));

        // Layer 3 + 4: preset defaults, then the user's own overrides.
        MergeInto(body, ParseExtraBody(preset?.ExtraBody));
        MergeInto(body, ParseExtraBody(config.ExtraBody));

        // Layer 5: what this endpoint + model taught us via earlier 400 responses.
        if (compatibility is not null)
        {
            if (compatibility.UseMaxCompletionTokens && body.Remove("max_tokens", out var maxTokens))
                body["max_completion_tokens"] = maxTokens;
            foreach (var parameter in compatibility.RemovedParameters)
                body.Remove(parameter);
        }

        body["messages"] = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = systemPrompt },
            new JsonObject { ["role"] = "user", ["content"] = userContent }
        };
        return body;
    }

    /// <summary>Returns null for empty input; throws <see cref="JsonException"/> if the text is not a JSON object.</summary>
    public static JsonObject? ParseExtraBody(string? extraBody)
    {
        if (string.IsNullOrWhiteSpace(extraBody))
            return null;

        return JsonNode.Parse(extraBody) as JsonObject
            ?? throw new JsonException("Extra request body must be a JSON object.");
    }

    public static bool TryValidateExtraBody(string? extraBody, out string? error)
    {
        try
        {
            ParseExtraBody(extraBody);
            error = null;
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void MergeInto(JsonObject target, JsonObject? overrides)
    {
        if (overrides is null)
            return;

        foreach (var (key, value) in overrides)
        {
            if (key is "messages")
                continue;

            if (value is null)
            {
                target.Remove(key);
                continue;
            }

            if (value is JsonObject overrideObject && target[key] is JsonObject existingObject)
            {
                MergeInto(existingObject, overrideObject);
                continue;
            }

            target[key] = value.DeepClone();
        }
    }

    /// <summary>
    /// Accepts a base URL with or without a trailing slash, and tolerates users pasting the full
    /// <c>/chat/completions</c> URL.
    /// </summary>
    public static string NormalizeEndpoint(string? endpoint)
    {
        var value = string.IsNullOrWhiteSpace(endpoint) ? "https://api.openai.com/v1" : endpoint.Trim();
        value = value.TrimEnd('/');
        foreach (var suffix in new[] { "/chat/completions", "/completions", "/models" })
        {
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                value = value[..^suffix.Length];
                break;
            }
        }

        return value + "/";
    }

    internal static bool RequiresApiKey(EngineConfig config) =>
        (ProviderPresets.Resolve(config)?.RequiresApiKey ?? true) &&
        !ProviderPresets.IsLoopbackEndpoint(config.Endpoint);

    internal static HttpClient CreateHttpClient(EngineConfig config, TimeSpan timeout, HttpMessageHandler? handler = null)
    {
        var http = new HttpClient(handler ?? new HttpClientHandler())
        {
            BaseAddress = new Uri(NormalizeEndpoint(config.Endpoint)),
            Timeout = timeout
        };
        if (!string.IsNullOrWhiteSpace(config.ApiKey))
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());
        return http;
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
