using FlowLing.Core.Models;
using System.Text;

namespace FlowLing.Core.Services;

public class PromptManager
{
    private readonly PromptConfig _config;
    public string FirstLanguage { get; set; } = "";
    public string SecondLanguage { get; set; } = "English";

    public PromptManager(PromptConfig config)
    {
        _config = config;
    }

    public TranslationRequest CreateQuickTranslationRequest(string sourceText)
    {
        var (_, targetLanguage) = BuildLanguageDirection(sourceText);
        var alternate = GetAlternateLanguage(targetLanguage);
        return new TranslationRequest(
            sourceText,
            "",
            targetLanguage,
            JoinPrompt(_config.FlowLingPrompt, TranslationProtocol.SystemPrompt),
            TargetLanguageCode: ToLanguageCode(targetLanguage),
            Mode: TranslationMode.Quick,
            MaxOutputTokens: TranslationTokenBudget.Calculate(sourceText, TranslationMode.Quick),
            AlternateTargetLanguage: alternate,
            AlternateTargetLanguageCode: ToLanguageCode(alternate));
    }

    public TranslationRequest CreateMainPanelTranslationRequest(string sourceText, string? context)
    {
        var stylePrompt = !string.IsNullOrWhiteSpace(context) &&
            _config.ContextOverrides.TryGetValue(context, out var overridePrompt)
                ? overridePrompt
                : _config.MainPanelTranslatePrompt;
        var (_, targetLanguage) = BuildLanguageDirection(sourceText);
        var alternate = GetAlternateLanguage(targetLanguage);
        return new TranslationRequest(
            sourceText,
            "",
            targetLanguage,
            JoinPrompt(stylePrompt, TranslationProtocol.SystemPrompt),
            TargetLanguageCode: ToLanguageCode(targetLanguage),
            Mode: TranslationMode.MainPanel,
            ContextCode: ToContextCode(context),
            MaxOutputTokens: TranslationTokenBudget.Calculate(sourceText, TranslationMode.MainPanel),
            AlternateTargetLanguage: alternate,
            AlternateTargetLanguageCode: ToLanguageCode(alternate));
    }

    /// <summary>
    /// The language of text that was translated into <paramref name="translationTarget"/>. Detection only
    /// tells scripts apart and labels any Latin text "English", so for a user whose pair has no English
    /// (French/Chinese, say) Latin text is the other language of the pair.
    /// </summary>
    public string ResolveSourceLanguage(string sourceText, string translationTarget)
    {
        var (first, second) = ResolveLanguagePair();
        var other = IsSameLanguage(translationTarget, first) ? second : first;
        var detected = DetectLanguage(sourceText);
        if (string.IsNullOrEmpty(detected) || detected == "Unknown")
            return other;
        if (IsSameLanguage(detected, first))
            return first;
        if (IsSameLanguage(detected, second))
            return second;
        return detected == "English" ? other : detected;
    }

    public TranslationRequest CreateSourceSyncRequest(SourceSyncSegment segment, string sourceLanguage)
    {
        var longer = segment.Source.Length >= segment.EditedTranslation.Length
            ? segment.Source
            : segment.EditedTranslation;
        return new TranslationRequest(
            segment.EditedTranslation,
            "",
            sourceLanguage,
            TranslationProtocol.SourceSyncSystemPrompt,
            TargetLanguageCode: ToLanguageCode(sourceLanguage),
            Mode: TranslationMode.SourceSync,
            MaxOutputTokens: TranslationTokenBudget.Calculate(longer, TranslationMode.SourceSync),
            SyncSource: segment.Source,
            SyncPreviousTranslation: segment.PreviousTranslation);
    }

    private static string ToLanguageCode(string language)
    {
        return NormalizeLanguageName(language) switch
        {
            "chinese" => "zh",
            "english" => "en",
            "japanese" => "ja",
            "korean" => "ko",
            "russian" => "ru",
            "arabic" => "ar",
            var normalized => normalized
        };
    }

    private static string? ToContextCode(string? context)
    {
        return context switch
        {
            "技术文档" => "technical",
            "学术论文" => "academic",
            "医学" => "medical",
            "法律" => "legal",
            _ => null
        };
    }

    private (string first, string second) ResolveLanguagePair()
    {
        var first = ResolveFirstLanguage();
        var second = string.IsNullOrWhiteSpace(SecondLanguage) ? "English" : SecondLanguage.Trim();

        if (IsSameLanguage(first, second))
            first = IsSameLanguage(second, "English") ? "Chinese" : "English";

        return (first, second);
    }

    /// <summary>The user's other language, which the model may switch to when the text is already in the target.</summary>
    private string GetAlternateLanguage(string targetLanguage)
    {
        var (first, second) = ResolveLanguagePair();
        return IsSameLanguage(targetLanguage, second) ? first : second;
    }

    public (string direction, string target) BuildLanguageDirection(string? sourceText)
    {
        var (first, second) = ResolveLanguagePair();

        var naturalText = LanguageMix.RemoveProtectedText(sourceText ?? "");
        var detected = DetectLanguage(naturalText);
        var target = ChooseTargetByShare(sourceText ?? "", detected, first, second);
        var sourceLabel = string.IsNullOrWhiteSpace(detected) || detected == "Unknown"
            ? "Unknown"
            : detected;

        var direction =
            $"TARGET_LANGUAGE: {target}\n" +
            $"SOURCE_LANGUAGE_DETECTED: {sourceLabel}\n" +
            $"USER_PRIMARY_LANGUAGE: {first}\n" +
            $"USER_SECONDARY_LANGUAGE: {second}\n" +
            "Translate the raw text into TARGET_LANGUAGE only. " +
            "Preserve commands, file paths, URLs, inline code, code identifiers, and quoted code/test identifiers unchanged. " +
            "Quoted natural language must still be translated. " +
            "Translate only the surrounding natural language. " +
            "If the raw text is already in TARGET_LANGUAGE, still translate according to the primary/secondary language rule. " +
            "Never return the source text unchanged unless it is genuinely untranslatable. " +
            "Return exactly one JSON object with string fields: translation, sourceLanguage, targetLanguage. " +
            "The translation field must contain only the translated text in TARGET_LANGUAGE.";

        return (direction, target);
    }

