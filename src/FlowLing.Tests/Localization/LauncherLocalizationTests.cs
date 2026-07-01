using FlowLing.Launcher;
using Xunit;

namespace FlowLing.Tests.Localization;

public class LauncherLocalizationTests
{
    [Theory]
    [InlineData("zh-HK", "zh-TW")]
    [InlineData("pt-PT", "pt-BR")]
    [InlineData("ar-SA", "en-US")]
    public void CultureMapping_MatchesApplication(string input, string expected)
    {
        Assert.Equal(expected, LauncherLocalizer.ResolveCulture(input));
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("zh-TW")]
    [InlineData("en-US")]
    [InlineData("es-ES")]
    [InlineData("pt-BR")]
    [InlineData("ru-RU")]
    [InlineData("fr-FR")]
    [InlineData("de-DE")]
    [InlineData("ja-JP")]
    [InlineData("ko-KR")]
    [InlineData("it-IT")]
    public void EveryLaunchCulture_HasBothErrorMessages(string culture)
    {
        Assert.False(string.IsNullOrWhiteSpace(LauncherLocalizer.Get(culture, "AppMissing")));
        Assert.False(string.IsNullOrWhiteSpace(LauncherLocalizer.Get(culture, "StartFailed")));
    }

    [Fact]
    public void ErrorMessages_PreserveFormatPlaceholder()
    {
        foreach (var culture in LauncherLocalizer.CultureNames)
        {
            Assert.Contains("{0}", LauncherLocalizer.Get(culture, "AppMissing"));
            Assert.Contains("{0}", LauncherLocalizer.Get(culture, "StartFailed"));
        }
    }
}
