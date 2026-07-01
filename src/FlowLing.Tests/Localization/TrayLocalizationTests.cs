using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Localization;

public class TrayLocalizationTests
{
    [Fact]
    public void RefreshText_UsesLatestStringsAndPreservesModeState()
    {
        var strings = new Dictionary<string, string>
        {
            ["Tray.OpenMainPanel"] = "Open",
            ["Tray.TranslationModeOff"] = "Mode off",
            ["Tray.TranslationModeOn"] = "Mode on",
            ["Tray.Exit"] = "Exit"
        };

        using var tray = new TrayManager(icon: null, key => strings[key]);
        Assert.Equal("Mode off", tray.TranslationModeText);

        tray.SetTranslationModeState(true);
        strings["Tray.OpenMainPanel"] = "Öffnen";
        strings["Tray.TranslationModeOn"] = "Modus an";
        strings["Tray.Exit"] = "Beenden";
        tray.RefreshText();

        Assert.Equal("Öffnen", tray.OpenMainPanelText);
        Assert.Equal("Modus an", tray.TranslationModeText);
        Assert.Equal("Beenden", tray.ExitText);
    }
}
