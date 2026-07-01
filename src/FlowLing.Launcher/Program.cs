using System.Diagnostics;
using System.Runtime.InteropServices;
using FlowLing.Launcher;

var uiCulture = LauncherLocalizer.ResolveCulture(LauncherLocalizer.GetWindowsUiCulture());

var baseDirectory = AppContext.BaseDirectory;
var appDirectory = Path.Combine(baseDirectory, "app");
var appPath = Path.Combine(appDirectory, "FlowLing.App.exe");

if (!File.Exists(appPath))
{
    ShowError(string.Format(LauncherLocalizer.Get(uiCulture, "AppMissing"), appPath));
    return 1;
}

try
{
    var startInfo = new ProcessStartInfo
    {
        FileName = appPath,
        WorkingDirectory = appDirectory,
        UseShellExecute = true
    };

    foreach (var arg in args)
        startInfo.ArgumentList.Add(arg);

    Process.Start(startInfo);
    return 0;
}
catch (Exception ex)
{
    ShowError(string.Format(LauncherLocalizer.Get(uiCulture, "StartFailed"), ex.Message));
    return 1;
}

static void ShowError(string message)
{
    _ = MessageBoxW(IntPtr.Zero, message, "FlowLing", 0x00000010);
}

[DllImport("user32.dll", CharSet = CharSet.Unicode)]
static extern int MessageBoxW(IntPtr hwnd, string text, string caption, uint type);
