using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FlowLing.Core.Engines;

public enum RequestAdjustmentKind
{
    RemoveParameter,
    UseMaxCompletionTokens
}

public sealed record RequestAdjustment(RequestAdjustmentKind Kind, string Parameter);

/// <summary>
/// Reads an OpenAI-compatible error response and decides whether the request can be fixed
/// by dropping or renaming an optional parameter. Never touches <c>model</c> or <c>messages</c>.
/// </summary>
public static class ProviderErrorAnalyzer
{
    private static readonly HashSet<string> ProtectedParameters = new(StringComparer.Ordinal)
    {
        "model", "messages"
    };

    private static readonly string[] RejectionWords =
    {
        "unsupported", "not support", "unrecognized", "unknown", "not permitted", "not allowed",
        "invalid", "extra", "unexpected", "not available", "only the default", "deprecated", "no longer"
    };

    public static bool IsAdjustableStatus(HttpStatusCode status) =>
        status is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity;

    public static RequestAdjustment? Analyze(HttpStatusCode status, string? responseBody, JsonObject requestBody)
    {
        if (!IsAdjustableStatus(status))
            return null;

        var message = ExtractMessage(responseBody).ToLowerInvariant();
        if (message.Length == 0)
            return null;

        if (requestBody.ContainsKey("max_tokens") && message.Contains("max_completion_tokens"))
            return new RequestAdjustment(RequestAdjustmentKind.UseMaxCompletionTokens, "max_tokens");

        if (requestBody.ContainsKey("response_format") &&
            (message.Contains("response_format") || message.Contains("json_object") ||
             message.Contains("json mode") || message.Contains("word 'json'") || message.Contains("word \"json\"")))
        {
            return new RequestAdjustment(RequestAdjustmentKind.RemoveParameter, "response_format");
        }

        if (!RejectionWords.Any(message.Contains))
            return null;

        foreach (var (name, _) in requestBody)
        {
            if (ProtectedParameters.Contains(name))
                continue;

            if (Regex.IsMatch(message, $@"(?<![a-z0-9_]){Regex.Escape(name.ToLowerInvariant())}(?![a-z0-9_])"))
                return new RequestAdjustment(RequestAdjustmentKind.RemoveParameter, name);
        }

        return null;
    }

    /// <summary>Pulls the human-readable message out of the common error envelope shapes.</summary>
    public static string ExtractMessage(string? responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
            return "";

        try
        {
            using var document = JsonDocument.Parse(responseBody);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
                root = root[0];

            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out var error))
                {
                    if (error.ValueKind == JsonValueKind.String)
                        return error.GetString() ?? "";
                    if (error.ValueKind == JsonValueKind.Object &&
                        error.TryGetProperty("message", out var nested) &&
                        nested.ValueKind == JsonValueKind.String)
                    {
                        return nested.GetString() ?? "";
                    }
                }

                foreach (var name in new[] { "message", "detail", "msg" })
                {
                    if (root.TryGetProperty(name, out var value))
                        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText();
                }
            }
        }
        catch (JsonException)
        {
        }

        var text = responseBody.Trim();
        return text.Length <= 500 ? text : text[..500];
    }
}
