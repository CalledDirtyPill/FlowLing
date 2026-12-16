namespace FlowLing.App;

/// <summary>"Launch at startup" through the per-user Run key.</summary>
internal static class StartupRegistration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "FlowLing";

    /// <summary>Tells a start at sign-in, which stays quiet, from the user opening FlowLing.</summary>
    public const string AutostartArgument = "--autostart";

    /// <summary>
    /// Points the Run key at the running executable. For an installed copy that is
    /// <c>%LocalAppData%\FlowLing\current\FlowLing.App.exe</c>, which Velopack keeps at the same path across
    /// updates; re-applying on every start also repairs the entry after a portable copy was moved.
    /// </summary>
    public static void Apply(bool enabled)
    {
        if (!enabled)
        {
            Remove();
            return;
        }

        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            var exePath = Environment.ProcessPath;
            if (key is not null && !string.IsNullOrWhiteSpace(exePath))
                key.SetValue(ValueName, $"\"{exePath}\" {AutostartArgument}");
        }
        catch
        {
        }
    }

    public static void Remove()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch
        {
        }
    }
}
