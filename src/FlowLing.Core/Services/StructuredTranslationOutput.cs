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

            // v2 {"kind","target","text"}; v1 {"translation","targetLanguage"} is still accepted.
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                (TryReadString(document.RootElement, "text", out var text) ||
                 TryReadString(document.RootElement, "translation", out text)))
            {
                var target = ReadString(document.RootElement, "target");
                return new StructuredTranslationParseResult(
                    text,
                    ReadString(document.RootElement, "sourceLanguage"),
                    target.Length > 0 ? target : ReadString(document.RootElement, "targetLanguage"),
                    wasFenced
                        ? StructuredTranslationParseKind.FencedJson
                        : StructuredTranslationParseKind.StrictJson,
                    Kind: ParseKind(ReadString(document.RootElement, "kind")));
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

    private static bool TryReadString(JsonElement root, string propertyName, out string value)
    {
        if (root.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString()?.Trim() ?? "";
            return true;
        }

        value = "";
        return false;
    }

    /// <summary>Unknown or missing kinds count as a translation, which keeps the normal validation.</summary>
    private static TranslationResultKind ParseKind(string kind) =>
        kind.Trim().ToLowerInvariant() switch
        {
            "untranslatable" or "already_target" or "no_translation" or "none" => TranslationResultKind.Untranslatable,
            _ => TranslationResultKind.Translation
        };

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

/// <summary>What the model says it returned (protocol v2 "kind").</summary>
public enum TranslationResultKind
{
    Translation,

    /// <summary>Nothing needed translating (code, identifiers, names, numbers); the text is the source.</summary>
    Untranslatable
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
    bool InvalidJsonParsed = false,
    TranslationResultKind Kind = TranslationResultKind.Translation)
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
