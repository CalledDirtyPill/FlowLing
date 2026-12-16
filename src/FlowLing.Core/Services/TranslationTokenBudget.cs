namespace FlowLing.Core.Services;

public static class TranslationTokenBudget
{
    /// <summary>The longest answer asked of a model whose configuration sets no limit.</summary>
    public const int DefaultLimit = 4096;

    /// <summary>
    /// A limit, not a length to fill, so it is the same for the popup and the main panel: a lower one for
    /// the popup only cut long answers off and had them translated twice. <see cref="TranslateService"/>
    /// applies the limit of the model that is asked.
    /// </summary>
    public static int Calculate(string sourceText)
    {
        var cjkCount = sourceText.Count(IsCjkOrKanaOrHangul);
        var otherCount = Math.Max(0, sourceText.Length - cjkCount);
        var estimatedInputTokens = cjkCount + (int)Math.Ceiling(otherCount / 4d);
        var desired = estimatedInputTokens * 2 + 32;

        // The JSON wrapper alone costs ~25 tokens, so a 64-token floor truncated short mixed-language answers.
        return Math.Max(desired, 128);
    }

    private static bool IsCjkOrKanaOrHangul(char c)
    {
        return c is >= '\u3400' and <= '\u9fff' or
            >= '\u3040' and <= '\u30ff' or
            >= '\uac00' and <= '\ud7af';
    }
}
