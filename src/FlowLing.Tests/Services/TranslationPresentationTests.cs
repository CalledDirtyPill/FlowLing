using FlowLing.App;
using Xunit;

namespace FlowLing.Tests.Services;

public class TranslationPresentationTests
{
    [Fact]
    public void Short_text_shows_complete_translation_in_popup()
    {
        var decision = TranslationPresentation.Decide("short source", "complete result", 200, "Test Engine");

        Assert.True(decision.ShowTranslationInPopup);
        Assert.Equal("complete result", decision.PopupText);
        Assert.Equal("short source", decision.Content.OriginalText);
        Assert.Equal("complete result", decision.Content.TranslatedText);
        Assert.Equal("Test Engine", decision.Content.EngineName);
    }

    [Fact]
    public void Long_text_shows_truncated_preview_with_full_content_preserved()
    {
        var translated = new string('译', 500);
        var original = new string('a', 201);

        var decision = TranslationPresentation.Decide(original, translated, 200, "Test Engine");

        Assert.True(decision.ShowTranslationInPopup);
        Assert.True(decision.IsTruncatedPreview);
        Assert.StartsWith("译译译", decision.PopupText);
        Assert.EndsWith("…", decision.PopupText);
        Assert.Equal(401, decision.PopupText.Length); // 400 chars + "…"
        Assert.Equal(original, decision.Content.OriginalText);
        Assert.Equal(translated, decision.Content.TranslatedText);
    }

    [Fact]
    public void Long_text_with_short_translation_shows_full_translation()
    {
        var translated = new string('译', 300);
        var original = new string('a', 201);

        var decision = TranslationPresentation.Decide(original, translated, 200, "Test Engine");

        Assert.True(decision.ShowTranslationInPopup);
        Assert.False(decision.IsTruncatedPreview);
        Assert.Equal(translated, decision.PopupText);
    }

    [Fact]
    public void Invalid_limit_does_not_turn_normal_results_into_long_text_handoffs()
    {
        var decision = TranslationPresentation.Decide("source", "result", 0, "Test Engine");

        Assert.True(decision.ShowTranslationInPopup);
        Assert.Equal("result", decision.PopupText);
    }
}
