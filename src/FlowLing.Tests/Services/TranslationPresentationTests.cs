using FlowLing.App;
using Xunit;

namespace FlowLing.Tests.Services;

public class TranslationPresentationTests
{
    [Fact]
    public void Short_text_shows_complete_translation_in_popup()
    {
        var decision = TranslationPresentation.Decide("short source", "complete result", "Test Engine");

        Assert.True(decision.ShowTranslationInPopup);
        Assert.Equal("complete result", decision.PopupText);
        Assert.Equal("short source", decision.Content.OriginalText);
        Assert.Equal("complete result", decision.Content.TranslatedText);
        Assert.Equal("Test Engine", decision.Content.EngineName);
    }

    [Fact]
    public void Long_text_is_shown_in_full()
    {
        var translated = new string('译', 5000);

        var decision = TranslationPresentation.Decide(new string('a', 9000), translated, "Test Engine");

        Assert.True(decision.ShowTranslationInPopup);
        Assert.Equal(translated, decision.PopupText);
        Assert.Equal(translated, decision.Content.TranslatedText);
    }
}
