using FlowLing.Core.Localization;
using Xunit;

namespace FlowLing.Tests.Localization;

public class UiCultureResolverTests
{
    [Theory]
    [InlineData(null, "zh-SG", "zh-CN")]
    [InlineData(null, "zh-HK", "zh-TW")]
    [InlineData(null, "zh-MO", "zh-TW")]
    [InlineData(null, "pt-PT", "pt-BR")]
    [InlineData(null, "it-CH", "it-IT")]
    [InlineData(null, "ar-SA", "en-US")]
    [InlineData("ja-JP", "de-DE", "ja-JP")]
    [InlineData("invalid", "ko-KR", "ko-KR")]
    public void Resolve_UsesConfiguredThenSystemThenEnglish(
        string? configured,
        string system,
        string expected)
    {
        Assert.Equal(expected, UiCultureResolver.Resolve(configured, system));
    }

    [Fact]
    public void Catalog_ContainsExactlyCommunityLaunchCultures()
    {
        Assert.Equal(
            [
                "zh-CN", "zh-TW", "en-US", "es-ES", "pt-BR", "ru-RU",
                "fr-FR", "de-DE", "ja-JP", "ko-KR", "it-IT"
            ],
            UiCultureCatalog.CultureNames);
    }

    [Theory]
    [InlineData("EN-us", true)]
    [InlineData("zh-HK", false)]
    [InlineData("ar-SA", false)]
    [InlineData("", false)]
    public void IsSupported_OnlyAcceptsLaunchCultures(string culture, bool expected)
    {
        Assert.Equal(expected, UiCultureCatalog.IsSupported(culture));
    }

    [Fact]
    public void SupportedCulture_ToStringReturnsNativeDisplayName()
    {
        var german = UiCultureCatalog.All.Single(culture => culture.Name == "de-DE");

        Assert.Equal("Deutsch", german.ToString());
    }
}
