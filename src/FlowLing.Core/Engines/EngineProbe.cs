using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using FlowLing.Core.Models;
using FlowLing.Core.Services;

namespace FlowLing.Core.Engines;

/// <param name="CorrectedEndpoint">Set when the endpoint only worked with "/v1" appended.</param>
public sealed record ConnectionTestResult(bool Success, long ElapsedMs, string? Error, string? CorrectedEndpoint = null);

/// <param name="CorrectedEndpoint">Set when the endpoint only worked with "/v1" appended.</param>
public sealed record ModelListResult(IReadOnlyList<string> Models, string? CorrectedEndpoint);

/// <summary>Model discovery and connection checks used by the settings page.</summary>
public static class EngineProbe
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Lists models from <c>GET {endpoint}/models</c>. Throws <see cref="HttpRequestException"/> on failure.
    /// A bare host such as <c>http://localhost:11434</c> (Ollama) or <c>http://127.0.0.1:8080</c>
    /// (llama.cpp) that answers 404 is retried with <c>/v1</c>, where those servers keep the
    /// OpenAI-compatible API.
    /// </summary>
    public static async Task<ModelListResult> ListModelsAsync(EngineConfig config, CancellationToken ct)
    {
        try
        {
            return new ModelListResult(await ListModelsAtAsync(config, ct), null);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound &&
                                              WithV1(config.Endpoint) is { } v1)
        {
            var retry = Clone(config, v1);
            try
            {
                return new ModelListResult(await ListModelsAtAsync(retry, ct), v1);
            }
            catch (HttpRequestException)
            {
                throw ex;
            }
        }
    }

    private static async Task<IReadOnlyList<string>> ListModelsAtAsync(EngineConfig config, CancellationToken ct)
    {
        using var http = OpenAIEngine.CreateHttpClient(config, ProbeTimeout);
        using var response = await http.GetAsync("models", ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw OpenAIEngine.CreateHttpError(response.StatusCode, body);
        return ParseModelIds(body, "data", "id");
    }

    /// <summary>The endpoint with "/v1" appended, when it has no path of its own; otherwise null.</summary>
    internal static string? WithV1(string? endpoint)
    {
        if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri) || uri.AbsolutePath.Trim('/').Length > 0)
            return null;
        return uri.GetLeftPart(UriPartial.Authority) + "/v1";
    }

    private static EngineConfig Clone(EngineConfig config, string endpoint) => new()
    {
        Id = config.Id,
        Name = config.Name,
        Endpoint = endpoint,
        ApiKey = config.ApiKey,
        Model = config.Model,
        UseStructuredOutput = config.UseStructuredOutput,
        ProviderPreset = config.ProviderPreset,
        ExtraBody = config.ExtraBody,
        MaxOutputTokens = config.MaxOutputTokens
    };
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
    /// adjustments learned here are reused by later translations. Like <see cref="ListModelsAsync"/>,
    /// a bare host that answers 404 is retried with "/v1".
    /// </summary>
    public static async Task<ConnectionTestResult> TestConnectionAsync(
        EngineConfig config,
        IEngineCompatibilityStore? compatibilityStore,
        CancellationToken ct)
    {
        var result = await TestAtAsync(config, compatibilityStore, ct);
        if (result.Success || !result.NotFound || WithV1(config.Endpoint) is not { } v1)
            return result.Result;

        var retry = await TestAtAsync(Clone(config, v1), compatibilityStore, ct);
        return retry.Success ? retry.Result with { CorrectedEndpoint = v1 } : result.Result;
    }

    private static async Task<(bool Success, bool NotFound, ConnectionTestResult Result)> TestAtAsync(
        EngineConfig config,
        IEngineCompatibilityStore? compatibilityStore,
        CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var engine = new OpenAIEngine(config, compatibilityStore);
            var request = new TranslationRequest(
                "hello",
                "English",
                "Chinese",
                "Translate the text. Reply only with JSON: {\"translation\":\"...\"}",
                TargetLanguageCode: "zh",
                MaxOutputTokens: 64);
            await engine.Translate(request, ct);
            return (true, false, new ConnectionTestResult(true, stopwatch.ElapsedMilliseconds, null));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ErrorLogger.Trace($"EngineProbe: connection test for '{config.Id}' failed: {ex.Message}");
            var message = ex is TaskCanceledException ? "Timeout" : ex.Message;
            var notFound = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound };
            return (false, notFound, new ConnectionTestResult(false, stopwatch.ElapsedMilliseconds, message));
        }
    }
}
