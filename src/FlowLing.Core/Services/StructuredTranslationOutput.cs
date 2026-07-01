using System.Text.Json;
using System.Text.RegularExpressions;

namespace FlowLing.Core.Services;

public static class StructuredTranslationOutput
{
    public static string Parse(string output)
    {
        return Analyze(output).Translation;
    }

    public static StructuredTranslationParseResult Analyze(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return StructuredTranslationParseResult.Invalid();

        var raw = output.Trim();
        var (trimmed, wasFenced) = StripCodeFence(raw);

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            if (document.RootElement.ValueKind == JsonValueKind.String)
            {
                return new StructuredTranslationParseResult(
                    document.RootElement.GetString()?.Trim() ?? "",
                    "",
                    "",
                    StructuredTranslationParseKind.PlainTextFallback);
            }

            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("translation", out var translation) &&
                translation.ValueKind == JsonValueKind.String)
            {
                return new StructuredTranslationParseResult(
                    translation.GetString()?.Trim() ?? "",
                    ReadString(document.RootElement, "sourceLanguage"),
                    ReadString(document.RootElement, "targetLanguage"),
                    wasFenced
                        ? StructuredTranslationParseKind.FencedJson
                        : StructuredTranslationParseKind.StrictJson);
            }

            return StructuredTranslationParseResult.Invalid(parsedAsJson: true);
        }
        catch (JsonException)
        {
            // Older prompts and some local engines may still return plain text.
        }

        if (LooksLikeJson(trimmed))
            return StructuredTranslationParseResult.Invalid();

        return new StructuredTranslationParseResult(
            trimmed,
            "",
            "",
            StructuredTranslationParseKind.PlainTextFallback);
    }

    private static string ReadString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out var value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? ""
            : "";
    }

    private static bool LooksLikeJson(string output)
    {
        var trimmed = output.TrimStart();
        return trimmed.StartsWith('{') || trimmed.StartsWith('[');
    }

    private static (string output, bool wasFenced) StripCodeFence(string output)
    {
        var match = Regex.Match(
            output,
            @"\A```(?:json)?\s*(?<json>.*?)\s*```\z",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        return match.Success
            ? (match.Groups["json"].Value.Trim(), true)
            : (output, false);
    }
}

public enum StructuredTranslationParseKind
{
    StrictJson,
    FencedJson,
    PlainTextFallback,
    Invalid
}

public sealed record StructuredTranslationParseResult(
    string Translation,
    string SourceLanguage,
    string TargetLanguage,
    StructuredTranslationParseKind ParseKind,
    bool InvalidJsonParsed = false)
{
    public bool ParsedAsJson =>
        ParseKind is StructuredTranslationParseKind.StrictJson or
            StructuredTranslationParseKind.FencedJson || InvalidJsonParsed;

    public bool TranslationFieldFound =>
        ParseKind is StructuredTranslationParseKind.StrictJson or
            StructuredTranslationParseKind.FencedJson;

    public static StructuredTranslationParseResult Invalid(bool parsedAsJson = false)
    {
        return new StructuredTranslationParseResult(
            "",
            "",
            "",
            StructuredTranslationParseKind.Invalid,
            parsedAsJson);
    }
}
