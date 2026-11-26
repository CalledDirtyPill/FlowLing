using System.Text.RegularExpressions;

namespace FlowLing.Core.Services;

/// <summary>Writing systems FlowLing can tell apart by character range alone.</summary>
public enum LanguageScript
{
    Latin,
    Han,
    Kana,
    Hangul,
    Cyrillic,
    Arabic
}

/// <summary>
/// How much natural language a text holds per writing system, after code, paths, URLs and identifiers are
/// removed. Amounts are in rough "word" units so that scripts are comparable: a Latin word counts 1, while a
/// Han character counts less because Chinese words average about 1.5 characters.
///
/// Both choosing the translation direction and checking a translation use this, so they agree on what
/// "mostly Chinese" means. Mixed-language text was the main source of failures while the direction rule only
/// asked "does any primary-language character appear?" and the validator only asked "does the output look
/// like the source?": a correct translation of a mostly-English sentence back into English necessarily looks
/// like the source.
/// </summary>
public sealed class LanguageMix
{
    internal const double HanWeight = 0.7;
    internal const double KanaWeight = 0.5;
    internal const double HangulWeight = 0.5;

    private static readonly Regex LatinWord = new(@"[A-Za-zÀ-ɏ]{2,}", RegexOptions.Compiled);
    private static readonly Regex CyrillicWord = new(@"[Ѐ-ӿ]{2,}", RegexOptions.Compiled);
    private static readonly Regex ArabicWord = new(@"[؀-ۿ]{2,}", RegexOptions.Compiled);

    private readonly Dictionary<LanguageScript, double> _units;

    private LanguageMix(Dictionary<LanguageScript, double> units) => _units = units;

    public double this[LanguageScript script] => _units.GetValueOrDefault(script);

    public double Total => _units.Values.Sum();

    /// <summary>Units in any of <paramref name="scripts"/>.</summary>
    public double In(IReadOnlyCollection<LanguageScript> scripts) => scripts.Sum(s => this[s]);

    /// <summary>Units outside <paramref name="scripts"/>.</summary>
    public double Outside(IReadOnlyCollection<LanguageScript> scripts) => Total - In(scripts);

    public static LanguageMix Measure(string? text)
    {
        var natural = RemoveProtectedText(text ?? "");
        var units = new Dictionary<LanguageScript, double>();

        // Short all-caps words (API, CI, PR, JSON) are terms that stay untranslated in any language.
        var latin = LatinWord.Matches(natural)
            .Count(m => !(m.Length <= 5 && m.Value.All(char.IsUpper)));
        Add(units, LanguageScript.Latin, latin);
        Add(units, LanguageScript.Cyrillic, CyrillicWord.Matches(natural).Count);
        Add(units, LanguageScript.Arabic, ArabicWord.Matches(natural).Count);

        var han = 0;
        var kana = 0;
        var hangul = 0;
        foreach (var c in natural)
        {
            if (c is >= '㐀' and <= '䶿' or >= '一' and <= '鿿') han++;
            else if (c is >= '぀' and <= 'ヿ') kana++;
            else if (c is >= '가' and <= '힯') hangul++;
        }

        Add(units, LanguageScript.Han, han * HanWeight);
        Add(units, LanguageScript.Kana, kana * KanaWeight);
        Add(units, LanguageScript.Hangul, hangul * HangulWeight);
        return new LanguageMix(units);
    }

    /// <summary>
    /// The scripts a language is written in, or null for a language FlowLing does not know. Japanese
    /// includes Han because kanji are part of Japanese text.
    /// </summary>
    public static IReadOnlyCollection<LanguageScript>? ScriptsOf(string normalizedLanguage) => normalizedLanguage switch
    {
        "chinese" => [LanguageScript.Han],
        "japanese" => [LanguageScript.Han, LanguageScript.Kana],
        "korean" => [LanguageScript.Hangul],
        "russian" => [LanguageScript.Cyrillic],
        "arabic" => [LanguageScript.Arabic],
        "english" or "french" or "german" or "spanish" or "portuguese" or "italian" or
            "en" or "fr" or "de" or "es" or "pt" or "it" => [LanguageScript.Latin],
        _ => null
    };

    /// <summary>Removes code, commands, paths, URLs and identifiers, which are kept as-is in any language.</summary>
    public static string RemoveProtectedText(string text)
    {
        var result = text;
        result = Regex.Replace(result, @"```[\s\S]*?```", " ");
        result = Regex.Replace(result, @"`[^`]*`", " ");
        result = Regex.Replace(result, @"https?://\S+", " ");
        result = Regex.Replace(
            result,
            @"(?<![\p{L}\p{N}])(?:[A-Za-z0-9._-]+/)+[A-Za-z0-9._-]+(?![\p{L}\p{N}])",
            " ");
        result = Regex.Replace(result, @"\b[A-Za-z]:\\[^\s]*", " ");
        result = Regex.Replace(result, @"\b[\w.-]+\\[\w.\\-]+", " ");
        result = Regex.Replace(result, @"\b[\w./-]+\.(sln|csproj|cs|xaml|json|md|txt|dll|exe)\b", " ", RegexOptions.IgnoreCase);
        result = Regex.Replace(result, @"""[A-Za-z_][A-Za-z0-9_.:-]*""", " ");
        result = Regex.Replace(result, @"'[A-Za-z_][A-Za-z0-9_.:-]*'", " ");
        result = Regex.Replace(result, @"\b[A-Za-z_][A-Za-z0-9_]*Tests?\b", " ");
        result = Regex.Replace(result, @"\b[A-Za-z_][A-Za-z0-9_]*\.[A-Za-z_][A-Za-z0-9_.]*\b", " ");
        // camelCase / PascalCase / snake_case identifiers.
        result = Regex.Replace(result, @"\b[a-z]+[A-Z][A-Za-z0-9]*\b|\b[A-Z][a-z0-9]+[A-Z][A-Za-z0-9]*\b|\b\w+_\w+\b", " ");
        result = Regex.Replace(result, @"\b(dotnet|git|npm|pnpm|yarn|node|python|pip|cargo|go|kubectl|docker)\b[^一-鿿぀-ヿ가-힯Ѐ-ӿ؀-ۿ。！？；，、\r\n]*", " ", RegexOptions.IgnoreCase);
        return result;
    }

    private static void Add(Dictionary<LanguageScript, double> units, LanguageScript script, double amount)
    {
        if (amount > 0)
            units[script] = amount;
    }
}
