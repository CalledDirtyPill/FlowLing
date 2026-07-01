using System.Text.RegularExpressions;

namespace FlowLing.Core.Services;

public static class TranslationResultValidator
{
    private const int MinimumComparableLength = 20;
    private const double SuspiciousSimilarityThreshold = 0.92;
    private static readonly HashSet<string> KnownCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "dotnet", "git", "npm", "pnpm", "yarn", "node", "python", "pip",
        "cargo", "go", "kubectl", "docker"
    };

    public static TranslationValidationResult Validate(
        string sourceText,
        string targetLanguage,
        StructuredTranslationParseResult parsed)
    {
        if (parsed.ParseKind == StructuredTranslationParseKind.Invalid)
            return TranslationValidationResult.Failure(
                TranslationValidationFailureCode.StructuredOutputInvalid,
                "The model did not return a valid translation payload.");

        if (string.IsNullOrWhiteSpace(parsed.Translation))
            return TranslationValidationResult.Failure(
                TranslationValidationFailureCode.EmptyTranslation,
                "The model returned an empty translation.");

        if (!string.IsNullOrWhiteSpace(parsed.TargetLanguage) &&
            !IsSameLanguage(parsed.TargetLanguage, targetLanguage))
        {
            return TranslationValidationResult.Failure(
                TranslationValidationFailureCode.TargetMetadataMismatch,
                $"The model reported target language '{parsed.TargetLanguage}' instead of '{targetLanguage}'.");
        }

        var isUntranslatableToken = IsUntranslatableToken(sourceText);
        if (isUntranslatableToken)
            return TranslationValidationResult.Success();

        if (NormalizeForComparison(sourceText) == NormalizeForComparison(parsed.Translation))
        {
            return TranslationValidationResult.Failure(
                TranslationValidationFailureCode.UnchangedSource,
                "The model returned the source text unchanged.");
        }

        var comparableSource = NormalizeNaturalLanguage(sourceText);
        var comparableTranslation = NormalizeNaturalLanguage(parsed.Translation);
        var similarity = comparableSource.Length >= MinimumComparableLength &&
                         comparableTranslation.Length >= MinimumComparableLength
            ? CalculateBigramSimilarity(comparableSource, comparableTranslation)
            : (double?)null;

        if (similarity >= SuspiciousSimilarityThreshold)
        {
            return TranslationValidationResult.Failure(
                TranslationValidationFailureCode.SuspiciouslySimilar,
                "The translation is suspiciously similar to the source text.",
                similarity);
        }

        var targetScriptRatio = CalculateTargetScriptRatio(parsed.Translation, targetLanguage);
        if (targetScriptRatio == 0)
        {
            return TranslationValidationResult.Failure(
                TranslationValidationFailureCode.TargetScriptMissing,
                $"The translation does not contain the expected script for '{targetLanguage}'.",
                similarity,
                targetScriptRatio);
        }

        return TranslationValidationResult.Success(similarity, targetScriptRatio);
    }

    private static bool IsUntranslatableToken(string text)
    {
        var trimmed = text.Trim();
        if (KnownCommands.Contains(trimmed))
            return true;

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https")
        {
            return true;
        }

        if (Regex.IsMatch(trimmed, @"^(?:[A-Za-z]:\\|\\\\|/).+") ||
            Regex.IsMatch(trimmed, @"^[\w.-]+\.(?:exe|dll|cs|xaml|json|md|txt|sln|csproj)$", RegexOptions.IgnoreCase))
        {
            return true;
        }

        if (!trimmed.Any(char.IsWhiteSpace) && trimmed.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.'))
        {
            var uppercaseCount = trimmed.Count(char.IsUpper);
            if (uppercaseCount >= 2)
                return true;
        }

        return false;
    }

    private static string NormalizeForComparison(string text)
    {
        var normalized = Regex.Replace(text.Trim(), @"\s+", " ");
        return normalized.Trim('"', '\'', '“', '”', '‘', '’').ToLowerInvariant();
    }

    private static string NormalizeNaturalLanguage(string text)
    {
        var normalized = Regex.Replace(text, @"`[^`]*`", " ");
        normalized = Regex.Replace(normalized, @"https?://\S+", " ", RegexOptions.IgnoreCase);
        normalized = Regex.Replace(normalized, @"\b[A-Za-z]:\\[^\s]+", " ");
        normalized = Regex.Replace(normalized, @"\b[\w./\\-]+\.(?:sln|csproj|cs|xaml|json|md|txt|dll|exe)\b", " ", RegexOptions.IgnoreCase);
        return new string(normalized
            .Where(char.IsLetterOrDigit)
            .Select(char.ToLowerInvariant)
            .ToArray());
    }

    private static double CalculateBigramSimilarity(string left, string right)
    {
        if (left == right)
            return 1;

        var leftBigrams = CountBigrams(left);
        var rightBigrams = CountBigrams(right);
        var intersection = leftBigrams.Sum(pair =>
            rightBigrams.TryGetValue(pair.Key, out var count)
                ? Math.Min(pair.Value, count)
                : 0);
        var total = leftBigrams.Values.Sum() + rightBigrams.Values.Sum();
        return total == 0 ? 0 : 2d * intersection / total;
    }

    private static Dictionary<string, int> CountBigrams(string text)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < text.Length - 1; i++)
        {
            var bigram = text.Substring(i, 2);
            result[bigram] = result.GetValueOrDefault(bigram) + 1;
        }

        return result;
    }

    private static double? CalculateTargetScriptRatio(string text, string targetLanguage)
    {
        var normalizedLanguage = NormalizeLanguage(targetLanguage);
        Func<char, bool>? isTargetScript = normalizedLanguage switch
        {
            "chinese" => IsCjk,
            "japanese" => c => IsCjk(c) || c is >= '\u3040' and <= '\u30ff',
            "korean" => c => c is >= '\uac00' and <= '\ud7af',
            "russian" => c => c is >= '\u0400' and <= '\u04ff',
            "arabic" => c => c is >= '\u0600' and <= '\u06ff',
            _ => null
        };

        if (isTargetScript == null)
            return null;

        var letters = text.Count(char.IsLetter);
        if (letters == 0)
            return 0;

        return (double)text.Count(isTargetScript) / letters;
    }

    private static bool IsCjk(char c)
    {
        return c is >= '\u3400' and <= '\u4dbf' or >= '\u4e00' and <= '\u9fff';
    }

    private static bool IsSameLanguage(string left, string right)
    {
        return NormalizeLanguage(left) == NormalizeLanguage(right);
    }

    private static string NormalizeLanguage(string language)
    {
        var normalized = language.Trim().ToLowerInvariant();
        return normalized switch
        {
            "chinese" or "中文" or "汉语" or "简体中文" or "繁体中文" or "zh" or "cn" or "mandarin" => "chinese",
            "english" or "英文" or "英语" or "en" => "english",
            "japanese" or "日语" or "日文" or "ja" or "jp" => "japanese",
            "korean" or "韩语" or "韩文" or "ko" or "kr" => "korean",
            "russian" or "俄语" or "俄文" or "ru" => "russian",
            "arabic" or "阿拉伯语" or "ar" => "arabic",
            _ => normalized
        };
    }
}

public enum TranslationValidationFailureCode
{
    None,
    EmptyTranslation,
    StructuredOutputInvalid,
    TargetMetadataMismatch,
    UnchangedSource,
    SuspiciouslySimilar,
    TargetScriptMissing,
    OutputTruncated
}

public sealed record TranslationValidationResult(
    bool IsValid,
    TranslationValidationFailureCode FailureCode,
    string FailureMessage,
    double? Similarity = null,
    double? TargetScriptRatio = null)
{
    public static TranslationValidationResult Success(
        double? similarity = null,
        double? targetScriptRatio = null)
    {
        return new TranslationValidationResult(
            true,
            TranslationValidationFailureCode.None,
            "",
            similarity,
            targetScriptRatio);
    }

    public static TranslationValidationResult Failure(
        TranslationValidationFailureCode code,
        string message,
        double? similarity = null,
        double? targetScriptRatio = null)
    {
        return new TranslationValidationResult(
            false,
            code,
            message,
            similarity,
            targetScriptRatio);
    }
}
