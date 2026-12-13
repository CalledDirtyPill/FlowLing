using Velopack;

namespace FlowLing.App;

public static class Program
{
    /// <summary>
    /// Velopack must run first: during install, update and uninstall it starts the app with hook arguments,
    /// runs the hook and exits before any window or single-instance mutex exists.
    /// </summary>
    [STAThread]
    public static void Main()
    {
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ =>
            {
                // The Run key points into the install folder; leaving it behind would launch a deleted exe.
                StartupRegistration.Remove();
                // A running FlowLing (usually in the tray) would keep its files locked and the folder alive.
                RunningInstance.RequestExitAndWait(TimeSpan.FromSeconds(10));
            })
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
