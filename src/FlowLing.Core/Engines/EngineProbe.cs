using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using FlowLing.Core.Models;
using FlowLing.Core.Services;

namespace FlowLing.Core.Engines;

public sealed record ConnectionTestResult(bool Success, long ElapsedMs, string? Error);

/// <summary>Model discovery and connection checks used by the settings page.</summary>
public static class EngineProbe
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Lists models from <c>GET {endpoint}/models</c> (OpenAI-compatible) or
    /// <c>GET /api/tags</c> (Ollama). Throws <see cref="HttpRequestException"/> on failure.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ListModelsAsync(EngineConfig config, CancellationToken ct)
    {
        if (config.IsLocal)
        {
            using var ollama = new HttpClient
            {
                BaseAddress = new Uri((config.Endpoint ?? "http://localhost:11434").TrimEnd('/') + "/"),
                Timeout = ProbeTimeout
            };
            using var tagsResponse = await ollama.GetAsync("api/tags", ct);
            var tagsBody = await tagsResponse.Content.ReadAsStringAsync(ct);
            if (!tagsResponse.IsSuccessStatusCode)
                throw OpenAIEngine.CreateHttpError(tagsResponse.StatusCode, tagsBody);
            return ParseModelIds(tagsBody, "models", "name");
        }

        using var http = OpenAIEngine.CreateHttpClient(config, ProbeTimeout);
        using var response = await http.GetAsync("models", ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw OpenAIEngine.CreateHttpError(response.StatusCode, body);
        return ParseModelIds(body, "data", "id");
    }

    internal static IReadOnlyList<string> ParseModelIds(string body, string arrayProperty, string idProperty)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        JsonElement items;
        if (root.ValueKind == JsonValueKind.Array)
            items = root;
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(arrayProperty, out var nested) &&
                 nested.ValueKind == JsonValueKind.Array)
            items = nested;
        else
            return Array.Empty<string>();

        var ids = new List<string>();
        foreach (var item in items.EnumerateArray())
        {
            var id = item.ValueKind switch
            {
                JsonValueKind.String => item.GetString(),
                JsonValueKind.Object when item.TryGetProperty(idProperty, out var value) &&
                                          value.ValueKind == JsonValueKind.String => value.GetString(),
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(id))
                ids.Add(id);
        }

        return ids.Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Sends one tiny real request through the same engine used for translation, so adaptive
    /// adjustments learned here are reused by later translations.
    /// </summary>
    public static async Task<ConnectionTestResult> TestConnectionAsync(
        EngineConfig config,
        IEngineCompatibilityStore? compatibilityStore,
        CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using ITranslateEngine engine = config.IsLocal
                ? new OllamaEngine(config)
                : new OpenAIEngine(config, compatibilityStore);
            var request = new TranslationRequest(
                "hello",
                "English",
                "Chinese",
                "Translate the text. Reply only with JSON: {\"translation\":\"...\"}",
                TargetLanguageCode: "zh",
                MaxOutputTokens: 64);
            await engine.Translate(request, ct);
            return new ConnectionTestResult(true, stopwatch.ElapsedMilliseconds, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ErrorLogger.Trace($"EngineProbe: connection test for '{config.Id}' failed: {ex.Message}");
            var message = ex is TaskCanceledException ? "Timeout" : ex.Message;
            return new ConnectionTestResult(false, stopwatch.ElapsedMilliseconds, message);
        }
    }
}
