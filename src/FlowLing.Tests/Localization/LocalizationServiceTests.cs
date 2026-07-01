using System.Globalization;
using System.Windows;
using FlowLing.App.Localization;
using Xunit;

namespace FlowLing.Tests.Localization;

public class LocalizationServiceTests
{
    [Fact]
    public void ChangeCulture_ReplacesOnlyLanguageDictionaryAndRaisesEvent() =>
        WpfTestRunner.Run(() =>
        {
            var applicationResources = new ResourceDictionary();
            var styles = new ResourceDictionary { ["StyleProbe"] = "preserved" };
            applicationResources.MergedDictionaries.Add(styles);
            var service = CreateService(applicationResources);
            var changes = 0;
            service.CultureChanged += (_, _) => changes++;

            service.ChangeCulture("zh-CN");

            Assert.Equal("zh-CN", service.CurrentCulture.Name);
            Assert.Equal("翻译", service.Get(LocalizationKeys.MainPanelTranslate));
            Assert.Equal("preserved", applicationResources.MergedDictionaries[0]["StyleProbe"]);
            Assert.Equal(1, changes);
        });

    [Fact]
    public void Get_MissingLocalizedKeyFallsBackToEnglish() =>
        WpfTestRunner.Run(() =>
        {
            var service = CreateService(new ResourceDictionary());
            service.ChangeCulture("zh-CN");

            Assert.Equal("English fallback probe", service.Get("Test.FallbackProbe"));
        });

    [Fact]
    public void ChangeCulture_LoadFailureKeepsPreviousCultureAndResources() =>
        WpfTestRunner.Run(() =>
        {
            var applicationResources = new ResourceDictionary();
            var service = CreateService(applicationResources);
            service.ChangeCulture("en-US");

            Assert.Throws<InvalidOperationException>(() => service.ChangeCulture("it-IT"));
            Assert.Equal("en-US", service.CurrentCulture.Name);
            Assert.Equal("Translate", service.Get(LocalizationKeys.MainPanelTranslate));
        });

    [Fact]
    public void Format_UsesCurrentUiCulture() =>
        WpfTestRunner.Run(() =>
        {
            var service = CreateService(new ResourceDictionary());
            service.ChangeCulture("de-DE");

            Assert.Equal("1,5 ms", service.Format("Test.Duration", 1.5));
        });

    private static LocalizationService CreateService(ResourceDictionary resources)
    {
        return new LocalizationService(resources, cultureName => cultureName switch
        {
            "en-US" => Dictionary(
                (LocalizationKeys.MainPanelTranslate, "Translate"),
                ("Test.FallbackProbe", "English fallback probe"),
                ("Test.Duration", "{0:0.0} ms")),
            "zh-CN" => Dictionary((LocalizationKeys.MainPanelTranslate, "翻译")),
            "de-DE" => Dictionary(("Test.Duration", "{0:0.0} ms")),
            "it-IT" => throw new InvalidOperationException("broken resource"),
            _ => Dictionary()
        });
    }

    private static ResourceDictionary Dictionary(params (string Key, string Value)[] values)
    {
        var dictionary = new ResourceDictionary();
        foreach (var (key, value) in values)
            dictionary[key] = value;
        return dictionary;
    }
}
