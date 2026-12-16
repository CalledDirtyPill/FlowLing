using System.IO;
using FlowLing.Core;
using Xunit;

namespace FlowLing.Tests.Services;

public class StartupExperienceTests
{
    [Fact]
    public void Starting_at_sign_in_is_marked_so_only_a_manual_start_opens_the_main_panel()
    {
        var registration = Source("StartupRegistration.cs");
        var app = Source("App.xaml.cs");

        Assert.Contains("AutostartArgument = \"--autostart\"", registration);
        Assert.Contains("\\\"{exePath}\\\" {AutostartArgument}", registration);
        Assert.Contains("e.Args.Contains(StartupRegistration.AutostartArgument)", app);
        Assert.Matches(@"if \(!isAutostart\)\s+OpenMainPanel\(\);", app);
    }

    [Fact]
    public void Opening_FlowLing_again_opens_the_main_panel_and_never_the_ball_alone()
    {
        var app = Source("App.xaml.cs");

        Assert.Contains("Dispatcher.BeginInvoke(OpenMainPanel);", app);
        Assert.DoesNotContain("ActivateExistingWindow", app);
    }

    [Fact]
    public void Only_a_new_configuration_asks_for_the_first_use_tip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flowling-tip-{Guid.NewGuid():N}.json");
        try
        {
            var manager = new ConfigManager(path);
            var config = manager.LoadConfig();
            Assert.True(config.Ball.FirstUseTipPending);

            config.Ball.FirstUseTipPending = false;
            manager.SaveConfig(config);
            Assert.False(new ConfigManager(path).LoadConfig().Ball.FirstUseTipPending);

            // Written by a version without the tip: its user already knows the ball.
            var json = File.ReadAllText(path);
            var line = json.Split('\n').Single(l => l.Contains("FirstUseTipPending"));
            var older = json.Replace(line + "\n", "").Replace("\"HideInFullscreen\": true,", "\"HideInFullscreen\": true");
            Assert.DoesNotContain("FirstUseTipPending", older);
            File.WriteAllText(path, older);
            Assert.False(new ConfigManager(path).LoadConfig().Ball.FirstUseTipPending);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string Source(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "FlowLing.sln")))
            directory = directory.Parent;
        return File.ReadAllText(Path.Combine(directory!.FullName, "src", "FlowLing.App", name));
    }
}
