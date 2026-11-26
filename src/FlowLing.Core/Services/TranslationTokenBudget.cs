namespace FlowLing.Core.Services;

public static class TranslationTokenBudget
{
    public static int Calculate(string sourceText, TranslationMode mode)
    {
        var cjkCount = sourceText.Count(IsCjkOrKanaOrHangul);
        var otherCount = Math.Max(0, sourceText.Length - cjkCount);
        var estimatedInputTokens = cjkCount + (int)Math.Ceiling(otherCount / 4d);
        var desired = estimatedInputTokens * 2 + 32;

        // The JSON wrapper alone costs ~25 tokens, so a 64-token floor truncated short mixed-language answers.
        return mode == TranslationMode.Quick
            ? Math.Clamp(desired, 128, 512)
            : Math.Clamp(desired, 128, 4096);
    }

    private static bool IsCjkOrKanaOrHangul(char c)
    {
        return c is >= '\u3400' and <= '\u9fff' or
            >= '\u3040' and <= '\u30ff' or
            >= '\uac00' and <= '\ud7af';
    }
}