    private string ResolveFirstLanguage()
    {
        return !string.IsNullOrWhiteSpace(FirstLanguage)
            ? FirstLanguage.Trim()
            : GetDefaultFirstLanguage();
    }

    private static string ChooseTargetLanguage(string detected, string first, string second)
    {
        if (IsSameLanguage(detected, first))
            return second;

        if (IsSameLanguage(detected, second))
            return first;

        return first;
    }

    public static string DetectLanguage(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        text = LanguageMix.RemoveProtectedText(text);

        var japanese = 0;
        var cjk = 0;
        var hangul = 0;
        var cyrillic = 0;
        var arabic = 0;
        var latin = 0;

        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsDigit(c))
                continue;

            if ((c >= 0x3040 && c <= 0x309F) || (c >= 0x30A0 && c <= 0x30FF)) japanese++;
            else if (c >= 0xAC00 && c <= 0xD7AF) hangul++;
            else if (c >= 0x0400 && c <= 0x04FF) cyrillic++;
            else if (c >= 0x0600 && c <= 0x06FF) arabic++;
            else if ((c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF)) cjk++;
            else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) latin++;
        }

        if (latin > 0 && latin >= (japanese + hangul + cyrillic + arabic + cjk) * 2)
            return "English";

        // Kana is unique to Japanese — Chinese text never contains hiragana/katakana.
        // A sentence with even a single kana must be Japanese, regardless of CJK count.
        if (japanese > 0) return "Japanese";
        if (hangul > 0) return "Korean";
        if (cyrillic > 0) return "Russian";
        if (arabic > 0) return "Arabic";
        if (cjk > 0) return "Chinese";
        if (latin > 0) return "English";
        return "Unknown";
    }

    /// <summary>
    /// Translate into whichever of the user's two languages the text is mainly not in. Mixed text used to go to
    /// the secondary language as soon as one primary-language character appeared, so a mostly English sentence
    /// with two Chinese characters was "translated" into English, which the model often answered by echoing
    /// the source.
    /// </summary>
    private static string ChooseTargetByShare(string sourceText, string detected, string first, string second)
    {
        var firstScripts = LanguageMix.ScriptsOf(NormalizeLanguageName(first));
        var secondScripts = LanguageMix.ScriptsOf(NormalizeLanguageName(second));

        // Unknown languages, and pairs that share a script (English and French, Chinese and Japanese), cannot be
        // told apart by character ranges; use the detected language instead.
        if (firstScripts == null || secondScripts == null || firstScripts.Intersect(secondScripts).Any())
            return ChooseTargetLanguage(detected, first, second);

        // Text in a third language (Japanese for a Chinese/English user) goes to the primary language.
        if (!string.IsNullOrEmpty(detected) && detected != "Unknown" &&
            !IsSameLanguage(detected, first) && !IsSameLanguage(detected, second))
        {
            return first;
        }

        var mix = LanguageMix.Measure(sourceText);
        var firstUnits = mix.In(firstScripts);
        var secondUnits = mix.In(secondScripts);
        if (firstUnits == 0 && secondUnits == 0)
            return ChooseTargetLanguage(detected, first, second);

        // A tie goes to the secondary language: mixed text the user typed is usually led by their own language.
        return firstUnits >= secondUnits ? second : first;
    }

    private static string GetDefaultFirstLanguage()
    {
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        return culture.TwoLetterISOLanguageName switch
        {
            "zh" => "Chinese",
            "ja" => "Japanese",
            "ko" => "Korean",
            "ru" => "Russian",
            "ar" => "Arabic",
            _ => "Chinese"
        };
    }

    private static bool IsSameLanguage(string a, string b)
    {
        return NormalizeLanguageName(a) == NormalizeLanguageName(b);
    }

    private static string NormalizeLanguageName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var lower = name.Trim().ToLowerInvariant();
        return lower switch
        {
            "chinese" or "中文" or "汉语" or "简体中文" or "繁体中文" or "zhongwen" or "hanyu" or "zh" or "cn" or "mandarin" => "chinese",
            "english" or "英文" or "英语" or "yingwen" or "yingyu" or "en" => "english",
            "japanese" or "日语" or "日文" or "riwen" or "riyu" or "ja" or "jp" => "japanese",
            "korean" or "韩语" or "韩文" or "朝鲜语" or "ko" or "kr" => "korean",
            "russian" or "俄语" or "俄文" or "ru" => "russian",
            "arabic" or "阿拉伯语" or "ar" => "arabic",
            _ => lower
        };
    }

    private static string JoinPrompt(params string[] parts)
    {
        return string.Join("\n\n", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    public void UpdateFlowLingPrompt(string prompt)
    {
        _config.FlowLingPrompt = prompt;
    }

    public void UpdateMainPanelTranslatePrompt(string prompt)
    {
        _config.MainPanelTranslatePrompt = prompt;
    }

    public void SetContextOverride(string context, string prompt)
    {
        _config.ContextOverrides[context] = prompt;
    }

    public void RemoveContextOverride(string context)
    {
        _config.ContextOverrides.Remove(context);
    }

    public IReadOnlyDictionary<string, string> GetContextOverrides()
    {
        return _config.ContextOverrides.AsReadOnly();
    }
}
